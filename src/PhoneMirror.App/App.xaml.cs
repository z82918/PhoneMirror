using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace PhoneMirror.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Persist any unhandled crash so sudden exits can be diagnosed
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                var ex = args.ExceptionObject as Exception;
                File.AppendAllText(CrashLogPath,
                    $"[{DateTime.Now:HH:mm:ss.fff}] UNHANDLED ({(args.IsTerminating ? "terminating" : "caught")}): {ex}\r\n");
            }
            catch { }
        };

        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, args) =>
        {
            try
            {
                File.AppendAllText(CrashLogPath,
                    $"[{DateTime.Now:HH:mm:ss.fff}] UI UNHANDLED: {args.Exception}\r\n");
                args.Handled = true;
            }
            catch { }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try
            {
                File.AppendAllText(CrashLogPath,
                    $"[{DateTime.Now:HH:mm:ss.fff}] UNOBSERVED TASK: {args.Exception}\r\n");
                args.SetObserved();
            }
            catch { }
        };

        base.OnStartup(e);
    }

    private static string CrashLogPath
    {
        get
        {
            Directory.CreateDirectory(AppDomain.CurrentDomain.BaseDirectory);
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log");
        }
    }
}
