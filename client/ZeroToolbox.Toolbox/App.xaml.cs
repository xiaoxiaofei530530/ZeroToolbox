using System;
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
