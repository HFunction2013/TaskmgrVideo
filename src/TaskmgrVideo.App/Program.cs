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
        Strings.Apply(PlaybackSettings.Load(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaskmgrVideo",
            "settings.json")).Language);

        VideoOverlay overlay;
        try
        {
            overlay = new VideoOverlay();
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