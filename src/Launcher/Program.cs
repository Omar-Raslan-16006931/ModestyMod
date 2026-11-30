namespace ModestyLauncher;

static class Program
{
    [STAThread]
    static void Main()
    {
        Updater.CleanupOldExe();
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        app.Run(new MainWindow());
    }
}
