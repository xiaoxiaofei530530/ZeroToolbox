using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AtasToolbox
{
    /// <summary>
    /// Opt-in integration verification.  It drives the shipped controls through their real
    /// routed Click events, captures WPF's own render output, and writes a machine-readable
    /// report.  No target installation is launched or modified by this test.
    /// </summary>
    public partial class MainWindow
    {
        private string _verificationReportPath;
        private string _verificationExportDir;

        private void StartVerificationIfRequested()
        {
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith("--selftest-report=", StringComparison.OrdinalIgnoreCase))
                    _verificationReportPath = arg.Substring("--selftest-report=".Length).Trim('"');
                else if (arg.StartsWith("--selftest-export=", StringComparison.OrdinalIgnoreCase))
                    _verificationExportDir = arg.Substring("--selftest-export=".Length).Trim('"');
            }
            if (String.IsNullOrWhiteSpace(_verificationReportPath) && String.IsNullOrWhiteSpace(_verificationExportDir)) return;

            DispatcherTimer delay = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            delay.Interval = TimeSpan.FromMilliseconds(1600);
            delay.Tick += async (s, args) =>
            {
                delay.Stop();
                try
                {
                    await RunIntegrationSelfTestAsync(_verificationReportPath, _verificationExportDir);
                }
                finally
                {
                    Close();
                }
            };
            delay.Start();
        }

        private async Task RunIntegrationSelfTestAsync(string reportPath, string exportDir)
        {
            Dictionary<string, object> report = new Dictionary<string, object>();
            List<Dictionary<string, object>> checks = new List<Dictionary<string, object>>();
            List<Dictionary<string, object>> states = new List<Dictionary<string, object>>();
            report["tool"] = "ATAS工具箱 · 经典顶栏";
            report["timestamp"] = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz");
            report["executable"] = Environment.ProcessPath;
            report["window"] = new Dictionary<string, object> { { "width", Width }, { "height", Height }, { "actualWidth", ActualWidth }, { "actualHeight", ActualHeight }, { "title", Title } };
            if (!String.IsNullOrWhiteSpace(exportDir)) Directory.CreateDirectory(exportDir);

            try
            {
                Dictionary<string, object> backendInfo = InspectBackends();
                report["backends"] = backendInfo;

                Check(checks, "classic_backend_concrete", (string)backendInfo["classicType"] == "AtasToolbox.Classic.ClassicLauncherBackend", backendInfo["classicType"]);
                Check(checks, "x_backend_concrete", (string)backendInfo["xType"] == "AtasToolbox.ATASX.XLauncherBackend", backendInfo["xType"]);
                Check(checks, "classic_embedded_components_verified", backendInfo["classicInitError"] == null, backendInfo["classicHookSha256"]);
                Check(checks, "x_embedded_components_verified", backendInfo["xInitError"] == null, backendInfo["xHookSha256"]);
                Check(checks, "classic_real_controls_preserved", (int)backendInfo["classicNamedFields"] == 32, backendInfo["classicNamedFields"]);
                Check(checks, "x_real_controls_preserved", (int)backendInfo["xNamedFields"] == 32, backendInfo["xNamedFields"]);
                Check(checks, "classic_keeps_classic_events", (bool)backendInfo["classicHasRollbackHandler"] && (bool)backendInfo["classicHasStartHandler"], "original Click wiring retained");
                Check(checks, "x_keeps_x_events", (bool)backendInfo["xHasRollbackHandler"] && (bool)backendInfo["xHasStartHandler"], "original Click wiring retained");

                Dictionary<string, object> s1 = await TakeStateAsync("01_默认_ATAS_浅色", exportDir);
                states.Add(s1);
                Check(checks, "default_atas_visible", (bool)s1["classicVisible"] && !(bool)s1["xVisible"], s1["version"]);
                Check(checks, "default_version_classic", (string)s1["version"] == "版本 8.0.16.386", s1["version"]);
                Check(checks, "default_light", !(bool)s1["dark"] && !(bool)s1["classicDark"] && !(bool)s1["xDark"], "host + both pages");
                Check(checks, "atas_pill_active", (bool)s1["atasActive"] && !(bool)s1["xActive"], "host + both pages");
                Check(checks, "classic_real_page_state_loaded", s1["classicRunValue"] != null && s1["classicLoginValue"] != null && s1["classicLogCount"] != null, "original controls return live text");

                RaiseClick(S1XButton);
                await Task.Delay(160);
                Dictionary<string, object> s2 = await TakeStateAsync("02_ATASX_浅色", exportDir);
                states.Add(s2);
                Check(checks, "x_nav_reveals_real_x_page", (bool)s2["xVisible"] && !(bool)s2["classicVisible"], s2["version"]);
                Check(checks, "x_nav_version_x", (string)s2["version"] == "版本 8.0.17.639", s2["version"]);
                Check(checks, "x_nav_pill", (bool)s2["xActive"] && !(bool)s2["atasActive"], "ATASX selected");
                Check(checks, "x_page_live_state", s2["xRunValue"] != null && s2["xLoginValue"] != null && s2["xLogCount"] != null, "X's own controls");

                ThemeToggleButton.IsChecked = true;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(160);
                Dictionary<string, object> s3 = await TakeStateAsync("03_ATASX_暗色", exportDir);
                states.Add(s3);
                Check(checks, "dark_applies_to_shell_and_both_pages", (bool)s3["dark"] && (bool)s3["classicDark"] && (bool)s3["xDark"], "host + both pages");
                Check(checks, "dark_keeps_x_page_and_version", (bool)s3["xVisible"] && (string)s3["version"] == "版本 8.0.17.639", s3["version"]);
                Check(checks, "dark_switches_real_palette", (string)s3["shellWindowBg"] != (string)s1["shellWindowBg"] && (string)s3["shellTitleBg"] != (string)s1["shellTitleBg"], "WindowBgBrush and TitleBarBg changed");
                Check(checks, "x_dark_palette_changes", (string)s3["xWindowBg"] != (string)s2["xWindowBg"], "X.Resources palette changed");
                Check(checks, "classic_dark_palette_changes", (string)s3["classicWindowBg"] != (string)s1["classicWindowBg"], "Classic.Resources palette changed");

                RaiseClick(S1AtasButton);
                await Task.Delay(160);
                Dictionary<string, object> s4 = await TakeStateAsync("04_ATAS_暗色", exportDir);
                states.Add(s4);
                Check(checks, "return_to_atas_keeps_dark", (bool)s4["classicVisible"] && !(bool)s4["xVisible"] && (bool)s4["dark"], s4["version"]);
                Check(checks, "return_version_classic", (string)s4["version"] == "版本 8.0.16.386", s4["version"]);
                Check(checks, "return_pill_classic", (bool)s4["atasActive"] && !(bool)s4["xActive"], "ATAS selected");
                Check(checks, "return_classic_state_alive", s4["classicRunValue"] != null && s4["classicLogCount"] != null, "original controls still present");

                ThemeToggleButton.IsChecked = false;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(160);
                Dictionary<string, object> s5 = await TakeStateAsync("05_ATAS_浅色_返回", exportDir);
                states.Add(s5);
                Check(checks, "light_restored", !(bool)s5["dark"] && !(bool)s5["classicDark"] && !(bool)s5["xDark"], "host + both pages");
                Check(checks, "light_shell_palette_matches_initial", (string)s5["shellWindowBg"] == (string)s1["shellWindowBg"], "palette round trip");
                Check(checks, "return_still_classic_visible", (bool)s5["classicVisible"] && !(bool)s5["xVisible"], s5["version"]);

                report["checks"] = checks;
                report["states"] = states;
                int passed = 0;
                foreach (Dictionary<string, object> c in checks) if ((bool)c["passed"]) passed++;
                report["passed"] = passed;
                report["total"] = checks.Count;
                report["ok"] = passed == checks.Count;
            }
            catch (Exception ex)
            {
                report["ok"] = false;
                report["error"] = ex.ToString();
                report["checks"] = checks;
                report["states"] = states;
            }

            if (!String.IsNullOrWhiteSpace(reportPath))
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(reportPath));
                if (!String.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
            }
        }

        private static void Check(List<Dictionary<string, object>> checks, string name, bool passed, object detail)
        {
            checks.Add(new Dictionary<string, object> { { "name", name }, { "passed", passed }, { "detail", detail } });
        }

        private static void RaiseClick(ButtonBase button)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        }

        private static object PrivateField(object target, string name)
        {
            FieldInfo f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return f == null ? null : f.GetValue(target);
        }

        private Dictionary<string, object> InspectBackends()
        {
            object classicBackend = PrivateField(ClassicView, "_backend");
            object xBackend = PrivateField(XView, "_backend");
            object classicError = PrivateField(ClassicView, "_initializationError");
            object xError = PrivateField(XView, "_initializationError");

            int classicNamed = 0, xNamed = 0;
            foreach (FieldInfo f in ClassicView.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)) if (f.Name.StartsWith("_content", StringComparison.Ordinal) || f.Name == "StartButton" || f.Name == "RollbackButton") classicNamed++;
            // Named-control backing fields are public/internal in generated partial classes. Count through fields of both visibilities.
            classicNamed = CountNamedFields(ClassicView.GetType());
            xNamed = CountNamedFields(XView.GetType());

            Dictionary<string, object> info = new Dictionary<string, object>();
            info["classicType"] = classicBackend == null ? "(null or not constructed)" : classicBackend.GetType().FullName;
            info["xType"] = xBackend == null ? "(null or not constructed)" : xBackend.GetType().FullName;
            info["classicInitError"] = classicError == null ? null : classicError.ToString();
            info["xInitError"] = xError == null ? null : xError.ToString();
            info["classicHookSha256"] = classicBackend == null ? null : PrivateField(classicBackend, "_expectedHookSha");
            info["xHookSha256"] = xBackend == null ? null : ((AtasToolbox.ATASX.XLauncherBackend)xBackend).ExpectedHookSha256;
            info["classicNamedFields"] = classicNamed;
            info["xNamedFields"] = xNamed;
            info["classicNamedFieldList"] = NamedFields(ClassicView.GetType());
            info["xNamedFieldList"] = NamedFields(XView.GetType());
            info["classicHasRollbackHandler"] = HasMethod(ClassicView.GetType(), "RollbackButton_Click");
            info["classicHasStartHandler"] = HasMethod(ClassicView.GetType(), "StartButton_Click");
            info["xHasRollbackHandler"] = HasMethod(XView.GetType(), "RollbackButton_Click");
            info["xHasStartHandler"] = HasMethod(XView.GetType(), "StartButton_Click");
            info["classicAssembly"] = classicBackend == null ? null : classicBackend.GetType().Assembly.GetName().Name;
            info["xAssembly"] = xBackend == null ? null : xBackend.GetType().Assembly.GetName().Name;
            info["classicBackendProperties"] = classicBackend == null ? null : ListPublicMethods(classicBackend.GetType());
            info["xBackendProperties"] = xBackend == null ? null : ListPublicMethods(xBackend.GetType());
            return info;
        }

        private static int CountNamedFields(Type t)
        {
            return NamedFields(t).Length;
        }

        // The XAML compiler emits one instance field for each x:Name owned by the
        // UserControl (template-scoped names are not fields).  Code-behind state all
        // starts with an underscore, so the non-underscore fields are the control tree.
        private static string[] NamedFields(Type t)
        {
            List<string> names = new List<string>();
            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                if (f.DeclaringType == t && !f.Name.StartsWith("_", StringComparison.Ordinal) && !f.IsInitOnly) names.Add(f.Name);
            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
        }

        private static bool HasMethod(Type t, string name)
        {
            return t.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) != null;
        }

        private static string[] ListPublicMethods(Type t)
        {
            List<string> names = new List<string>();
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                if (!m.IsSpecialName) names.Add(m.Name);
            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
        }

        private string ResourceText(FrameworkElement element, string key)
        {
            object value = element.Resources[key];
            if (value is SolidColorBrush s) return "#" + s.Color.A.ToString("X2") + s.Color.R.ToString("X2") + s.Color.G.ToString("X2") + s.Color.B.ToString("X2");
            if (value is GradientBrush g)
            {
                StringBuilder sb = new StringBuilder(g.GetType().Name);
                foreach (GradientStop stop in g.GradientStops)
                    sb.Append("|").Append(stop.Offset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append(":").Append(ResourceText(stop.Color));
                return sb.ToString();
            }
            return value == null ? null : value.ToString();
        }

        private static string ResourceText(Color c)
        {
            return "#" + c.A.ToString("X2") + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        }

        private static string TextOf(FrameworkElement view, string name)
        {
            TextBlock t = view.FindName(name) as TextBlock;
            return t == null ? null : t.Text;
        }

        private async Task<Dictionary<string, object>> TakeStateAsync(string label, string exportDir)
        {
            await Task.Delay(100);
            UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Render);
            UpdateLayout();
            Dictionary<string, object> s = new Dictionary<string, object>();
            s["label"] = label;
            s["activePage"] = _showX ? "ATASX" : "ATAS";
            s["version"] = VersionText.Text;
            s["classicVisible"] = ClassicView.Visibility == Visibility.Visible;
            s["xVisible"] = XView.Visibility == Visibility.Visible;
            s["classicDark"] = ClassicView.IsDarkTheme;
            s["xDark"] = XView.IsDarkTheme;
            s["dark"] = _dark;
            s["atasActive"] = ReferenceEquals(Resources["HeroBgBrush"], S1AtasButton.Background) && S1AtasButton.Foreground == Resources["HeroTitleFg"];
            s["xActive"] = ReferenceEquals(Resources["HeroBgBrush"], S1XButton.Background) && S1XButton.Foreground == Resources["HeroTitleFg"];
            s["shellWindowBg"] = ResourceText(this, "WindowBgBrush");
            s["shellTitleBg"] = ResourceText(this, "TitleBarBg");
            s["classicWindowBg"] = ResourceText(ClassicView, "WindowBgBrush");
            s["xWindowBg"] = ResourceText(XView, "WindowBgBrush");
            s["classicRunValue"] = TextOf(ClassicView, "RunValueText");
            s["classicRunPill"] = TextOf(ClassicView, "RunPillText");
            s["classicLoginValue"] = TextOf(ClassicView, "LoginValueText");
            s["classicPathStatus"] = TextOf(ClassicView, "PathStatusText");
            s["classicPathDisplay"] = TextOf(ClassicView, "PathDisplay");
            s["classicLogCount"] = TextOf(ClassicView, "LogCountText");
            s["classicRunPhase"] = PrivateField(ClassicView, "_runPhase").ToString();
            s["classicPathPhase"] = PrivateField(ClassicView, "_pathPhase").ToString();
            s["xRunValue"] = TextOf(XView, "RunValueText");
            s["xRunPill"] = TextOf(XView, "RunPillText");
            s["xLoginValue"] = TextOf(XView, "LoginValueText");
            s["xPathStatus"] = TextOf(XView, "PathStatusText");
            s["xPathDisplay"] = TextOf(XView, "PathDisplay");
            s["xLogCount"] = TextOf(XView, "LogCountText");
            s["xRunPhase"] = PrivateField(XView, "_runPhase").ToString();
            s["xPathPhase"] = PrivateField(XView, "_pathPhase").ToString();
            s["classicControlBounds"] = BoundsOf(ClassicView, "StartButton");
            s["xControlBounds"] = BoundsOf(XView, "StartButton");
            if (!String.IsNullOrWhiteSpace(exportDir))
            {
                string file = Path.Combine(exportDir, label + ".png");
                CapturePng(file);
                s["screenshot"] = file;
            }
            return s;
        }

        private static string BoundsOf(FrameworkElement view, string name)
        {
            FrameworkElement e = view.FindName(name) as FrameworkElement;
            if (e == null) return null;
            Point p = e.TranslatePoint(new Point(0, 0), view);
            return String.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#},{1:0.#} {2:0.#}x{3:0.#}", p.X, p.Y, e.ActualWidth, e.ActualHeight);
        }

        private void CapturePng(string path)
        {
            int width = (int)Math.Round(Width);
            int height = (int)Math.Round(Height);
            RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(this);
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                encoder.Save(stream);
        }
    }
}
