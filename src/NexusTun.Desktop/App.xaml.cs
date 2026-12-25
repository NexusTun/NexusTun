using System.Diagnostics;
using System.IO;
using System.Windows;
using NexusTun.Core;
using ReactiveUI;
using ReactiveUI.Builder;
using ServiceLib.Common;
using ServiceLib.Manager;

namespace NexusTun.Desktop;

public partial class App : Application
{
    private static EventWaitHandle? _singleInstanceHandle;

    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            Logging.SaveLog("NexusTun.DispatcherUnhandledException", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                Logging.SaveLog("NexusTun.CurrentDomainUnhandledException", ex);
            }
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var instanceKey = "NexusTun_" + Utils.GetMd5(Utils.GetExePath());
        _singleInstanceHandle = new EventWaitHandle(false, EventResetMode.AutoReset, instanceKey, out var createdNew);
        if (!createdNew)
        {
            _singleInstanceHandle.Set();
            Shutdown(0);
            return;
        }

        var check = NexusTunBootstrap.InitializeAndInspect();
        if (check.ErrorMessage is not null)
        {
            NexusTun.Desktop.Windows.NexusTunDialogWindow.ShowInfo(null, "NexusTun", check.ErrorMessage, isWarning: true);
            Shutdown(1);
            return;
        }

        AppManager.Instance.InitComponents();

        RxAppBuilder.CreateReactiveUIBuilder()
            .WithWpf()
            .BuildApp();

        var mainWindow = new MainWindow(check);
        MainWindow = mainWindow;
        mainWindow.Show();

        // Listen for second-instance activation so clicking the app icon restores the window from System Tray
        _ = Task.Run(() =>
        {
            while (_singleInstanceHandle is not null)
            {
                try
                {
                    if (_singleInstanceHandle.WaitOne())
                    {
                        Dispatcher.BeginInvoke(() => mainWindow.RestoreFromTray());
                    }
                }
                catch
                {
                    break;
                }
            }
        });

        SessionEnding += (_, _) =>
        {
            try
            {
                mainWindow.ShutdownGracefullyOnSystemExit();
            }
            catch { }
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceHandle?.Dispose();
        base.OnExit(e);
    }
}
