using System.Runtime.InteropServices;
using static TaskmgrVideo.App.GdiInterop;
using static TaskmgrVideo.App.Win32;

namespace TaskmgrVideo.App;

/// <summary>
/// Ground-truth diagnostics for "the window is there but nothing is on screen".
/// Reading the composited desktop back tells us whether our pixels really reach
/// the screen, which no amount of window-state queries can answer.
/// </summary>
internal static class ScreenProbe
{
    private const uint GwHwndNext = 2;
    private const uint SrcCopy = 0x00CC0020;

    [DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(
        IntPtr destination,
        int x,
        int y,
        int width,
        int height,
        IntPtr source,
        int sourceX,
        int sourceY,
        uint rop);

    /// <summary>
    /// Returns the zero-based position of <paramref name="hwnd"/> in the top-level
    /// z-order (0 = topmost window on the desktop) and the position of
    /// <paramref name="other"/>. Fewer means higher on screen.
    /// </summary>
    public static (int Target, int Other) ZOrderRank(IntPtr hwnd, IntPtr other)
    {
        var target = -1;
        var otherRank = -1;
        var rank = 0;

        for (var current = GetTopWindow(IntPtr.Zero);
             current != IntPtr.Zero && rank < 4000;
             current = GetWindow(current, GwHwndNext))
        {
            if (current == hwnd)
            {
                target = rank;
            }
            else if (current == other)
            {
                otherRank = rank;
            }

            if (target >= 0 && otherRank >= 0)
            {
                break;
            }

            rank++;
        }

        return (target, otherRank);
    }

    /// <summary>
    /// Reads a small patch of the composited desktop back and compares it with the
    /// colour the self-test paints. A high match means our pixels are really on
    /// screen; a low match with a visible window means something covers us.
    /// </summary>
    public static bool TrySample(
        int x,
        int y,
        int width,
        int height,
        byte targetR,
        byte targetG,
        byte targetB,
        out byte avgR,
        out byte avgG,
        out byte avgB,
        out double matchPercent,
        out string error)
    {
        avgR = avgG = avgB = 0;
        matchPercent = 0;
        error = "";

        var sampleWidth = Math.Clamp(width, 1, 64);
        var sampleHeight = Math.Clamp(height, 1, 64);
        var sampleX = x + Math.Max(0, (width - sampleWidth) / 2);
        var sampleY = y + Math.Max(0, (height - sampleHeight) / 2);

        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
        {
            error = "no desktop DC";
            return false;
        }

        var memory = CreateCompatibleDC(screen);
        var header = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = sampleWidth,
                Height = -sampleHeight,
                Planes = 1,
                BitCount = 32,
                Compression = BiRgb,
                SizeImage = (uint)(sampleWidth * sampleHeight * 4),
            },
        };

        var dib = CreateDIBSection(memory, ref header, DibRgbColors, out var bits, IntPtr.Zero, 0);
        try
        {
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                error = $"CreateDIBSection failed: {Marshal.GetLastWin32Error()}";
                return false;
            }

            var old = SelectObject(memory, dib);
            if (!BitBlt(memory, 0, 0, sampleWidth, sampleHeight, screen, sampleX, sampleY, SrcCopy))
            {
                error = $"BitBlt failed: {Marshal.GetLastWin32Error()}";
                _ = SelectObject(memory, old);
                return false;
            }

            _ = SelectObject(memory, old);

            var pixels = new byte[sampleWidth * sampleHeight * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);

            long sumR = 0, sumG = 0, sumB = 0;
            var matches = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var b = pixels[i];
                var g = pixels[i + 1];
                var r = pixels[i + 2];
                sumB += b;
                sumG += g;
                sumR += r;
                if (Math.Abs(r - targetR) <= 10 && Math.Abs(g - targetG) <= 10 && Math.Abs(b - targetB) <= 10)
                {
                    matches++;
                }
            }

            var count = pixels.Length / 4;
            avgR = (byte)(sumR / count);
            avgG = (byte)(sumG / count);
            avgB = (byte)(sumB / count);
            matchPercent = 100.0 * matches / count;
            return true;
        }
        finally
        {
            if (dib != IntPtr.Zero)
            {
                _ = DeleteObject(dib);
            }

            if (memory != IntPtr.Zero)
            {
                _ = DeleteDC(memory);
            }

            _ = ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
