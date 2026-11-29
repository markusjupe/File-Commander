namespace FileCommander;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // SSH_ASKPASS helper mode for password logins: ssh starts this program and reads the password from its output.
        // Only active when ssh passes the password in the environment; no window is created.
        string secret = Environment.GetEnvironmentVariable(RemoteClient.AskpassVariable);
        if (!string.IsNullOrEmpty(secret) && args.Length > 0)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(secret + "\n");
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(bytes, 0, bytes.Length);
            stdout.Flush();
            return;
        }

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        ApplicationConfiguration.Initialize();
        var prefs = AppSettings.Load();
        Loc.Language = prefs.Language ?? Loc.Detect();
        ThemeManager.SetFontSize(prefs.FontSize);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) =>
            MessageBox.Show(e.Exception.Message, "File Commander - Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Application.Run(new MainForm(args));
    }
}
