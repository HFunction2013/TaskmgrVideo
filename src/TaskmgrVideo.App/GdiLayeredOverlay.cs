using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TaskmgrVideo.Logic;
using static TaskmgrVideo.App.GdiInterop;

namespace TaskmgrVideo.App;

/// <summary>
/// Overlay painted with <c>UpdateLayeredWindow</c>: a 32-bit premultiplied DIB that GDI
/// blits straight into the compositor. Slower per frame than Direct2D, but it is the
/// backend that behaves identically on every Windows version we care about, including
/// the Windows 10 builds where a D2D hwnd target draws nothing into a layered window.
/// </summary>
internal sealed class GdiLayeredOverlay : IOverlay
{
    private readonly Win32.WndProc _wndProc;
    private readonly string _className = "TaskmgrVideo.GdiOverlay." + Guid.NewGuid().ToString("N");

    private IntPtr _hwnd;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _oldBitmap;
    private IntPtr _bits;

    private int _width = 1;
    private int _height = 1;
    private byte[] _canvas = new byte[4];
    private int _x;
    private int _y;
    private bool _disposed;

    public GdiLayeredOverlay()
    {
        _wndProc = WindowProcedure;
        CreateWindow();
        CreateSurface(1, 1);
        WindowStatus = "gdi=created";
    }

    public bool IsVisible { get; private set; }

    public IntPtr Handle => _hwnd;

    public string WindowStatus { get; private set; } = "gdi=hidden";

    public void Show(int x, int y, int width, int height)
    {
        if (width < 1 || height < 1)
        {
            Hide();
            return;
        }

        if (width != _width || height != _height)
        {
            CreateSurface(width, height);
        }

        _x = x;
        _y = y;

        var destination = new NativePoint(x, y);
        var size = new NativeSize(width, height);
        var source = new NativePoint(0, 0);
        var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };

        // UpdateLayeredWindow also moves and shows the window.
        if (!UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref destination, ref size, _memDc, ref source, 0, ref blend, UlwAlpha))
        {
            var error = Marshal.GetLastWin32Error();
            WindowStatus = $"gdi=update-failed({error})";
            DebugLog.WriteEvery("gdi-show-fail", "overlay", $"UpdateLayeredWindow @Show failed: {error}", TimeSpan.FromSeconds(2));
            IsVisible = false;
            return;
        }

        // UpdateLayeredWindow neither shows nor raises the window; without this the
        // window keeps the hidden state it had after CreateWindowEx and nothing is seen.
        _ = Win32.ShowWindow(_hwnd, Win32.SwShowNoActivate);
        _ = Win32.SetWindowPos(
            _hwnd,
            Win32.HwndTopmost,
            0,
            0,
            0,
            0,
            Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoActivate);

        IsVisible = Win32.IsWindowVisible(_hwnd);

        var rect = Win32.GetWindowRect(_hwnd, out var actual) ? actual : default;
        WindowStatus = IsVisible
            ? $"gdi=visible {width}x{height}@{x},{y} window={rect.Width}x{rect.Height}@{rect.Left},{rect.Top}"
            : $"gdi=hidden-by-system {width}x{height}";
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero)
        {
            _ = Win32.ShowWindow(_hwnd, Win32.SwHide);
        }

        IsVisible = false;
        WindowStatus = "gdi=hidden";
    }

    public void Render(byte[] frame, int frameWidth, int frameHeight, LayoutBox box, float backdropAlpha, bool debugBorder)
    {
        if (_disposed || _bits == IntPtr.Zero)
        {
            return;
        }

        OverlayComposer.Compose(_canvas, _width, _height, frame, frameWidth, frameHeight, box, backdropAlpha, debugBorder);

        // One contiguous copy per frame; 4 MB at worst, well under a millisecond.
        Marshal.Copy(_canvas, 0, _bits, Math.Min(_canvas.Length, _width * _height * 4));

        if (!IsVisible)
        {
            return;
        }

        // psize must describe the source bitmap: passing 0x0 makes the call fail with
        // ERROR_GEN_FAILURE (31), which is exactly how a "blank but running" overlay
        // looked before this was fixed.
        var destination = new NativePoint(_x, _y);
        var size = new NativeSize(_width, _height);
        var source = new NativePoint(0, 0);
        var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };

        if (!UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref destination, ref size, _memDc, ref source, 0, ref blend, UlwAlpha))
        {
            var error = Marshal.GetLastWin32Error();
            WindowStatus = $"gdi=update-failed({error})";
            DebugLog.WriteEvery(
                "gdi-render-fail",
                "overlay",
                $"UpdateLayeredWindow @Render failed: {error} (size {_width}x{_height} at {_x},{_y})",
                TimeSpan.FromSeconds(2));
        }
    }

    public bool TrySaveFrame(string path)
    {
        try
        {
            using var bitmap = new Bitmap(_width, _height, PixelFormat.Format32bppArgb);
            var data = bitmap.LockBits(
                new Rectangle(0, 0, _width, _height),
                ImageLockMode.WriteOnly,
                PixelFormat.Format32bppArgb);

            Marshal.Copy(_canvas, 0, data.Scan0, _width * _height * 4);
            bitmap.UnlockBits(data);
            bitmap.Save(path, ImageFormat.Png);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("overlay", "saving the frame failed: " + ex.Message);
            return false;
        }
    }

    private void CreateSurface(int width, int height)
    {
        if (_memDc == IntPtr.Zero)
        {
            _memDc = CreateCompatibleDC(IntPtr.Zero);
        }

        if (_dib != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                _ = SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }

            _ = DeleteObject(_dib);
            _dib = IntPtr.Zero;
            _bits = IntPtr.Zero;
        }

        var header = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                // Negative height: top-down rows, matching our managed buffer layout.
                Height = -height,
                Planes = 1,
                BitCount = 32,
                Compression = BiRgb,
                SizeImage = (uint)(width * height * 4),
            },
        };

        _dib = CreateDIBSection(_memDc, ref header, DibRgbColors, out _bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero || _bits == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"CreateDIBSection({width}x{height}) failed: {Marshal.GetLastWin32Error()}");
        }

        _oldBitmap = SelectObject(_memDc, _dib);
        _width = width;
        _height = height;
        _canvas = new byte[Math.Max(4, width * height * 4)];
        DebugLog.Write("overlay", $"gdi surface {width}x{height}");
    }

    private void CreateWindow()
    {
        var instance = Win32.GetModuleHandle(null);
        var windowClass = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            Instance = instance,
            WindowProc = _wndProc,
            ClassName = _className,
        };

        if (Win32.RegisterClassEx(ref windowClass) == 0)
        {
            throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}");
        }

        const uint exStyle =
            Win32.WsExLayered | Win32.WsExTransparent | Win32.WsExTopmost | Win32.WsExNoActivate
            | Win32.WsExToolWindow;
        _hwnd = Win32.CreateWindowEx(
            exStyle,
            _className,
            "TaskmgrVideo Overlay (GDI)",
            Win32.WsPopup,
            0,
            0,
            1,
            1,
            IntPtr.Zero,
            IntPtr.Zero,
            instance,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            _ = Win32.UnregisterClass(_className, instance);
            throw new InvalidOperationException($"CreateWindowEx failed: {error}");
        }

        DebugLog.Write("overlay", $"gdi overlay window 0x{_hwnd.ToInt64():X}");
    }

    private IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == Win32.WmDestroy)
        {
            IsVisible = false;
            return IntPtr.Zero;
        }

        return Win32.DefWindowProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            _ = Win32.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_dib != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                _ = SelectObject(_memDc, _oldBitmap);
            }

            _ = DeleteObject(_dib);
            _dib = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            _ = DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
    }
}