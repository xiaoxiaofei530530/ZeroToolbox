using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AtasToolbox.Classic;
using AtasToolbox.Hosting;
using ZeroToolbox.Core;

namespace AtasToolbox
{
    public partial class App : Application
    {
        private ToolboxSession _session;

        protected override async void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnUnhandled;
            TaskScheduler.UnobservedTaskException += OnUnobserved;
            base.OnStartup(e);

            ToolboxOptions options;
            try
            {
                options = ToolboxOptions.Parse(e.Args);
            }
            catch (Exception ex)
            {
                if (Array.IndexOf(e.Args, "--cli") >= 0)
                    Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = new { code = "invalid_argument", message = ex.Message } }, WireJson.Options));
                else
                    MessageBox.Show(ex.Message, "ATAS工具箱", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }

            if (options.SelfTest)
            {
                Shutdown(HeadlessCommands.SelfTest(options));
                return;
            }
            if (options.Cli)
            {
                Shutdown(await HeadlessCommands.RunCliAsync(options));
                return;
            }

#if SINGLE_FILE_DISTRIBUTION
            // Headless self-tests (including signed-update candidates) and CLI
            // diagnostics must never adopt themselves or alter install pointers.
            try
            {
                var layout = new InstallLayout(options.DataRoot);
                var running = Environment.ProcessPath;
                var decision = SingleFileBootstrap.PrepareLaunch(layout, running, ToolboxOptions.CurrentVersion, DateTimeOffset.UtcNow);
                InstallLog.Write(layout, "single_file_launch action=" + decision.Action
                    + " version=" + decision.ActiveVersion + " adopted=" + (decision.InstalledCopyCreated ? "true" : "false")
                    + " recovered=" + (decision.RecoveredPendingUpdate ? "true" : "false"));
                if (decision.Action == SingleFileLaunchAction.Relaunch)
                {
                    var launch = new ProcessStartInfo
                    {
                        FileName = decision.ExecutablePath,
                        WorkingDirectory = layout.VersionDir(decision.ActiveVersion),
                        UseShellExecute = false,
                    };
                    foreach (var argument in e.Args) launch.ArgumentList.Add(argument);
                    if (Process.Start(launch) is null) throw new IOException("The adopted process did not start.");
                    Shutdown(0);
                    return;
                }
            }
            catch (Exception ex)
            {
                try { InstallLog.Write(new InstallLayout(options.DataRoot), "single_file_bootstrap_error type=" + ex.GetType().Name); } catch { }
                var message = ex is SingleFileBootstrapException ? ex.Message
                    : "无法准备 ZeroToolbox 的单文件运行环境。请检查应用数据目录的可用空间和写入权限后重试。";
                MessageBox.Show(message, "ATAS工具箱", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
#endif

            try
            {
                _session = new ToolboxSession(this, options);
                await _session.StartAsync();
            }
            catch (Exception ex)
            {
                try { InstallLog.Write(new InstallLayout(options.DataRoot), "toolbox_host_error type=" + ex.GetType().Name); } catch { }
                MessageBox.Show("工具箱暂时无法启动，请稍后重试。", "ATAS工具箱", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _session?.Dispose(); } catch { }
            base.OnExit(e);
        }

        private void OnUnobserved(object sender, UnobservedTaskExceptionEventArgs args)
        {
            try { LauncherLog.Write("ui", "toolkit_unobserved_task_error=" + args.Exception.GetType().Name); } catch { }
            args.SetObserved();
        }

        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try { LauncherLog.Write("ui", "toolkit_unhandled_error=" + e.Exception.GetType().Name + " stack=" + e.Exception.StackTrace); } catch { }
            // Keep the host alive just as each original launcher kept its own window alive:
            // backend failures are rendered as operation state, not allowed to vanish silently.
            try
            {
                MessageBox.Show("界面遇到意外问题，请稍后重试或查看运行日志。", "ATAS工具箱", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
            e.Handled = true;
        }
    }
}
