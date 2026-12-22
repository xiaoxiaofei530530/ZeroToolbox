using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace AtasToolbox.Classic
{
    public static class LauncherLog
    {
        private static readonly object Gate = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static string _path;

        public static string FilePath { get { return _path; } }

        public static string Initialize(string rootOverride = null)
        {
            if (_path != null) return _path;
            string stamp = DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
            string dir = rootOverride;
            if (String.IsNullOrWhiteSpace(dir))
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (String.IsNullOrWhiteSpace(local)) local = Path.GetTempPath();
                dir = Path.Combine(local, "ATASLauncherBento", "logs");
            }
            if (TryOpen(dir, stamp, false)) return _path;
            if (rootOverride == null)
            {
                if (TryOpen(Path.Combine(Path.GetTempPath(), "ATASLauncherBento", "logs"), stamp, true)) return _path;
                try
                {
                    string exe = Environment.ProcessPath;
                    if (!String.IsNullOrWhiteSpace(exe) && TryOpen(Path.Combine(Path.GetDirectoryName(exe), "logs"), stamp, true))
                        return _path;
                }
                catch { }
            }
            return null;
        }

        private static bool TryOpen(string dir, string stamp, bool fallback)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string candidate = Path.Combine(dir, "launcher_" + stamp + ".log");
                using (FileStream fs = new FileStream(candidate, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    byte[] marker = Utf8NoBom.GetBytes(fallback
                        ? "---- ATASLauncherBento fallback log opened ----\r\n"
                        : "---- ATASLauncherBento log opened ----\r\n");
                    fs.Write(marker, 0, marker.Length);
                }
                _path = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void Write(string mode, string message)
        {
            string path = _path;
            if (path == null) return;
            try
            {
                string clean = (message ?? "").Replace("\r\n", " | ").Replace("\n", " | ");
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)
                    + " [" + mode + "] " + clean + "\r\n";
                lock (Gate)
                {
                    File.AppendAllText(path, line, Utf8NoBom);
                }
            }
            catch { }
        }
    }

    public sealed class LauncherBackendOptions
    {
        public string ExpectedHookSha256 { get; set; }
        public string ExpectedHarmonySha256 { get; set; }
        public string ExpectedPlatformDllSha256 { get; set; }
        public byte[] HookBytes { get; set; }
        public byte[] HarmonyBytes { get; set; }
        public string TemplateText { get; set; }
        public int LoginTimeoutMs { get; set; }
        public int PollIntervalMs { get; set; }
        public Action<string, string> LogAction { get; set; }
        public string CreatedByLabel { get; set; }
        public string DefaultTargetDir { get; set; }
        // Verification seam only. Null in production: DetectClassic uses the real local installation lookup.
        public Func<DetectionResult> AutoDetectOverride { get; set; }
        // Verification seam only. Null in production: follow the official user's application log.
        public string ApplicationLogPathOverride { get; set; }
    }

    public sealed class ClassicLauncherBackend
    {
        public const string LauncherVersion = "5.0.0";
        public const string ClassicExeName = "OFT.Platform.exe";
        public const string ClassicDllName = "OFT.Platform.dll";
        public const string HookName = "ATAS.Unlock.Hook.dll";
        public const string HarmonyName = "0Harmony.dll";
        public const string ConfigName = "OFT.Platform.runtimeconfig.json";
        public const string ExpectedHookSha256Default = "059b8895aa242253515d1caf14217e363dfce8d54a156a796411b6341fd0335f";
        public const string ExpectedHarmonySha256Default = "f7d167b2500808c6c2ad6e38b6efa2741a2b809f79b0e92c36e4a7079c38d9bb";
        public const string ExpectedPlatformDllSha256Default = "baece714e67e2310c18eb3240f363a5d112e5ab3d89ee820cc97f39dd1f86bde";
        public const string DefaultClassicDir = @"D:\ATAS\ATAS Platform";
        private const string HookResource = "ATASLauncherB.ATAS.Unlock.Hook.dll.bin";
        private const string HarmonyResource = "ATASLauncherB.0Harmony.dll.bin";
        private const string TemplateResource = "ATASLauncherB.RuntimeConfig.template.json";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly string[] ManagedFiles = new string[] { ConfigName, HookName, HarmonyName };
        private static readonly Regex StartupHooksRegex = new Regex(
            "\"STARTUP_HOOKS\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"",
            RegexOptions.CultureInvariant);

        private readonly string _expectedHookSha;
        private readonly string _expectedHarmonySha;
        private readonly string _expectedPlatformSha;
        private readonly byte[] _hookBytes;
        private readonly byte[] _harmonyBytes;
        private readonly string _templateText;
        private readonly int _loginTimeoutMs;
        private readonly int _pollIntervalMs;
        private readonly Action<string, string> _logAction;
        private readonly string _createdBy;
        private readonly string _defaultTargetDir;
        private readonly Func<DetectionResult> _autoDetectOverride;
        private readonly string _appLogPathOverride;
        private readonly LoginUpdateGuard _updateGuard = new LoginUpdateGuard();
        private string _mode = "core";

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public ClassicLauncherBackend(LauncherBackendOptions options = null)
        {
            options = options ?? new LauncherBackendOptions();
            Assembly asm = typeof(ClassicLauncherBackend).Assembly;
            _hookBytes = options.HookBytes ?? ReadResourceBytes(asm, HookResource);
            _harmonyBytes = options.HarmonyBytes ?? ReadResourceBytes(asm, HarmonyResource);
            _templateText = options.TemplateText ?? ReadResourceText(asm, TemplateResource);
            _expectedHookSha = (options.ExpectedHookSha256 ?? ExpectedHookSha256Default).ToLowerInvariant();
            _expectedHarmonySha = (options.ExpectedHarmonySha256 ?? ExpectedHarmonySha256Default).ToLowerInvariant();
            _expectedPlatformSha = (options.ExpectedPlatformDllSha256 ?? ExpectedPlatformDllSha256Default).ToLowerInvariant();
            // Manual sign-in has no production deadline: the user may take as long
            // as needed at the login screen. A positive value is an explicit
            // timeout for controlled verification only.
            _loginTimeoutMs = options.LoginTimeoutMs;
            _pollIntervalMs = options.PollIntervalMs > 0 ? options.PollIntervalMs : 350;
            _logAction = options.LogAction;
            _createdBy = options.CreatedByLabel ?? ("ATASClassicLauncherBento " + LauncherVersion);
            _defaultTargetDir = options.DefaultTargetDir ?? DefaultClassicDir;
            _autoDetectOverride = options.AutoDetectOverride;
            _appLogPathOverride = options.ApplicationLogPathOverride;
            string actualHook = Sha256(_hookBytes);
            string actualHarmony = Sha256(_harmonyBytes);
            if (actualHook != _expectedHookSha || actualHarmony != _expectedHarmonySha)
                throw new InvalidDataException("启动器内嵌组件校验失败，可执行文件可能已损坏。");
            Log("core", "embedded_verify hook=OK sha256=" + actualHook + " bytes=" + _hookBytes.Length
                + " harmony=OK sha256=" + actualHarmony + " bytes=" + _harmonyBytes.Length
                + " platform_expected=" + _expectedPlatformSha);
        }

        public string HookSha256 { get { return _expectedHookSha; } }
        public string HarmonySha256 { get { return _expectedHarmonySha; } }
        public string PlatformDllSha256 { get { return _expectedPlatformSha; } }

        private void Log(string mode, string message)
        {
            if (_logAction != null) _logAction(mode, message);
            else LauncherLog.Write(mode, message);
        }

        private static string ReadResourceText(Assembly asm, string name)
        {
            using (Stream s = asm.GetManifestResourceStream(name))
            {
                if (s == null) throw new InvalidDataException("缺少内嵌资源：" + name);
                using (StreamReader r = new StreamReader(s, Encoding.UTF8, true)) return r.ReadToEnd();
            }
        }

        private static byte[] ReadResourceBytes(Assembly asm, string name)
        {
            using (Stream s = asm.GetManifestResourceStream(name))
            {
                if (s == null) throw new InvalidDataException("缺少内嵌资源：" + name);
                using (MemoryStream m = new MemoryStream())
                {
                    s.CopyTo(m);
                    return m.ToArray();
                }
            }
        }

        public static string Sha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private string Sha256File(string path)
        {
            if (!File.Exists(path)) return "MISSING";
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(fs);
                    StringBuilder sb = new StringBuilder(h.Length * 2);
                    for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch (Exception ex)
            {
                Log("core", "hash_unreadable path=" + path + " error=" + ex.GetType().Name + ": " + ex.Message);
                return "UNREADABLE";
            }
        }

        public DetectionResult DetectClassic()
        {
            if (_autoDetectOverride != null) return _autoDetectOverride() ?? new DetectionResult { Found = false };
            List<KeyValuePair<string, string>> candidates = new List<KeyValuePair<string, string>>();
            AddRunningDirectory(candidates);
            candidates.Add(new KeyValuePair<string, string>(_defaultTargetDir, "known-install-path"));
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!String.IsNullOrWhiteSpace(programFiles)) candidates.Add(new KeyValuePair<string, string>(Path.Combine(programFiles, "ATAS Platform"), "ProgramFiles"));
            AddUninstallRegistryCandidates(candidates);
            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
            };
            string[] names = new string[] { "ATAS Platform.lnk", "ATAS经典版.lnk", "ATAS 经典版.lnk" };
            for (int r = 0; r < roots.Length; r++)
            {
                if (String.IsNullOrWhiteSpace(roots[r])) continue;
                for (int n = 0; n < names.Length; n++) AddShortcutCandidate(candidates, Path.Combine(roots[r], names[n]), "shortcut:" + names[n]);
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                string dir = candidates[i].Key;
                try { dir = TrimDir(Path.GetFullPath(dir)); } catch { continue; }
                if (!seen.Add(dir)) continue;
                if (File.Exists(Path.Combine(dir, ClassicExeName)) && File.Exists(Path.Combine(dir, ClassicDllName)))
                {
                    Log("detect", "auto_detected path=" + dir + " source=" + candidates[i].Value);
                    return new DetectionResult { Found = true, Path = dir, Source = candidates[i].Value };
                }
                Log("detect", "candidate_rejected path=" + dir + " source=" + candidates[i].Value);
            }
            Log("detect", "auto_detection_failed candidates=" + candidates.Count);
            return new DetectionResult { Found = false, Path = null, Source = "not-found" };
        }

        private static string TrimDir(string path)
        {
            string trimmed = path.Trim();
            if (trimmed.Length > 3) trimmed = trimmed.TrimEnd('\\', '/');
            return trimmed;
        }

        private void AddRunningDirectory(List<KeyValuePair<string, string>> candidates)
        {
            Process[] ps = Process.GetProcessesByName("OFT.Platform");
            for (int i = 0; i < ps.Length; i++)
            {
                try
                {
                    string p = ps[i].MainModule.FileName;
                    if (String.Equals(Path.GetFileName(p), ClassicExeName, StringComparison.OrdinalIgnoreCase))
                        candidates.Add(new KeyValuePair<string, string>(Path.GetDirectoryName(p), "running-OFT.Platform"));
                }
                catch { }
                finally { ps[i].Dispose(); }
            }
        }

        private void AddUninstallRegistryCandidates(List<KeyValuePair<string, string>> candidates)
        {
            string[] subPaths = new string[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            for (int r = 0; r < subPaths.Length; r++)
            {
                try
                {
                    using (RegistryKey root = Registry.LocalMachine.OpenSubKey(subPaths[r]))
                    {
                        if (root == null) continue;
                        string[] names = root.GetSubKeyNames();
                        for (int i = 0; i < names.Length; i++)
                        {
                            try
                            {
                                using (RegistryKey k = root.OpenSubKey(names[i]))
                                {
                                    if (k == null) continue;
                                    string display = Convert.ToString(k.GetValue("DisplayName"));
                                    if (String.IsNullOrEmpty(display) || display.IndexOf("ATAS", StringComparison.OrdinalIgnoreCase) < 0 || display.IndexOf("ATAS X", StringComparison.OrdinalIgnoreCase) >= 0 || display.IndexOf("ATASX", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                    string loc = Convert.ToString(k.GetValue("InstallLocation"));
                                    if (!String.IsNullOrWhiteSpace(loc)) candidates.Add(new KeyValuePair<string, string>(loc.Trim().Trim('"'), "registry:" + display));
                                    string icon = Convert.ToString(k.GetValue("DisplayIcon"));
                                    if (!String.IsNullOrWhiteSpace(icon))
                                    {
                                        string s = icon.Trim();
                                        if (s.StartsWith("\""))
                                        {
                                            int e = s.IndexOf('"', 1);
                                            if (e > 1) candidates.Add(new KeyValuePair<string, string>(Path.GetDirectoryName(s.Substring(1, e - 1)), "registry-icon:" + display));
                                        }
                                        else if (s.IndexOf(ClassicExeName, StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            candidates.Add(new KeyValuePair<string, string>(Path.GetDirectoryName(s), "registry-icon:" + display));
                                        }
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

        private void AddShortcutCandidate(List<KeyValuePair<string, string>> candidates, string lnk, string label)
        {
            if (!File.Exists(lnk)) return;
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type t = shortcut.GetType();
                string targetPath = Convert.ToString(t.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null));
                string args = Convert.ToString(t.InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null));
                Marshal.FinalReleaseComObject(shortcut);
                if (String.Equals(Path.GetFileName(targetPath ?? ""), ClassicExeName, StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(new KeyValuePair<string, string>(Path.GetDirectoryName(targetPath), label));
                    Log("detect", "shortcut_resolved path=" + lnk + " target=" + targetPath + " args=" + args);
                }
            }
            catch { }
            finally { if (shell != null) { try { Marshal.FinalReleaseComObject(shell); } catch { } } }
        }

        public bool IsUsableManualDirectory(string path, out string normalized, out string reason)
        {
            normalized = null;
            reason = "";
            if (String.IsNullOrWhiteSpace(path)) { reason = "empty"; return false; }
            try
            {
                normalized = TrimDir(Path.GetFullPath(path.Trim().Trim('"')));
            }
            catch
            {
                reason = "invalid-path-syntax";
                return false;
            }
            if (!Directory.Exists(normalized)) { reason = "directory-missing"; return false; }
            if (!File.Exists(Path.Combine(normalized, ClassicExeName))) { reason = "classic-exe-missing"; return false; }
            return true;
        }

        public int GetRunningClassicPid(string targetDir)
        {
            if (String.IsNullOrWhiteSpace(targetDir)) return 0;
            string wanted;
            try { wanted = Path.GetFullPath(Path.Combine(targetDir, ClassicExeName)); } catch { return 0; }
            Process[] ps = Process.GetProcessesByName("OFT.Platform");
            try
            {
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        string module = ps[i].MainModule.FileName;
                        if (String.Equals(Path.GetFullPath(module), wanted, StringComparison.OrdinalIgnoreCase)) return ps[i].Id;
                    }
                    catch { }
                }
            }
            finally { for (int i = 0; i < ps.Length; i++) ps[i].Dispose(); }
            return 0;
        }

        public int GetAnyRunningClassicPid()
        {
            Process[] ps = Process.GetProcessesByName("OFT.Platform");
            try
            {
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        string p = ps[i].MainModule.FileName;
                        if (String.Equals(Path.GetFileName(p), ClassicExeName, StringComparison.OrdinalIgnoreCase)) return ps[i].Id;
                    }
                    catch { }
                }
            }
            finally { for (int i = 0; i < ps.Length; i++) ps[i].Dispose(); }
            return 0;
        }

        private static string GetStartupHooksValue(string json, out bool found)
        {
            found = false;
            if (json == null) return null;
            Match m = StartupHooksRegex.Match(json);
            if (!m.Success) return null;
            found = true;
            return Regex.Unescape(m.Groups[1].Value);
        }

        private static bool BooleanOption(string json, string pattern, out bool value)
        {
            value = false;
            Match m = Regex.Match(json, pattern, RegexOptions.CultureInvariant);
            if (!m.Success) return false;
            value = String.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        private static bool ValidateEnabledConfig(string json, string expectedHook)
        {
            if (String.IsNullOrEmpty(json)) return false;
            bool found;
            string value = GetStartupHooksValue(json, out found);
            if (!found || !String.Equals(value, expectedHook, StringComparison.OrdinalIgnoreCase)) return false;
            bool v;
            if (!BooleanOption(json, "\"System.StartupHookProvider.IsSupported\"\\s*:\\s*(true|false)", out v) || !v) return false;
            if (!BooleanOption(json, "\"System.Reflection.Metadata.MetadataUpdater.IsSupported\"\\s*:\\s*(true|false)", out v) || v) return false;
            if (!BooleanOption(json, "\"System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization\"\\s*:\\s*(true|false)", out v) || !v) return false;
            if (!BooleanOption(json, "\"System.Runtime.TieredPGO\"\\s*:\\s*(true|false)", out v) || v) return false;
            return true;
        }

        private static bool ValidateDisabledConfig(string json)
        {
            if (String.IsNullOrEmpty(json)) return false;
            bool found;
            string value = GetStartupHooksValue(json, out found);
            return found && String.IsNullOrEmpty(value);
        }

        private static string ClearStartupHooksValue(string json)
        {
            bool found;
            GetStartupHooksValue(json, out found);
            if (!found) return json;
            return StartupHooksRegex.Replace(json, "\"STARTUP_HOOKS\": \"\"", 1);
        }

        private string GenerateConfig(string targetDir, bool disabled)
        {
            string escaped = targetDir.Replace("\\", "\\\\");
            string json = _templateText.Replace("__TARGET_DIR__", escaped);
            if (disabled) json = ClearStartupHooksValue(json);
            return json;
        }

        private bool CheckInstalled(string targetDir, out bool hookOk, out bool harmonyOk, out bool configOk, out string hookSha, out string harmonySha)
        {
            hookSha = Sha256File(Path.Combine(targetDir, HookName));
            harmonySha = Sha256File(Path.Combine(targetDir, HarmonyName));
            hookOk = hookSha == _expectedHookSha;
            harmonyOk = harmonySha == _expectedHarmonySha;
            configOk = false;
            string cfg = Path.Combine(targetDir, ConfigName);
            if (File.Exists(cfg))
            {
                try
                {
                    string text = File.ReadAllText(cfg, Encoding.UTF8);
                    configOk = ValidateEnabledConfig(text, Path.Combine(targetDir, HookName));
                }
                catch (Exception ex) { Log(_mode, "config_read_error=" + ex.GetType().Name + ": " + ex.Message); }
            }
            return hookOk && harmonyOk && configOk;
        }

        private string CreateBackup(string targetDir)
        {
            string stamp = "HookBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
            string backup = Path.Combine(targetDir, stamp);
            int suffix = 1;
            while (Directory.Exists(backup) || File.Exists(backup)) { backup = Path.Combine(targetDir, stamp + "_" + suffix); suffix++; }
            Directory.CreateDirectory(backup);
            StringBuilder manifest = new StringBuilder();
            manifest.Append("{\r\n  \"createdBy\": \"" + _createdBy + "\",\r\n  \"createdAt\": \"" + DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + "\",\r\n  \"files\": [\r\n");
            bool first = true;
            for (int i = 0; i < ManagedFiles.Length; i++)
            {
                string src = Path.Combine(targetDir, ManagedFiles[i]);
                if (!File.Exists(src)) continue;
                File.Copy(src, Path.Combine(backup, ManagedFiles[i]), false);
                if (!first) manifest.Append(",\r\n");
                first = false;
                manifest.Append("    \"" + ManagedFiles[i] + "\"");
            }
            manifest.Append("\r\n  ]\r\n}\r\n");
            File.WriteAllText(Path.Combine(backup, "_launcher_backup_manifest.json"), manifest.ToString(), Utf8NoBom);
            return backup;
        }

        private static void AtomicWriteBytes(string dest, byte[] bytes)
        {
            string tmp = dest + ".launcher_tmp_" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(dest)) File.Replace(tmp, dest, null, true);
                else File.Move(tmp, dest);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        private static void AtomicWriteText(string dest, string text)
        {
            AtomicWriteBytes(dest, Utf8NoBom.GetBytes(text));
        }

        private static LauncherEvent Ev(string code, string tag, string text, ActivityKind kind)
        {
            return new LauncherEvent { Code = code, Tag = tag, Text = text, Kind = kind };
        }

        private static void Emit(Action<LauncherEvent> emit, string code, string tag, string text, ActivityKind kind)
        {
            try { if (emit != null) emit(Ev(code, tag, text, kind)); } catch { }
        }

        private OperationResult Fail(Action<LauncherEvent> emit, string mode, int code, string tag, string text, string detail)
        {
            Log(mode, "ERROR code=" + code + " detail=" + (detail ?? ""));
            Emit(emit, "error", tag, text, ActivityKind.Error);
            return new OperationResult { Success = false, Code = code, Detail = detail };
        }

        public OperationResult Launch(string requestedDir, Action<LauncherEvent> emit = null, CancellationToken cancellation = default(CancellationToken))
        {
            _mode = "launch";
            string target;
            try
            {
                if (String.IsNullOrWhiteSpace(requestedDir))
                    return Fail(emit, _mode, 10, "路径无效", "尚未指定安装目录，请先输入或浏览选择。", "empty target");
                target = TrimDir(Path.GetFullPath(requestedDir.Trim().Trim('"')));
            }
            catch (Exception ex)
            {
                return Fail(emit, _mode, 10, "路径无效", "安装路径格式无效，请重新输入或浏览选择。", ex.Message);
            }
            string exe = Path.Combine(target, ClassicExeName);
            string dll = Path.Combine(target, ClassicDllName);
            Log(_mode, "launch_begin target=" + target + " exe=" + exe);
            if (!Directory.Exists(target) || !File.Exists(exe))
                return Fail(emit, _mode, 10, "启动失败", "未找到 ATAS 经典版主程序，请检查安装路径。", "classic exe missing target=" + target);
            string dllSha = Sha256File(dll);
            Log(_mode, "official_binary " + ClassicDllName + " sha256=" + dllSha + " size=" + SafeLength(dll));
            if (dllSha == "MISSING")
                return Fail(emit, _mode, 11, "启动失败", "安装不完整：缺少 OFT.Platform.dll。", "OFT.Platform.dll missing");
            if (dllSha != _expectedPlatformSha)
            {
                if (dllSha == "UNREADABLE")
                    return Fail(emit, _mode, 12, "启动失败", "无法读取核心程序文件，请检查文件占用和权限。", "OFT.Platform.dll unreadable");
                return Fail(emit, _mode, 13, "版本不匹配", "仅支持经典版 8.0.16.386，当前核心版本不匹配。", "unsupported OFT.Platform.dll sha256=" + dllSha);
            }

            Emit(emit, "launch_begin", "启动", "正在启动 ATAS 经典版…", ActivityKind.Start);
            Log(_mode, "inspect target managed_sizes(config/hook/harmony)=" + SafeLength(Path.Combine(target, ConfigName)) + "/" + SafeLength(Path.Combine(target, HookName)) + "/" + SafeLength(Path.Combine(target, HarmonyName)));
            int existingPid = GetRunningClassicPid(target);
            if (existingPid > 0)
            {
                Log(_mode, "already_running pid=" + existingPid + " action=reuse-no-redeploy injection=already-in-progress title='" + SafeTitle(existingPid) + "'");
                BringToFront(existingPid);
                Emit(emit, "already_running", "提示", "检测到 ATAS 正在运行，已切换到现有实例。", ActivityKind.Note);
                return new OperationResult { Success = true, Code = 0, ReusedExistingInstance = true, ProcessId = existingPid };
            }
            bool hookOk, harmonyOk, configOk; string hookSha, harmonySha;
            bool allOk = CheckInstalled(target, out hookOk, out harmonyOk, out configOk, out hookSha, out harmonySha);
            Log(_mode, "verify_before hook=" + (hookOk ? "OK" : "BAD") + " sha256=" + hookSha + " harmony=" + (harmonyOk ? "OK" : "BAD") + " sha256=" + harmonySha + " config=" + (configOk ? "OK" : "BAD"));
            string backupPath = null;
            if (allOk)
            {
                Emit(emit, "components_valid", "校验", "核心组件校验通过，无需重新部署。", ActivityKind.Ready);
            }
            else
            {
                try
                {
                    Log(_mode, "deploy_begin target=" + target);
                    Emit(emit, "deploy_begin", "部署", "正在部署解锁组件并备份原配置…", ActivityKind.Start);
                    backupPath = CreateBackup(target);
                    Log(_mode, "backup_created path=" + backupPath + " contains=" + String.Join("|", Directory.GetFiles(backupPath)));
                    AtomicWriteBytes(Path.Combine(target, HarmonyName), _harmonyBytes);
                    Log(_mode, "write " + HarmonyName + " sha256=" + _expectedHarmonySha);
                    AtomicWriteBytes(Path.Combine(target, HookName), _hookBytes);
                    Log(_mode, "write " + HookName + " sha256=" + _expectedHookSha);
                    string cfg = GenerateConfig(target, false);
                    if (!ValidateEnabledConfig(cfg, Path.Combine(target, HookName))) throw new InvalidDataException("生成的 runtimeconfig 未通过自检。");
                    AtomicWriteText(Path.Combine(target, ConfigName), cfg);
                    Log(_mode, "write " + ConfigName + " startup_hooks=" + Path.Combine(target, HookName) + " unsafe_binary_formatter=true metadata_update=false tiered_pgo=false");
                    if (!CheckInstalled(target, out hookOk, out harmonyOk, out configOk, out hookSha, out harmonySha)) throw new IOException("部署后 SHA256/配置校验失败。");
                    Log(_mode, "deploy_success embedded_versions_match=true hook=" + hookSha + " harmony=" + harmonySha + " backup=" + backupPath);
                    Emit(emit, "deploy_success", "就绪", "解锁组件已部署并通过校验。", ActivityKind.Ready);
                }
                catch (Exception ex)
                {
                    Log(_mode, "deploy_failed backup_retained=" + backupPath + " error=" + ex.GetType().Name + ": " + ex.Message);
                    OperationResult failure = Fail(emit, _mode, 31, "部署失败", "组件部署失败，请确认目录可写且文件未被占用。", ex.ToString());
                    failure.BackupPath = backupPath;
                    return failure;
                }
            }

            string hookLogPath = Path.Combine(target, "ATAS.Unlock.Hook.log");
            string appLogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ATAS", "Logs", "app_" + DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + ".log");
            if (!String.IsNullOrWhiteSpace(_appLogPathOverride)) appLogPath = _appLogPathOverride;
            long hookBase = SafeLength(hookLogPath);
            long appBase = SafeLength(appLogPath);
            Log(_mode, "baseline_logs hook_log_bytes=" + hookBase + " app_log_bytes=" + appBase + " app_log=" + appLogPath);
            Process app;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo { FileName = exe, WorkingDirectory = target, UseShellExecute = false };
                app = Process.Start(psi);
            }
            catch (Exception ex)
            {
                OperationResult failure = Fail(emit, _mode, 40, "启动失败", "无法启动 ATAS 主程序，请检查权限或安全软件拦截。", ex.ToString());
                failure.BackupPath = backupPath;
                return failure;
            }
            if (app == null)
            {
                OperationResult failure = Fail(emit, _mode, 41, "启动失败", "未能创建 ATAS 进程，请检查主程序完整性。", "Process.Start returned null");
                failure.BackupPath = backupPath;
                return failure;
            }
            int pid = app.Id;
            Log(_mode, "launch_spawn pid=" + pid + " exe=" + exe + " working_directory=" + target);
            OperationResult result = WaitForLogin(app, pid, hookLogPath, hookBase, appLogPath, appBase, emit, cancellation);
            result.BackupPath = backupPath;
            return result;
        }

        private OperationResult WaitForLogin(Process app, int pid, string hookLogPath, long hookBase, string appLogPath, long appBase, Action<LauncherEvent> emit, CancellationToken cancellation)
        {
            bool mainSeen = false, hookReady = false, authRewritten = false, loginSuccess = false, mainShown = false, dataLogged = false;
            bool loginWindowSeen = false, manualWaitEmitted = false, loginSuccessEmitted = false;
            string lastTitle = "";
            DateTime? deadline = _loginTimeoutMs > 0 ? (DateTime?)DateTime.UtcNow.AddMilliseconds(_loginTimeoutMs) : null;
            Log(_mode, "wait_start timeout_ms=" + (_loginTimeoutMs > 0 ? _loginTimeoutMs.ToString() : "none(until-user-login-exit-or-cancel)") + " login_mode=manual requires=hook-ready,LogonResponse-Live/Ultra,user-login-success,main-window auto_click=false auto_fill=false auto_connect=false auto_workspace_select=false");
            while (!deadline.HasValue || DateTime.UtcNow < deadline.Value)
            {
                if (cancellation.IsCancellationRequested)
                    return Fail(emit, _mode, 42, "启动已取消", "等待手动登录时操作被取消。", "cancelled");
                app.Refresh();
                if (app.HasExited)
                {
                    Log(_mode, "process_exited early pid=" + pid + " exitcode=" + SafeExitCode(app));
                    return Fail(emit, _mode, 15, "启动失败", "ATAS 在手动登录完成前已退出，未能确认解锁生效。", "early exit code=" + SafeExitCode(app));
                }
                string title = "";
                try { title = app.MainWindowTitle ?? ""; } catch { }
                if (title != lastTitle)
                {
                    Log(_mode, "window_title pid=" + pid + " title='" + title + "'");
                    lastTitle = title;
                }
                bool mainTitleSeenNow = title.StartsWith("ATAS", StringComparison.OrdinalIgnoreCase) && title.IndexOf("登录", StringComparison.OrdinalIgnoreCase) < 0 && title.IndexOf("Login", StringComparison.OrdinalIgnoreCase) < 0;
                if (mainTitleSeenNow) mainSeen = true;

                // Guard the spawned process only. Enumerating visible top-level windows
                // also catches a modal updater without mistaking it for the login owner.
                List<UpdateNoticeGuardResult> blocked = _updateGuard.Poll(pid);
                foreach (UpdateNoticeGuardResult notice in blocked)
                {
                    Log(_mode, "update_notice_blocked pid=" + pid + " hwnd=" + notice.Hwnd.ToInt64() + " title='" + notice.Title + "' action=" + notice.Action + " closed=" + notice.Closed + " detail=" + notice.Detail + " selected_update_now=false");
                    Emit(emit, "update_blocked", "界面", "已拦截登录页更新提示，无需处理，请继续手动登录。", ActivityKind.Note);
                }
                if (LoginUpdateGuard.HasVisibleLoginWindow(pid)) loginWindowSeen = true;
                if (loginWindowSeen && !manualWaitEmitted)
                {
                    manualWaitEmitted = true;
                    Log(_mode, "manual_login_waiting pid=" + pid + " login_window_visible=" + loginWindowSeen + " hook_ready=" + hookReady + " auto_click=false auto_fill=false auto_connect=false auto_workspace_select=false");
                    Emit(emit, "manual_login_waiting", "手动登录", "ATAS 已停留在登录界面，请手动输入账号密码并选择工作区。", ActivityKind.Note);
                }

                string newHook = ReadAppended(hookLogPath, hookBase);
                string newApp = ReadAppended(appLogPath, appBase);
                if (!hookReady && newHook.IndexOf("hook ready", StringComparison.OrdinalIgnoreCase) >= 0 && newHook.IndexOf("harmony=on", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hookReady = true;
                    Log(_mode, "evidence_hook " + FirstMatchingLine(newHook, new[] { "hook ready" }));
                    Emit(emit, "hook_ready", "手动登录", "解锁组件已加载，请在 ATAS 登录界面手动登录。", ActivityKind.Note);
                }
                if (!authRewritten && newHook.IndexOf("LogonResponse rewritten -> Live / Ultra", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    authRewritten = true;
                    Log(_mode, "evidence_auth " + FirstMatchingLine(newHook, new[] { "LogonResponse rewritten -> Live / Ultra" }));
                    Emit(emit, "auth_rewritten", "授权", "您的手动登录已获响应，Live · Ultra 授权已就绪。", ActivityKind.Note);
                }
                if (!loginSuccess && newApp.IndexOf("User successfully logged in.", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!loginSuccessEmitted && !manualWaitEmitted)
                    {
                        manualWaitEmitted = true;
                        Log(_mode, "manual_login_observed pid=" + pid + " login_window_enumeration=false app_login_evidence=true auto_click=false auto_fill=false");
                        Emit(emit, "manual_login_waiting", "手动登录", "ATAS 已进入登录流程，请手动输入账号密码并选择工作区。", ActivityKind.Note);
                    }
                    loginSuccess = true;
                    loginSuccessEmitted = true;
                    Log(_mode, "evidence_login " + FirstMatchingLine(newApp, new[] { "User successfully logged in." }));
                    Emit(emit, "login_success", "登录成功", "您的手动登录已成功，正在进入 ATAS 主界面。", ActivityKind.Start);
                }
                if (!mainShown && newApp.IndexOf("Main window shown", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    mainShown = true;
                    Log(_mode, "evidence_main " + FirstMatchingLine(newApp, new[] { "Main window shown" }));
                }
                if (!dataLogged && newApp.IndexOf("All market data requests processed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    dataLogged = true;
                    Log(_mode, "evidence_data " + FirstMatchingLine(newApp, new[] { "All market data requests processed" }));
                }

                // Manual-login boundary: no account/password entry, no workspace selection,
                // no ConnectButton invocation and no submit action in this method.

                if (hookReady && authRewritten && loginSuccess && mainSeen && mainShown)
                {
                    app.Refresh();
                    try { Log(_mode, "success_login pid=" + pid + " login_mode=manual hook_ready=true live_ultra=true auth_rewritten=true app_login=true main_window=true market_data_logged=" + dataLogged + " auto_click=false auto_fill=false auto_connect=false auto_workspace_select=false title='" + app.MainWindowTitle + "' exit_code=" + SafeExitCode(app)); } catch { }
                    BringToFront(pid);
                    Log(_mode, "injection_result SUCCESS hook_embedded_sha256=" + _expectedHookSha + " harmony_embedded_sha256=" + _expectedHarmonySha + " process_id=" + pid);
                    Emit(emit, "success", "成功", "您已手动登录，ATAS 主界面已就绪，Live · Ultra 已解锁。", ActivityKind.Success);
                    return new OperationResult { Success = true, Code = 0, ProcessId = pid };
                }
                Thread.Sleep(_pollIntervalMs);
            }
            Log(_mode, "timeout pid=" + pid + " login_mode=manual hook_ready=" + hookReady + " auth_rewritten=" + authRewritten + " login_success=" + loginSuccess + " main_title=" + mainSeen + " main_shown=" + mainShown + " login_window_seen=" + loginWindowSeen + " auto_click=false auto_fill=false auto_connect=false auto_workspace_select=false title='" + SafeTitle(pid) + "'");
            return Fail(emit, _mode, 16, "等待超时", "尚未完成手动登录，请前往 ATAS 登录界面手动登录；启动器未填写账号、未选择工作区，也未提交登录。", "manual_login_timeout");
        }

        private void BringToFront(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    p.Refresh();
                    IntPtr h = p.MainWindowHandle;
                    if (h != IntPtr.Zero)
                    {
                        ShowWindow(h, 9);
                        bool ok = SetForegroundWindow(h);
                        Log(_mode, "bring_to_front pid=" + pid + " hwnd=" + h.ToInt64() + " foreground_request=" + ok);
                    }
                }
            }
            catch (Exception ex) { Log(_mode, "bring_to_front_error=" + ex.GetType().Name + ": " + ex.Message); }
        }

        private static string ReadAppended(string path, long baseOffset)
        {
            try
            {
                if (!File.Exists(path)) return "";
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = baseOffset < 0 ? 0 : baseOffset;
                    if (start > fs.Length) start = 0;
                    if (start == fs.Length) return "";
                    fs.Seek(start, SeekOrigin.Begin);
                    using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
                        return reader.ReadToEnd();
                }
            }
            catch { return ""; }
        }

        private static string FirstMatchingLine(string block, string[] needles)
        {
            if (String.IsNullOrEmpty(block)) return "";
            string[] lines = block.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
                for (int n = 0; n < needles.Length; n++)
                    if (lines[i].IndexOf(needles[n], StringComparison.OrdinalIgnoreCase) >= 0) return lines[i].Trim();
            return "";
        }

        private static long SafeLength(string path)
        {
            try { return File.Exists(path) ? new FileInfo(path).Length : 0; } catch { return 0; }
        }

        private static int SafeExitCode(Process p)
        {
            try { if (p.HasExited) return p.ExitCode; } catch { }
            return -1;
        }

        private static string SafeTitle(int pid)
        {
            try { using (Process p = Process.GetProcessById(pid)) { p.Refresh(); return p.MainWindowTitle ?? ""; } } catch { return ""; }
        }

        public OperationResult Rollback(string requestedDir, Action<LauncherEvent> emit = null, CancellationToken cancellation = default(CancellationToken))
        {
            _mode = "rollback";
            string target;
            try
            {
                if (String.IsNullOrWhiteSpace(requestedDir))
                    return Fail(emit, _mode, 20, "回滚失败", "未指定要回滚的 ATAS 安装目录，请检查路径。", "empty rollback target");
                target = TrimDir(Path.GetFullPath(requestedDir.Trim().Trim('"')));
            }
            catch (Exception ex)
            {
                return Fail(emit, _mode, 20, "回滚失败", "安装路径格式无效，无法定位回滚目标。", ex.Message);
            }
            string exe = Path.Combine(target, ClassicExeName);
            if (!Directory.Exists(target) || !File.Exists(exe))
                return Fail(emit, _mode, 20, "回滚失败", "未找到经典版安装目录，无法执行回滚。", "rollback target missing " + target);
            int pid = GetRunningClassicPid(target);
            if (pid > 0)
                return Fail(emit, _mode, 21, "仍在使用", "ATAS 仍在运行，请先完全退出后再回滚。", "rollback refused running pid=" + pid);
            Log(_mode, "rollback_begin target=" + target + " rule=clear-startup-hooks,remove-only-embedded-hook-and-harmony,keep-backups-and-original-scripts");
            try
            {
                Emit(emit, "rollback_begin", "回滚", "正在恢复官方授权配置，历史备份将保留…", ActivityKind.Rollback);
                string cfgPath = Path.Combine(target, ConfigName);
                string updated;
                if (File.Exists(cfgPath))
                {
                    string current = File.ReadAllText(cfgPath, Encoding.UTF8);
                    bool found;
                    GetStartupHooksValue(current, out found);
                    updated = found ? ClearStartupHooksValue(current) : GenerateConfig(target, true);
                }
                else updated = GenerateConfig(target, true);
                if (!ValidateDisabledConfig(updated)) throw new InvalidDataException("回滚配置自检失败：STARTUP_HOOKS 未能置空。");
                AtomicWriteText(cfgPath, updated);
                Log(_mode, "rollback_config STARTUP_HOOKS=empty path=" + cfgPath);
                string hookPath = Path.Combine(target, HookName);
                string harmonyPath = Path.Combine(target, HarmonyName);
                if (File.Exists(hookPath)) { File.Delete(hookPath); Log(_mode, "removed " + HookName); } else Log(_mode, "already_absent " + HookName);
                if (File.Exists(harmonyPath)) { File.Delete(harmonyPath); Log(_mode, "removed " + HarmonyName); } else Log(_mode, "already_absent " + HarmonyName);
                string verify = File.ReadAllText(cfgPath, Encoding.UTF8);
                if (!ValidateDisabledConfig(verify) || File.Exists(hookPath) || File.Exists(harmonyPath))
                    throw new IOException("回滚后校验未通过。");
                int backups = 0;
                try { backups = Directory.GetDirectories(target, "HookBackup_*").Length; } catch { }
                Log(_mode, "rollback_result SUCCESS config_verified_disabled=true hook_absent=true harmony_absent=true history_backups_retained=" + backups + " existing_install_uninstall_scripts_untouched=true");
                Emit(emit, "rollback_success", "成功", "已恢复官方授权配置，历史备份与安装脚本均已保留。", ActivityKind.Success);
                return new OperationResult { Success = true, Code = 0 };
            }
            catch (Exception ex)
            {
                return Fail(emit, _mode, 22, "回滚失败", "回滚未完成，请确认文件未被占用且有写入权限。", ex.ToString());
            }
        }
    }
}
