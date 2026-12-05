using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>Stand-in until the tracker can hand us a chart handle; never shows anything.</summary>
internal sealed class PlaceholderOverlay : IOverlay
{
    public bool IsVisible => false;

    public string WindowStatus => "waiting for the chart handle";

    public IntPtr Handle => IntPtr.Zero;

    public void Show(int x, int y, int width, int height) { }

    public void Hide() { }

    public void Render(byte[] frame, int frameWidth, int frameHeight, LayoutBox box, float backdropAlpha, bool debugBorder) { }

    public bool TrySaveFrame(string path) => false;

    public void Dispose() { }
}
