using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>Creates the overlay backend, falling back to the other one if it cannot start.</summary>
internal static class OverlayFactory
{
    public static IOverlay Create(OverlayBackend backend, IntPtr chartHandle = default)
    {
        if (backend is OverlayBackend.Direct2D or OverlayBackend.Child)
        {
            try
            {
                // CPURacer's recipe: topmost layered window, DWM glass, Direct2D.
                return new VideoOverlay();
            }
            catch (Exception ex)
            {
                DebugLog.Write("overlay", $"external Direct2D overlay failed ({ex.Message}), falling back to GDI");
            }
        }

        try
        {
            return new GdiLayeredOverlay();
        }
        catch (Exception ex)
        {
            DebugLog.Write("overlay", $"GDI backend failed ({ex.Message}), falling back to Direct2D");
            return new VideoOverlay();
        }
    }
}
