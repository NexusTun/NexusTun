using System.Diagnostics;
using System.IO;
using System.Windows;
using NexusTun.Core;
using NexusTun.Desktop.Localization;
using NexusTun.Desktop.Windows;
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
            if (UpdateCoordinator.CheckingHealth) { e.Handled = true; Shutdown(1); return; }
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

        var migration = UpdateCoordinator.CheckingHealth ? new MigrationCheck(AppContext.BaseDirectory) : null;
        var check = NexusTunBootstrap.InitializeAndInspect();
        if (check.ErrorMessage is not null)
        {
            if (UpdateCoordinator.CheckingHealth) { Shutdown(1); return; }
            NexusTunDialogWindow.ShowInfo(null, "NexusTun", check.ErrorMessage, isWarning: true);
            Shutdown(1);
            return;
        }

        // First-run language selection (if user hasn't picked a language yet)
        var savedOptions = ConnectionOptions.Load();
        if ((UpdateCoordinator.CheckingHealth || UpdateCoordinator.CheckingRollback) && string.IsNullOrWhiteSpace(savedOptions.Language))
            Loc.Apply(AppLanguage.Normalize(null), notify: false);
        else if (string.IsNullOrWhiteSpace(savedOptions.Language))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var picker = new LanguagePickerWindow();
            picker.ShowDialog();
            var chosen = AppLanguage.Normalize(picker.SelectedLanguage);
            try
            {
                (savedOptions with { Language = chosen }).Save();
            }
            catch (Exception ex)
            {
                Logging.SaveLog("NexusTun.SaveInitialLanguage", ex);
            }
            Loc.Apply(chosen, notify: false);
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
        else
        {
            Loc.Apply(savedOptions.Language, notify: false);
        }

        if (!AppManager.Instance.InitComponents() && (UpdateCoordinator.CheckingHealth || UpdateCoordinator.CheckingRollback)) { Shutdown(1); return; }

        RxAppBuilder.CreateReactiveUIBuilder()
            .WithWpf()
            .BuildApp();

        var mainWindow = new MainWindow(check, migration);
        MainWindow = mainWindow;
        if (UpdateCoordinator.CheckingHealth || UpdateCoordinator.CheckingRollback) mainWindow.IsEnabled = false;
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
