using Microsoft.UI.Xaml;

namespace DiskScope.App;

public partial class App : Application
{
    private Window? window;
    public App() { InitializeComponent(); UnhandledException += (_, e) => LogFailure(e.Exception); }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { window = new MainWindow(); window.Activate(); }
        catch (Exception ex) { LogFailure(ex); throw; }
    }
    private static void LogFailure(Exception exception)
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiskScope");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "last-error.txt"), DateTimeOffset.Now + "\n" + exception);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
