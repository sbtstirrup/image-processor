namespace ImageProcessor;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // Optional: a folder to open on startup, e.g. `dotnet run -- "C:\Photos"`.
        string? initialFolder = args.Length > 0 && Directory.Exists(args[0]) ? args[0] : null;
        Application.Run(new MainForm(initialFolder));
    }
}
