using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace AtasToolbox.Classic
{
    public sealed class UpdateNoticeGuardResult
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; }
        public string Action { get; set; }
        public bool Closed { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Watches only the ATAS process spawned by this launcher. A top-level, visible
    /// localizable update-caption window is dismissed through its own cancel command
    /// when Automation exposes one; otherwise WM_CLOSE is posted. Never searches for
    /// a generic "update" caption, a login window, the main chart, or a confirm box.
    /// </summary>
    public sealed class LoginUpdateGuard
    {
        private const uint WmClose = 0x0010;
        private readonly object _gate = new object();
        private readonly HashSet<long> _seen = new HashSet<long>();

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmdShow);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly string[] KnownUpdateTitles =
        {
            "有新版本可用",
            "新版本可用",
            "发现新版本",
            "发现新版本可用",
            "更新可用",
            "有可用的更新",
            "可用更新",
            "new version available",
            "new version is available",
            "update available",
            "an update is available",
            "software update available"
        };

        // These commands only postpone or skip this update. Neither asks the updater
        // to download, execute, replace a binary, restart, or change account data.
        private static readonly string[] LaterCommands =
        {
            "稍后更新",
            "稍后",
            "以后更新",
            "以后再说",
            "暂时不更新",
            "暂不更新",
            "稍后提醒",
            "以后提醒",
            "今天不再提醒",
            "不再提醒",
            "update later",
            "later",
            "remind me later",
            "remind me tomorrow",
            "not now",
            "ask me later",
            "no thanks",
            "no, thanks"
        };

        private static readonly string[] SkipCommands =
        {
            "跳过版本",
            "跳过此版本",
            "跳过这个版本",
            "skip this version",
            "skip version",
            "ignore this update",
            "忽略版本",
            "忽略此版本",
            "忽略本次更新"
        };

        // Lowest priority: a title-bar Close or an explicit cancel command. Prefer a
        // specific postpone/skip command so we know we did not touch a generic action.
        private static readonly string[] GenericCloseCommands =
        {
            "取消", "关闭", "cancel", "close", "dismiss"
        };

        public static string NormalizeCaption(string caption)
        {
            if (caption == null) return "";
            var b = new StringBuilder(caption.Length);
            foreach (char raw in caption.Trim())
            {
                char c = raw;
                if (c == '&' || c == '_' || c == '…' || char.IsControl(c)) continue;
                if (char.IsWhiteSpace(c) || c == '\u00A0' || c == '\u3000') { b.Append(' '); continue; }
                if (c == '(' || c == '（' || c == '[' || c == '【') break; // localized accelerator / mnemonic suffix
                b.Append(char.ToLowerInvariant(c));
            }
            return b.ToString().Trim().TrimEnd('.', '!', '。', '！', '：', ':').Trim();
        }

        public static bool IsUpdateNoticeCaption(string caption)
        {
            string normalized = NormalizeCaption(caption);
            if (normalized.Length == 0 || normalized.Length > 80) return false;
            foreach (string known in KnownUpdateTitles)
                if (string.Equals(normalized, known, StringComparison.Ordinal)) return true;
            return false;
        }

        public static string ReadCaption(IntPtr hWnd)
        {
            var b = new StringBuilder(512);
            GetWindowText(hWnd, b, b.Capacity);
            return b.ToString();
        }

        /// <summary>A positive, visible local login caption is only used for UI
        /// messaging, never as a reason to submit, fill, or close the login owner.</summary>
        public static bool HasVisibleLoginWindow(int pid)
        {
            if (pid <= 0) return false;
            bool found = false;
            EnumWindows((hWnd, ignored) =>
            {
                uint windowPid;
                GetWindowThreadProcessId(hWnd, out windowPid);
                if (windowPid != (uint)pid || !IsWindowVisible(hWnd)) return true;
                string t = ReadCaption(hWnd);
                if (t.IndexOf("登录", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("login", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found = true;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public List<UpdateNoticeGuardResult> Poll(int pid)
        {
            var results = new List<UpdateNoticeGuardResult>();
            if (pid <= 0) return results;
            var candidates = new List<KeyValuePair<IntPtr, string>>();
            EnumWindows((hWnd, ignored) =>
            {
                uint windowPid;
                GetWindowThreadProcessId(hWnd, out windowPid);
                if (windowPid != (uint)pid || !IsWindowVisible(hWnd)) return true;
                string title = ReadCaption(hWnd);
                if (IsUpdateNoticeCaption(title)) candidates.Add(new KeyValuePair<IntPtr, string>(hWnd, title));
                return true;
            }, IntPtr.Zero);
            foreach (var candidate in candidates)
            {
                var result = Handle(candidate.Key, candidate.Value, pid);
                if (result != null) results.Add(result);
            }
            return results;
        }

        private UpdateNoticeGuardResult Handle(IntPtr hWnd, string title, int pid)
        {
            long key = ((long)pid << 32) ^ (uint)hWnd.ToInt64();
            lock (_gate)
            {
                if (!_seen.Add(key)) return null; // never click the same dialog twice
            }
            // Inspect before hiding: some WinForms/skin providers remove client
            // controls from the UIA tree while the owner is hidden.
            AutomationElement command = null;
            try
            {
                AutomationElement visibleRoot = AutomationElement.FromHandle(hWnd);
                command = FindCancelCommand(visibleRoot);
            }
            catch { }
            // Hide immediately after the read, before any action. The modal dialog
            // cannot block user input during invocation and the HWND remains valid.
            ShowWindow(hWnd, 0);
            string action = "WM_CLOSE";
            string detail = "no_safe_cancel_command";
            bool invoked = false;
            try
            {
                if (IsWindow(hWnd))
                {
                    if (command != null)
                    {
                        string name = command.Current.Name ?? "";
                        object pattern = null;
                        if (command.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                        {
                            ((InvokePattern)pattern).Invoke();
                            action = "invoke:" + name;
                            detail = "update_postponed_or_skipped";
                            invoked = true;
                        }
                        else
                        {
                            string className = command.Current.ClassName ?? "";
                            if (className.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                IntPtr nativeHandle = new IntPtr(command.Current.NativeWindowHandle);
                                if (nativeHandle != IntPtr.Zero)
                                {
                                    // Caption was allowlisted. BM_CLICK only this button;
                                    // never send an accelerator/default-button key.
                                    PostMessage(nativeHandle, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                                    action = "native_button:" + name;
                                    detail = "update_postponed_or_skipped";
                                    invoked = true;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                detail = "uia_fallback:" + ex.GetType().Name;
            }
            if (!invoked && IsWindow(hWnd))
            {
                // The stock prompt has Strings.UpdateLaterButton as an isCancel command;
                // WM_CLOSE requests the same dialog cancellation without selecting Update Now.
                PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            return new UpdateNoticeGuardResult
            {
                Hwnd = hWnd,
                Title = title,
                Action = action,
                Detail = detail,
                Closed = !IsWindow(hWnd)
            };
        }

        private static AutomationElement FindCancelCommand(AutomationElement root)
        {
            AutomationElementCollection nodes = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            AutomationElement skip = null;
            AutomationElement genericClose = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                AutomationElement e = nodes[i];
                string name;
                bool enabled;
                try
                {
                    name = e.Current.Name;
                    enabled = e.Current.IsEnabled;
                }
                catch (ElementNotAvailableException) { return null; } // command already dismissed it
                if (!enabled) continue;
                string n = NormalizeCaption(name);
                // Skin engines do not all expose caption buttons as ControlType.Button.
                // Require an allowlisted caption plus an invokable UIA or native button.
                object invokePattern;
                bool hasInvoke = e.TryGetCurrentPattern(InvokePattern.Pattern, out invokePattern);
                string className = "";
                try { className = e.Current.ClassName ?? ""; } catch { }
                bool nativeButton = !hasInvoke
                    && className.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!hasInvoke && !nativeButton) continue;
                foreach (string allowed in LaterCommands)
                    if (n == allowed) return e;
                foreach (string allowed in SkipCommands)
                    if (n == allowed) { if (skip == null) skip = e; }
                foreach (string allowed in GenericCloseCommands)
                    if (n == allowed) { if (genericClose == null) genericClose = e; }
            }
            return skip ?? genericClose;
        }
    }
}
