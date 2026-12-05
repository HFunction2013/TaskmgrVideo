using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

internal static class Program
{
    private const string MutexName = @"Local\TaskmgrVideo.SingleInstance.Mutex";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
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
            // With a chart child, the window is created on the first tick once the
            // tracker has a handle; do not start a topmost one that would only hide
            // a failure of the child backend.
            overlay = settings.Backend == OverlayBackend.Child
                ? new PlaceholderOverlay()
                : OverlayFactory.Create(settings.Backend);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"{Strings.MsgOverlayFailed}\n\n{ex.Message}",
                Strings.AppName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.Run(new TrayContext(overlay));
    }
}