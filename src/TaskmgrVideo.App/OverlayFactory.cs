using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>Creates the overlay backend, falling back to the other one if it cannot start.</summary>
internal static class OverlayFactory
{
    public static IOverlay Create(OverlayBackend backend, IntPtr chartHandle = default)
    {
        if (backend == OverlayBackend.Child)
        {
            if (chartHandle == IntPtr.Zero)
            {
                DebugLog.Write("overlay", "child backend requested without a chart handle, falling back to GDI");
            }
            else
            {
                try
                {
                    return new ChildOverlay(chartHandle);
                }
                catch (Exception ex)
                {
                    DebugLog.Write("overlay", $"child backend failed ({ex.Message}), falling back to GDI");
                }
            }
        }

        if (backend == OverlayBackend.Direct2D)
        {
            try
            {
                return new VideoOverlay();
            }
            catch (Exception ex)
            {
                DebugLog.Write("overlay", $"Direct2D backend failed ({ex.Message}), falling back to GDI");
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
