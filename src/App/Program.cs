namespace WinCleaner;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, @"Global\WinCleaner", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => MessageBox.Show(e.Exception.Message, "WinCleaner");
        try { Application.Run(new MainForm()); }
        catch (Exception e) { MessageBox.Show(e.Message, "WinCleaner could not start"); }
    }
}
