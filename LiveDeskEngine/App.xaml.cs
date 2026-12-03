using System.Windows;

namespace LiveDeskEngine;

public partial class App : Application
{
    private Mutex? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(true, @"Local\LiveDeskEngine", out bool first);
        if (!first)
        {
            if (!e.Args.Contains("--background")) Engine.Desktop.ActivateExisting(e.Args.Contains("--desktop-test"));
            Shutdown();
            return;
        }

        try
        {
            if (!Engine.Prerequisites.EnsureWebView(e.Args.Contains("--background")))
            {
                Shutdown(2);
                return;
            }
            var window = new MainWindow(e.Args);
            MainWindow = window;
            if (!e.Args.Contains("--background")) window.Show();
            if (e.Args.Contains("--desktop-test"))
                window.Dispatcher.BeginInvoke(new Action(window.RequestDesktopTest));
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "LiveDesk Engine");
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
