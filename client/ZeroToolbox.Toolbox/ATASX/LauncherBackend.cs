using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace AtasToolbox.ATASX
{
    /// <summary>
    /// Append-only, lock-protected launcher log. Stored under LocalApplicationData so the
    /// packaged single-file executable never needs write access beside itself or admin rights.
    /// </summary>
    public static class LauncherLog
    {
        private static readonly object Gate = new object();
        private static string _dir;

        public static void Initialize()
        {
            if (_dir != null) return;
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _dir = Path.Combine(baseDir, "ATASXLauncherBento");
            Directory.CreateDirectory(_dir);
        }

        public static string LogDirectory { get { Initialize(); return _dir; } }
        public static string CurrentLogPath { get { Initialize(); return Path.Combine(_dir, "launcher.log"); } }

        public static void Write(string channel, string message)
        {
            lock (Gate)
            {
                Initialize();
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                try { File.AppendAllText(CurrentLogPath, stamp + " [" + channel + "] " + message + Environment.NewLine, new UTF8Encoding(false)); }
                catch { /* logging must never break the launcher */ }
            }
        }
    }

    public sealed class LauncherBackendOptions
    {
        // Fingerprints of the exact components this launcher was built and verified against.
        public string ExpectedHookSha256 = "5f5b895327bdc94aeaae9932c066999ef333757a11667f4bfba8825f310f3f46";
        public string ExpectedHarmonySha256 = "f7d167b2500808c6c2ad6e38b6efa2741a2b809f79b0e92c36e4a7079c38d9bb";
        // Informational version anchor: ATAS X 8.0.17.639 (never a hard gate: updates may replace it).
        public string ExpectedPlatformDllSha256 = "b84d0a2ceec13c01f373e31e33fd90f32399a7148c993ae7539c71a2a015f0d5";
        public int StartupTimeoutMs = 60000;     // max wait for the in-process hook to report ready
        public int LoginTimeoutMs = 0;           // 0 = wait for the user's manual login indefinitely
        public int PollIntervalMs = 300;
        public int PostAuthSettleMs = 900;       // grace period for the main window to come up
        public string TargetDirOverride = null;  // test seam: skip auto-detection
        public string HookLogPathOverride = null;
        public Action<string, string> LogAction = null;
    }

    /// <summary>
    /// ATAS X launcher backend: detect the install, back up and deploy the in-process
    /// StartupHook unlock components, start OFT.PlatformX.exe, watch the hook log for the
    /// rewritten LogonResponse (Live / Ultra) and expose a clean rollback.
    /// </summary>
    public sealed class XLauncherBackend
    {
        public const string LauncherVersion = "1.0.0";
        public const string DefaultTargetDir = @"D:\ATAS\ATASX\ATAS X";
        public const string TargetExeName = "OFT.PlatformX.exe";
        public const string TargetDllName = "OFT.PlatformX.dll";
        public const string HookName = "ATAS.X.Unlock.Hook.dll";
        public const string HarmonyName = "0Harmony.dll";
        public const string ConfigName = "OFT.PlatformX.runtimeconfig.json";
        public const string HookLogName = "ATAS.X.Unlock.Hook.log";
        public const string TestedVersion = "8.0.17.639";
        public const string ProductTag = "ATASXL";

        private const string ResHook = "ATASXL.Backend.ATAS.X.Unlock.Hook.dll.bin";
        private const string ResHarmony = "ATASXL.Backend.0Harmony.dll.bin";
        private const string ResTemplate = "ATASXL.Backend.RuntimeConfig.template.json";
        private const string ResOfficial = "ATASXL.Backend.RuntimeConfig.official.json";

        private static readonly Regex StartupHooksRegex = new Regex("\"STARTUP_HOOKS\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.Compiled);
        private static readonly Regex HookSupportedRegex = new Regex("\"System\\.StartupHookProvider\\.IsSupported\"\\s*:\\s*true", RegexOptions.Compiled);

        private readonly LauncherBackendOptions _options;
        private readonly byte[] _hookBytes;
        private readonly byte[] _harmonyBytes;
        private readonly string _templateText;
        private readonly string _officialText;
        private readonly string _createdBy;
        private readonly Action<string, string> _log;

        public string ExpectedHookSha256 { get { return _options.ExpectedHookSha256; } }
        public string ExpectedHarmonySha256 { get { return _options.ExpectedHarmonySha256; } }
        public string ExpectedPlatformDllSha256 { get { return _options.ExpectedPlatformDllSha256; } }

        public XLauncherBackend() : this(null) { }

        public XLauncherBackend(LauncherBackendOptions options)
        {
            _options = options ?? new LauncherBackendOptions();
            _log = _options.LogAction ?? LauncherLog.Write;
            _hookBytes = ReadResource(ResHook);
            _harmonyBytes = ReadResource(ResHarmony);
            _templateText = Encoding.UTF8.GetString(ReadResource(ResTemplate));
            _officialText = Encoding.UTF8.GetString(ReadResource(ResOfficial));
            if (!ShaEquals(GetSha256(_hookBytes), _options.ExpectedHookSha256))
                throw new InvalidDataException("启动器内嵌解锁组件校验失败，可执行文件可能已损坏。");
            if (!ShaEquals(GetSha256(_harmonyBytes), _options.ExpectedHarmonySha256))
                throw new InvalidDataException("启动器内嵌 Harmony 组件校验失败，可执行文件可能已损坏。");
            _createdBy = ProductTag + "/" + LauncherVersion;
            _log("backend", "x_backend_init launcher_version=" + LauncherVersion + " tested_app=" + TestedVersion
                + " hook_sha256=" + GetSha256(_hookBytes) + " harmony_sha256=" + GetSha256(_harmonyBytes)
                + " platform_anchor=" + _options.ExpectedPlatformDllSha256 + " hook_bytes=" + _hookBytes.Length);
        }

        // ------------------------------------------------------------------ resources / hashing

        private static byte[] ReadResource(string logicalName)
        {
            Assembly asm = typeof(XLauncherBackend).Assembly;
            using (Stream s = asm.GetManifestResourceStream(logicalName))
            {
                if (s == null) throw new InvalidDataException("启动器内嵌资源缺失：" + logicalName);
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        public static string GetSha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string GetFileSha256(string path)
        {
            if (!File.Exists(path)) return null;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static bool ShaEquals(string a, string b)
        {
            return !String.IsNullOrEmpty(a) && !String.IsNullOrEmpty(b) && String.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool SamePath(string a, string b)
        {
            return !String.IsNullOrEmpty(a) && !String.IsNullOrEmpty(b) && String.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private void LogLine(string channel, string message) { try { _log(channel, message); } catch { } }

        private static void Emit(Action<LauncherEvent> emit, string code, string tag, string text, ActivityKind kind)
        {
            if (emit == null) return;
            try { emit(new LauncherEvent { Code = code, Tag = tag, Text = text, Kind = kind }); } catch { }
        }

        // ------------------------------------------------------------------ paths / validation

        private static string NormalizeQuoteTrim(string raw)
        {
            if (raw == null) return null;
            string s = raw.Trim();
            if (s.Length >= 2 && ((s[0] == '"' && s[s.Length - 1] == '"') || (s[0] == '\'' && s[s.Length - 1] == '\'')))
                s = s.Substring(1, s.Length - 2).Trim();
            return s;
        }

        private static bool IsTargetDir(string dir)
        {
            try
            {
                return !String.IsNullOrEmpty(dir)
                    && File.Exists(Path.Combine(dir, TargetExeName))
                    && File.Exists(Path.Combine(dir, TargetDllName));
            }
            catch { return false; }
        }

        /// <summary>Accept either the ATAS X folder itself or its parent (…\ATASX).</summary>
        private static string ResolveTargetDir(string dir)
        {
            if (String.IsNullOrEmpty(dir)) return null;
            try
            {
                if (IsTargetDir(dir)) return dir;
                string nested = Path.Combine(dir, "ATAS X");
                if (IsTargetDir(nested)) return nested;
            }
            catch { }
            return null;
        }

        public bool IsUsableManualDirectory(string raw, out string normalized, out string reason)
        {
            normalized = null;
            reason = null;
            string s = NormalizeQuoteTrim(raw);
            if (String.IsNullOrWhiteSpace(s)) { reason = "empty"; return false; }
            string full;
            try
            {
                if (s.IndexOfAny(Path.GetInvalidPathChars()) >= 0) { reason = "invalid-path-syntax"; return false; }
                if (!Path.IsPathFullyQualified(s)) { reason = "invalid-path-syntax"; return false; }
                full = Path.GetFullPath(s);
            }
            catch { reason = "invalid-path-syntax"; return false; }

            try
            {
                if (File.Exists(full)) full = Path.GetDirectoryName(full);
                if (String.IsNullOrEmpty(full) || !Directory.Exists(full)) { reason = "directory-missing"; return false; }
                string resolved = ResolveTargetDir(full);
                if (resolved != null) { normalized = resolved; return true; }
                normalized = full;
                reason = "target-exe-missing";
                return false;
            }
            catch { reason = "directory-missing"; return false; }
        }

        // ------------------------------------------------------------------ detection

        public DetectionResult DetectTarget()
        {
            string source;
            string dir = FindTargetDir(out source);
            if (dir == null)
            {
                LogLine("detect", "detect_result found=false");
                return new DetectionResult { Found = false };
            }
            LogLine("detect", "detect_result found=true source=" + source + " path=" + dir);
            return new DetectionResult { Found = true, Path = dir, Source = source };
        }

        private string FindTargetDir(out string source)
        {
            source = null;
            if (!String.IsNullOrWhiteSpace(_options.TargetDirOverride))
            {
                // Explicit test seam: look ONLY at the overridden directory, never fall back.
                string over = ResolveTargetDir(_options.TargetDirOverride);
                if (over != null) { source = "override"; return over; }
                return null;
            }

            // 1) A running ATAS X instance is the strongest signal.
            try
            {
                foreach (Process p in Process.GetProcessesByName("OFT.PlatformX"))
                {
                    try
                    {
                        string path = p.MainModule != null ? p.MainModule.FileName : null;
                        string dir = String.IsNullOrEmpty(path) ? null : ResolveTargetDir(Path.GetDirectoryName(path));
                        if (dir != null && SamePath(Path.GetFileName(path), TargetExeName)) { source = "running-process"; return dir; }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }

            // 2) Standard install location.
            string standard = ResolveTargetDir(DefaultTargetDir);
            if (standard != null) { source = "default-dir"; return standard; }

            // 3) Uninstall registry entries (ATAS X / ATASX only).
            foreach (string dir in RegistryCandidates())
            {
                string r = ResolveTargetDir(dir);
                if (r != null) { source = "registry"; return r; }
            }

            // 4) Desktop / Start menu shortcuts.
            foreach (string dir in ShortcutCandidates())
            {
                string r = ResolveTargetDir(dir);
                if (r != null) { source = "shortcut"; return r; }
            }

            // 5) Sibling folders of common install roots.
            try
            {
                foreach (string root in new[] { @"D:\ATAS", @"C:\ATAS", @"C:\Program Files\ATAS", @"C:\Program Files (x86)\ATAS" })
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string sub in Directory.GetDirectories(root))
                    {
                        string r = ResolveTargetDir(sub);
                        if (r != null) { source = "sibling-scan"; return r; }
                    }
                }
            }
            catch { }
            return null;
        }

        private static IEnumerable<string> RegistryCandidates()
        {
            List<string> list = new List<string>();
            RegistryKey[] roots = { Registry.LocalMachine, Registry.CurrentUser };
            string[] uninstall = { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" };
            foreach (RegistryKey root in roots)
            {
                foreach (string sub in uninstall)
                {
                    try
                    {
                        using (RegistryKey key = root.OpenSubKey(sub))
                        {
                            if (key == null) continue;
                            foreach (string name in key.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey sk = key.OpenSubKey(name))
                                    {
                                        if (sk == null) continue;
                                        string display = sk.GetValue("DisplayName") as string;
                                        string install = sk.GetValue("InstallLocation") as string;
                                        string icon = sk.GetValue("DisplayIcon") as string;
                                        bool isAtas = (!String.IsNullOrEmpty(display) && display.IndexOf("ATAS", StringComparison.OrdinalIgnoreCase) >= 0);
                                        if (!isAtas && String.IsNullOrEmpty(install) && String.IsNullOrEmpty(icon)) continue;
                                        if (!String.IsNullOrWhiteSpace(install)) list.Add(NormalizeQuoteTrim(install));
                                        string iconPath = NormalizeQuoteTrim(icon);
                                        if (!String.IsNullOrWhiteSpace(iconPath))
                                        {
                                            int comma = iconPath.IndexOf(',');
                                            if (comma >= 0) iconPath = iconPath.Substring(0, comma);
                                            iconPath = NormalizeQuoteTrim(iconPath);
                                            if (iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) list.Add(Path.GetDirectoryName(iconPath));
                                            else list.Add(iconPath);
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            return list;
        }

        private static IEnumerable<string> ShortcutCandidates()
        {
            List<string> list = new List<string>();
            string[] folders =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            };
            string[] names = { "ATAS X.lnk", "ATAS X 测试版.lnk", "ATASX.lnk" };
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = null;
            if (shellType != null) { try { shell = Activator.CreateInstance(shellType); } catch { shell = null; } }
            if (shell == null) return list;
            try
            {
                foreach (string folder in folders)
                {
                    if (String.IsNullOrEmpty(folder)) continue;
                    foreach (string name in names)
                    {
                        string lnk = Path.Combine(folder, name);
                        if (!File.Exists(lnk)) continue;
                        try
                        {
                            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                            string target = shellType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
                            if (!String.IsNullOrWhiteSpace(target)) list.Add(Path.GetDirectoryName(NormalizeQuoteTrim(target)));
                        }
                        catch { }
                    }
                }
            }
            finally { try { Marshal.FinalReleaseComObject(shell); } catch { } }
            return list;
        }

        public int GetRunningTargetPid(string targetDir)
        {
            string wanted = String.IsNullOrWhiteSpace(targetDir) ? null : ResolveTargetDir(targetDir.Trim());
            try
            {
                foreach (Process p in Process.GetProcessesByName("OFT.PlatformX"))
                {
                    try
                    {
                        bool match = false;
                        string path = null;
                        try { path = p.MainModule != null ? p.MainModule.FileName : null; } catch { path = null; }
                        if (wanted == null)
                        {
                            match = (path == null) || SamePath(ResolveTargetDir(Path.GetDirectoryName(path)), wanted) || SamePath(Path.GetFileName(path), TargetExeName);
                        }
                        else if (path != null)
                        {
                            match = SamePath(ResolveTargetDir(Path.GetDirectoryName(path)), wanted);
                        }
                        if (match) return p.Id;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return 0;
        }

        public int GetAnyRunningTargetPid() { return GetRunningTargetPid(null); }

        // ------------------------------------------------------------------ config templates

        public string GenerateEnabledConfig(string targetDir)
        {
            // Template: "STARTUP_HOOKS": "__TARGET_DIR__\\ATAS.X.Unlock.Hook.dll"
            string safeDir = targetDir.TrimEnd('\\').Replace("\\", "\\\\");
            return _templateText.Replace("__TARGET_DIR__", safeDir);
        }

        public string GenerateOfficialConfig() { return _officialText; }

        public bool ValidateEnabledConfig(string json, string expectedHookPath)
        {
            if (String.IsNullOrEmpty(json) || String.IsNullOrEmpty(expectedHookPath)) return false;
            if (!HookSupportedRegex.IsMatch(json)) return false;
            Match m = StartupHooksRegex.Match(json);
            if (!m.Success) return false;
            string hook = Regex.Unescape(m.Groups[1].Value);
            return SamePath(hook, expectedHookPath);
        }

        public bool ValidateDisabledConfig(string json)
        {
            if (String.IsNullOrEmpty(json)) return false;
            if (HookSupportedRegex.IsMatch(json)) return false;
            Match m = StartupHooksRegex.Match(json);
            if (m.Success && !String.IsNullOrWhiteSpace(m.Groups[1].Value)) return false;
            return true;
        }

        // ------------------------------------------------------------------ file helpers

        private static byte[] Utf8NoBom(string text) { return new UTF8Encoding(false).GetBytes(text); }

        private static void AtomicWriteBytes(string path, byte[] bytes)
        {
            string temp = path + ".tmp_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Replace(temp, path, null, true);
                else File.Move(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private string CreateBackup(string targetDir)
        {
            string baseName = "HookBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff");
            string dir = Path.Combine(targetDir, baseName);
            int n = 1;
            while (Directory.Exists(dir)) { dir = Path.Combine(targetDir, baseName + "_" + n.ToString()); n++; }
            Directory.CreateDirectory(dir);
            List<string> copied = new List<string>();
            List<string> missing = new List<string>();
            foreach (string name in new[] { ConfigName, HookName, HarmonyName })
            {
                string src = Path.Combine(targetDir, name);
                if (File.Exists(src)) { File.Copy(src, Path.Combine(dir, name), true); copied.Add(name); }
                else missing.Add(name);
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"created\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",");
            sb.AppendLine("  \"createdBy\": \"" + _createdBy + "\",");
            sb.AppendLine("  \"targetDir\": \"" + JsonEscape(targetDir) + "\",");
            sb.AppendLine("  \"note\": \"Pre-modification backup. Rollback writes the official runtimeconfig and removes the launcher-deployed hook.\",");
            sb.AppendLine("  \"files\": [" + String.Join(", ", copied.Select(delegate(string c) { return "\"" + JsonEscape(c) + "\""; })) + "],");
            sb.AppendLine("  \"missingBeforeDeploy\": [" + String.Join(", ", missing.Select(delegate(string c) { return "\"" + JsonEscape(c) + "\""; })) + "]");
            sb.AppendLine("}");
            File.WriteAllBytes(Path.Combine(dir, "_launcher_backup_manifest.json"), Utf8NoBom(sb.ToString()));
            LogLine("backup", "backup_created dir=" + dir + " files=" + String.Join(",", copied.ToArray()));
            return dir;
        }

        private static string ReadTextShared(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }

        private static string ReadAppended(string path, ref long offset)
        {
            if (!File.Exists(path)) return "";
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (offset < 0 || offset > fs.Length) offset = 0;
                    fs.Seek(offset, SeekOrigin.Begin);
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        string text = sr.ReadToEnd();
                        offset = fs.Position;
                        return text;
                    }
                }
            }
            catch { return ""; }
        }

        // ------------------------------------------------------------------ window focus

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

        public static bool BringToFront(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                IntPtr best = IntPtr.Zero;
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    uint wp;
                    GetWindowThreadProcessId(h, out wp);
                    if (wp == (uint)pid && IsWindowVisible(h)) { best = h; return false; }
                    return true;
                }, IntPtr.Zero);
                if (best == IntPtr.Zero) return false;
                ShowWindow(best, 9);
                SetForegroundWindow(best);
                return true;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ launch

        public OperationResult Launch(string requestedDir, Action<LauncherEvent> emit = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            string normalized, reason;
            if (!IsUsableManualDirectory(requestedDir, out normalized, out reason))
            {
                string msg = "未找到有效的 ATAS X 安装目录（" + (reason ?? "invalid") + "）。";
                LogLine("launch", "launch_rejected reason=" + reason + " raw=" + (requestedDir ?? "<null>"));
                Emit(emit, "error", "目录无效", msg, ActivityKind.Error);
                return new OperationResult { Success = false, Code = 10, Detail = msg };
            }
            string dir = normalized;
            LogLine("launch", "launch_request target=" + dir + " launcher=" + _createdBy);
            Emit(emit, "launch_begin", "准备中", "正在检查 ATAS X 组件并准备启动…", ActivityKind.Start);

            if (cancellationToken.IsCancellationRequested)
                return FailWithLog(emit, 42, "已取消", "启动流程已取消。", "cancelled-before-start");

            int existing = GetRunningTargetPid(dir);
            if (existing > 0)
            {
                bool focused = BringToFront(existing);
                LogLine("launch", "already_running pid=" + existing + " focus=" + focused);
                Emit(emit, "already_running", "实例复用", "检测到 ATAS X 正在运行（PID " + existing + "），已切换到现有窗口。", ActivityKind.Note);
                return new OperationResult { Success = true, Code = 0, Detail = "already_running", ReusedExistingInstance = true, ProcessId = existing };
            }

            string configPath = Path.Combine(dir, ConfigName);
            string hookPath = Path.Combine(dir, HookName);
            string harmonyPath = Path.Combine(dir, HarmonyName);
            string backupDir = null;

            try
            {
                string existingHarmonySha = GetFileSha256(harmonyPath);
                string existingHookSha = GetFileSha256(hookPath);
                string existingConfig = ReadTextShared(configPath);
                bool harmonyOk = ShaEquals(existingHarmonySha, _options.ExpectedHarmonySha256);
                bool hookOk = ShaEquals(existingHookSha, _options.ExpectedHookSha256);
                bool configOk = ValidateEnabledConfig(existingConfig, hookPath);
                LogLine("launch", "component_check harmony_ok=" + harmonyOk + " hook_ok=" + hookOk + " config_ok=" + configOk);

                if (harmonyOk && hookOk && configOk)
                {
                    Emit(emit, "components_valid", "组件就绪", "核心组件完整，正在唤起 ATAS X…", ActivityKind.Note);
                    LogLine("launch", "components_valid reused=true");
                }
                else
                {
                    backupDir = CreateBackup(dir);
                    Emit(emit, "deploy_begin", "自动部署", "首次运行或组件需要修复，正在备份并部署…", ActivityKind.Start);
                    LogLine("launch", "deploy_begin backup=" + backupDir);

                    AtomicWriteBytes(harmonyPath, _harmonyBytes);
                    AtomicWriteBytes(hookPath, _hookBytes);
                    AtomicWriteBytes(configPath, Utf8NoBom(GenerateEnabledConfig(dir)));

                    string vHarmony = GetFileSha256(harmonyPath);
                    string vHook = GetFileSha256(hookPath);
                    string vConfig = ReadTextShared(configPath);
                    bool ok = ShaEquals(vHarmony, _options.ExpectedHarmonySha256) && ShaEquals(vHook, _options.ExpectedHookSha256) && ValidateEnabledConfig(vConfig, hookPath);
                    LogLine("launch", "deploy_verify ok=" + ok + " harmony_sha256=" + vHarmony + " hook_sha256=" + vHook + " config_enabled=" + ValidateEnabledConfig(vConfig, hookPath));
                    if (!ok)
                        return FailWithLog(emit, 16, "部署失败", "解锁组件部署后校验失败，请检查磁盘权限或安全软件拦截。", "deploy-verify-failed");
                    Emit(emit, "deploy_success", "组件就绪", "解锁组件已部署，正在唤起 ATAS X…", ActivityKind.Note);
                }
            }
            catch (Exception ex)
            {
                LogLine("launch", "deploy_exception " + ex.GetType().Name + ": " + ex.Message);
                Emit(emit, "error", "部署失败", "部署解锁组件时出错：" + ex.Message, ActivityKind.Error);
                return new OperationResult { Success = false, Code = 16, Detail = ex.Message, BackupPath = backupDir };
            }

            if (cancellationToken.IsCancellationRequested)
                return FailWithLog(emit, 42, "已取消", "启动流程已取消。", "cancelled-before-spawn");

            // Informational version anchor only — never block on an updated core DLL.
            try
            {
                string dllPath = Path.Combine(dir, TargetDllName);
                string coreSha = GetFileSha256(dllPath);
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(dllPath);
                string ver = fvi != null ? fvi.FileVersion : "?";
                bool anchor = ShaEquals(coreSha, _options.ExpectedPlatformDllSha256);
                LogLine("launch", "target_version file_version=" + ver + " dll_sha256=" + coreSha + " tested_anchor=" + anchor.ToString().ToLowerInvariant());
                if (!anchor) LogLine("launch", "version_note core binary differs from tested 8.0.17.639 anchor; continuing with name-based StartupHook");
                Emit(emit, "launch_begin", "准备启动", "正在启动 ATAS X " + (String.IsNullOrEmpty(ver) ? "" : ver + " ") + "…", ActivityKind.Start);
            }
            catch (Exception ex) { LogLine("launch", "version_read_failed " + ex.Message); }

            string hookLogPath = !String.IsNullOrWhiteSpace(_options.HookLogPathOverride) ? _options.HookLogPathOverride : Path.Combine(Path.GetTempPath(), HookLogName);
            long offset = 0;
            try { if (File.Exists(hookLogPath)) offset = new FileInfo(hookLogPath).Length; } catch { offset = 0; }
            LogLine("launch", "hook_log_watch path=" + hookLogPath + " base_offset=" + offset);

            Process app;
            try
            {
                string exePath = Path.Combine(dir, TargetExeName);
                ProcessStartInfo psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                    WorkingDirectory = dir
                };
                // Belt and braces: environment variable takes precedence over the runtimeconfig value.
                psi.EnvironmentVariables["DOTNET_STARTUP_HOOKS"] = hookPath;
                app = Process.Start(psi);
                if (app == null)
                    return FailWithLog(emit, 13, "启动失败", "未能创建 ATAS X 进程。", "process-start-null");
            }
            catch (Exception ex)
            {
                LogLine("launch", "spawn_exception " + ex.GetType().Name + ": " + ex.Message);
                Emit(emit, "error", "启动失败", "启动 ATAS X 时出错：" + ex.Message, ActivityKind.Error);
                return new OperationResult { Success = false, Code = 13, Detail = ex.Message, BackupPath = backupDir };
            }

            int pid = 0;
            try { pid = app.Id; } catch { }
            LogLine("launch", "process_started pid=" + pid + " exe=" + Path.Combine(dir, TargetExeName) + " startup_hook_env=set");
            return WaitForReady(app, pid, hookLogPath, ref offset, backupDir, emit, cancellationToken);
        }

        private OperationResult FailWithLog(Action<LauncherEvent> emit, int code, string tag, string text, string detail)
        {
            LogLine("launch", "failure code=" + code + " detail=" + detail);
            Emit(emit, "error", tag, text, ActivityKind.Error);
            return new OperationResult { Success = false, Code = code, Detail = detail ?? text };
        }

        private OperationResult WaitForReady(Process app, int pid, string hookLogPath, ref long offset, string backupDir, Action<LauncherEvent> emit, CancellationToken token)
        {
            bool hookReady = false;
            bool authRewritten = false;
            bool manualEmitted = false;
            DateTime startUtc = DateTime.UtcNow;
            DateTime? authUtc = null;
            string lastTitle = null;
            StringBuilder seen = new StringBuilder();
            Regex rewrittenRegex = new Regex("LogonResponse rewritten[^\\r\\n]*", RegexOptions.Compiled);
            int poll = Math.Max(50, _options.PollIntervalMs);

            while (true)
            {
                if (token.IsCancellationRequested)
                {
                    LogLine("launch", "cancelled_by_caller pid=" + pid);
                    Emit(emit, "error", "已取消", "已停止等待登录确认；ATAS X 仍在运行。", ActivityKind.Error);
                    return new OperationResult { Success = false, Code = 42, Detail = "cancelled", ProcessId = pid, BackupPath = backupDir };
                }

                bool exited = false;
                int exitCode = -1;
                try { exited = app.HasExited; if (exited) exitCode = app.ExitCode; } catch { }
                if (exited)
                {
                    LogLine("launch", "process_exited_before_success pid=" + pid + " exit_code=" + exitCode);
                    Emit(emit, "error", "提前退出", "ATAS X 在确认授权前退出（退出码 " + exitCode + "），请查看日志后重试。", ActivityKind.Error);
                    return new OperationResult { Success = false, Code = 15, Detail = "process-exited code=" + exitCode, ProcessId = pid, BackupPath = backupDir };
                }

                string title = "";
                try { title = app.MainWindowTitle ?? ""; } catch { }
                if (title != lastTitle)
                {
                    lastTitle = title;
                    LogLine("launch", "window_title_changed pid=" + pid + " title=" + title);
                }

                string chunk = ReadAppended(hookLogPath, ref offset);
                if (chunk.Length > 0)
                {
                    seen.Append(chunk);
                    foreach (string line in chunk.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        LogLine("hook", line);
                }
                string seenText = seen.ToString();

                if (seenText.IndexOf("hook init FAILED", StringComparison.OrdinalIgnoreCase) >= 0
                    || seenText.IndexOf("harmony: init failed", StringComparison.OrdinalIgnoreCase) >= 0
                    || seenText.IndexOf("Harmony init failed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    LogLine("launch", "hook_init_failed pid=" + pid);
                    Emit(emit, "error", "钩子失败", "解锁钩子加载失败，请查看 %TEMP%\\ATAS.X.Unlock.Hook.log。", ActivityKind.Error);
                    return new OperationResult { Success = false, Code = 17, Detail = "hook-init-failed", ProcessId = pid, BackupPath = backupDir };
                }

                if (!hookReady && seenText.IndexOf("hook ready", StringComparison.Ordinal) >= 0)
                {
                    if (seenText.IndexOf("harmony=on", StringComparison.Ordinal) >= 0)
                    {
                        hookReady = true;
                        LogLine("launch", "hook_ready pid=" + pid + " harmony=on");
                        Emit(emit, "hook_ready", "钩子就绪", "解锁钩子已加载，Harmony 补丁已就绪；请手动登录。", ActivityKind.Note);
                    }
                    else if (seenText.IndexOf("harmony=off", StringComparison.Ordinal) >= 0 || seenText.IndexOf("harmony=fail", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        LogLine("launch", "hook_ready_without_harmony pid=" + pid);
                        Emit(emit, "error", "补丁失败", "Harmony 未能加载，解锁补丁未应用；请查看勾子日志。", ActivityKind.Error);
                        return new OperationResult { Success = false, Code = 18, Detail = "harmony-off", ProcessId = pid, BackupPath = backupDir };
                    }
                }

                if (!authRewritten)
                {
                    foreach (Match m in rewrittenRegex.Matches(seenText))
                    {
                        if (m.Value.IndexOf("Live", StringComparison.OrdinalIgnoreCase) >= 0 && m.Value.IndexOf("Ultra", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            authRewritten = true;
                            authUtc = DateTime.UtcNow;
                            LogLine("launch", "auth_rewritten pid=" + pid + " evidence=\"" + m.Value.Trim() + "\"");
                            Emit(emit, "auth_rewritten", "授权确认", "授权已改写为 Live · Ultra，等待进入主界面。", ActivityKind.Note);
                            break;
                        }
                    }
                }

                double elapsedMs = (DateTime.UtcNow - startUtc).TotalMilliseconds;
                if (hookReady && !manualEmitted && (title.Length > 0 || elapsedMs > 800))
                {
                    manualEmitted = true;
                    LogLine("launch", "manual_login_waiting pid=" + pid + " title=" + title);
                    Emit(emit, "manual_login_waiting", "等待登录", "请前往 ATAS X 登录窗口手动登录；登录响应将由解锁组件改写为 Live · Ultra。", ActivityKind.Note);
                }

                if (hookReady && authRewritten && authUtc.HasValue)
                {
                    double sinceAuth = (DateTime.UtcNow - authUtc.Value).TotalMilliseconds;
                    if (sinceAuth >= Math.Max(0, _options.PostAuthSettleMs))
                    {
                        bool focused = BringToFront(pid);
                        string appTitle = "";
                        try { appTitle = app.MainWindowTitle ?? ""; } catch { }
                        LogLine("launch", "login_success pid=" + pid + " main_window_title=" + appTitle + " focus=" + focused);
                        LogLine("launch", "launch_success pid=" + pid + " auth=Live/Ultra tariff=Ultra backup=" + (backupDir ?? "<none>"));
                        Emit(emit, "login_success", "已登录", "手动登录成功，已进入 ATAS X 主界面。", ActivityKind.Note);
                        Emit(emit, "success", "运行稳定", "ATAS X " + TestedVersion + " 已就绪，可以开始使用。", ActivityKind.Success);
                        return new OperationResult { Success = true, Code = 0, Detail = "login_success", ProcessId = pid, BackupPath = backupDir };
                    }
                }

                if (!hookReady && _options.StartupTimeoutMs > 0 && elapsedMs > _options.StartupTimeoutMs)
                {
                    LogLine("launch", "hook_ready_timeout pid=" + pid + " elapsed_ms=" + (int)elapsedMs + " hook_log=" + hookLogPath + " hook_log_exists=" + File.Exists(hookLogPath));
                    Emit(emit, "error", "等待超时", "等待解锁钩子加载超时，请查看 %TEMP%\\ATAS.X.Unlock.Hook.log 与启动器日志。", ActivityKind.Error);
                    return new OperationResult { Success = false, Code = 19, Detail = "hook-ready-timeout", ProcessId = pid, BackupPath = backupDir };
                }
                if (hookReady && !authRewritten && _options.LoginTimeoutMs > 0 && elapsedMs > _options.LoginTimeoutMs)
                {
                    LogLine("launch", "login_timeout pid=" + pid + " elapsed_ms=" + (int)elapsedMs);
                    Emit(emit, "error", "登录超时", "等待手动登录确认超时；ATAS X 仍在运行，可继续登录或关闭后重试。", ActivityKind.Error);
                    return new OperationResult { Success = false, Code = 20, Detail = "login-timeout", ProcessId = pid, BackupPath = backupDir };
                }

                Thread.Sleep(poll);
            }
        }

        // ------------------------------------------------------------------ rollback

        public OperationResult Rollback(string requestedDir, Action<LauncherEvent> emit = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            string normalized, reason;
            if (!IsUsableManualDirectory(requestedDir, out normalized, out reason))
            {
                string msg = "尚未找到可回滚的 ATAS X 目录（" + (reason ?? "invalid") + "）。";
                LogLine("rollback", "rollback_rejected reason=" + reason + " raw=" + (requestedDir ?? "<null>"));
                Emit(emit, "error", "目录无效", msg, ActivityKind.Error);
                return new OperationResult { Success = false, Code = 30, Detail = msg };
            }
            string dir = normalized;
            int pid = GetRunningTargetPid(dir);
            if (pid > 0)
            {
                string msg = "检测到 ATAS X 正在运行（PID " + pid + "），请先关闭后回滚。";
                LogLine("rollback", "rollback_rejected running_pid=" + pid);
                Emit(emit, "error", "正在运行", msg, ActivityKind.Error);
                return new OperationResult { Success = false, Code = 31, Detail = msg, ProcessId = pid };
            }

            Emit(emit, "rollback_begin", "回滚中", "正在恢复官方授权配置…", ActivityKind.Rollback);
            LogLine("rollback", "rollback_request target=" + dir + " launcher=" + _createdBy);
            string configPath = Path.Combine(dir, ConfigName);
            string hookPath = Path.Combine(dir, HookName);
            string harmonyPath = Path.Combine(dir, HarmonyName);
            try
            {
                AtomicWriteBytes(configPath, _officialBytesForRollback());
                if (File.Exists(hookPath)) { File.Delete(hookPath); LogLine("rollback", "hook_removed path=" + hookPath); }
                else LogLine("rollback", "hook_absent path=" + hookPath);

                // Restore the pre-deployment Harmony from the newest backup that captured it.
                string harmonyAction = "absent";
                string backupWithHarmony = null;
                try
                {
                    foreach (string b in Directory.GetDirectories(dir, "HookBackup_*").OrderByDescending(delegate(string s) { return s; }, StringComparer.OrdinalIgnoreCase))
                    {
                        if (File.Exists(Path.Combine(b, HarmonyName))) { backupWithHarmony = b; break; }
                    }
                }
                catch { }
                if (backupWithHarmony != null)
                {
                    File.Copy(Path.Combine(backupWithHarmony, HarmonyName), harmonyPath, true);
                    harmonyAction = "restored-from-backup:" + Path.GetFileName(backupWithHarmony);
                }
                else if (File.Exists(harmonyPath) && ShaEquals(GetFileSha256(harmonyPath), _options.ExpectedHarmonySha256))
                {
                    File.Delete(harmonyPath);
                    harmonyAction = "deleted-launcher-copy";
                }
                else if (File.Exists(harmonyPath)) harmonyAction = "kept-foreign-copy";

                string configAfter = ReadTextShared(configPath);
                bool configDisabled = ValidateDisabledConfig(configAfter);
                bool hookGone = !File.Exists(hookPath);
                bool harmonyBad = ShaEquals(GetFileSha256(harmonyPath), _options.ExpectedHarmonySha256); // our 2.4.3 must not remain
                int backups = 0;
                try { backups = Directory.GetDirectories(dir, "HookBackup_*").Length; } catch { }
                LogLine("rollback", "rollback_result success=" + (configDisabled && hookGone && !harmonyBad) + " config_disabled=" + configDisabled + " hook_absent=" + hookGone + " harmony_action=" + harmonyAction + " backups_retained=" + backups);
                if (!configDisabled || !hookGone || harmonyBad)
                {
                    Emit(emit, "error", "回滚未完成", "回滚后校验未通过，请检查 ATAS X 目录文件与权限。", ActivityKind.Error);
                    return new OperationResult { Success = false, Code = 32, Detail = "rollback-verify-failed" };
                }
                Emit(emit, "rollback_success", "已回滚", "回滚已完成，官方授权配置已恢复；历史备份与安装脚本已保留。", ActivityKind.Rollback);
                return new OperationResult { Success = true, Code = 0, Detail = "rollback_ok", BackupPath = dir };
            }
            catch (Exception ex)
            {
                LogLine("rollback", "rollback_exception " + ex.GetType().Name + ": " + ex.Message);
                Emit(emit, "error", "回滚未完成", "回滚时出错：" + ex.Message, ActivityKind.Error);
                return new OperationResult { Success = false, Code = 32, Detail = ex.Message };
            }
        }

        private byte[] _officialBytesForRollback() { return Utf8NoBom(_officialText); }
    }
}
