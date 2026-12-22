namespace EffectiveLocCounter.WinForms;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        string? startupFolder = null;
        if (args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
        {
            var candidate = args[0].Trim().Trim('"');
            if (Directory.Exists(candidate))
            {
                startupFolder = candidate;
            }
            else if (File.Exists(candidate))
            {
                startupFolder = Path.GetDirectoryName(candidate);
            }
        }

        Application.Run(new MainForm(startupFolder));
    }
}