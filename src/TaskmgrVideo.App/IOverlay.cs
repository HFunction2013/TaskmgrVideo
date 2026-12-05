using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>Click-through window that paints the decoded frames over the Taskmgr chart.</summary>
internal interface IOverlay : IDisposable
{
    bool IsVisible { get; }

    /// <summary>Overlay window handle (for z-order diagnostics).</summary>
    IntPtr Handle { get; }

    string WindowStatus { get; }

    void Show(int x, int y, int width, int height);

    void Hide();

    void Render(byte[] frame, int frameWidth, int frameHeight, LayoutBox box, float backdropAlpha, bool debugBorder);

    /// <summary>Writes what this backend actually composited; false when unsupported.</summary>
    bool TrySaveFrame(string path);
}