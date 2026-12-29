using System.Diagnostics;
using System.Windows;
using NexusTun.Core;

namespace NexusTun.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool checking = args.FirstOrDefault() == "--update-health";
        bool recovering = false;
        try
        {
            if (args.FirstOrDefault() == "--apply-update")
                return UpdateCoordinator.RunHelper(args);
            if (UpdateCoordinator.IsRecoveryCopy)
            {
                recovering = true;
                return args.Length == 0 ? UpdateCoordinator.Rescue() : 1;
            }
            if (checking)
            {
                if (args.Length != 4) return 1;
                UpdateCoordinator.BeginHealth(args[1], Guid.ParseExact(args[2], "N"), int.Parse(args[3]));
            }
            else
            {
                recovering = true;
                if (UpdateCoordinator.ResumeInterruptedInstall()) return 0;
                recovering = false;
            }

            using var lifetime = UpdateCoordinator.EnterApplication();
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
        catch (UnauthorizedAccessException) when (recovering && args.Length == 0)
        {
            if (!ServiceLib.Common.Utils.IsAdministrator() && MessageBox.Show(
                "برای بازیابی آپدیت دسترسی کافی نیست. با دسترسی مدیر دوباره اجرا شود؟\n" +
                "Update recovery needs access. Retry as administrator?", "NexusTun", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" }); }
                catch (System.ComponentModel.Win32Exception) { return 1; }
            }
            else MessageBox.Show("با همان حساب و سطح دسترسی شروع آپدیت اجرا کنید.\nUse the original account and elevation level to finish recovery.", "NexusTun");
            return 1;
        }
        catch (Exception ex)
        {
            if (!checking) MessageBox.Show(ex.Message, "NexusTun Update", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
