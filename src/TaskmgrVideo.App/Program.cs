using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

internal static class Program
{
    private const string MutexName = @"Local\TaskmgrVideo.SingleInstance.Mutex";

    [STAThread]
    private static void Main(string[] args)
    {
        // Unattended CI run: it must never sit on a message box.
        var e2e = E2eOptions.TryParse(args);

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            if (e2e is not null)
            {
                Environment.ExitCode = 3;
                return;
            }

            MessageBox.Show(
                Strings.MsgAlreadyRunning,
                Strings.AppName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        var settings = PlaybackSettings.Load(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaskmgrVideo",
            "settings.json"));
        Strings.Apply(settings.Language);

        IOverlay overlay;
        try
        {
            overlay = OverlayFactory.Create(settings.Backend);
        }
        catch (Exception ex)
        {
            if (e2e is not null)
            {
                Console.Error.WriteLine(ex.Message);
                Environment.ExitCode = 4;
                return;
            }

            MessageBox.Show(
                $"{Strings.MsgOverlayFailed}\n\n{ex.Message}",
                Strings.AppName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.Run(new TrayContext(overlay, e2e));
    }
}