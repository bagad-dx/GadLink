namespace GadLink.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, "GadLinkSingleInstance", out var isNew);
        if (!isNew)
        {
            MessageBox.Show("GadLink sudah berjalan. Cek ikon di system tray dekat jam.",
                "GadLink", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.ThreadException += (_, e) => WriteCrashLog(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog(e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    private static void WriteCrashLog(Exception? exception)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GadLink");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "gadlink.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ERROR: {exception}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
