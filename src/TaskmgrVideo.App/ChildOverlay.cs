using System.Runtime.InteropServices;
using TaskmgrVideo.Logic;
using static TaskmgrVideo.App.GdiInterop;
using ScreenPoint = TaskmgrVideo.App.Win32.NativePoint;

namespace TaskmgrVideo.App;

/// <summary>
/// A child window reparented into the Taskmgr chart: it shares the chart's z-order slot,
/// so nothing has to win a topmost race. Content is still a premultiplied DIB, blitted
/// with <c>UpdateLayeredWindow</c> in child mode (window DC), which is the part layered
/// windows guarantee on every supported Windows 10 build.
/// </summary>
internal sealed class ChildOverlay : IOverlay
{
    private readonly Win32.WndProc _wndProc;
    private readonly string _className = "TaskmgrVideo.ChildOverlay." + Guid.NewGuid().ToString("N");

    private IntPtr _hwnd;
    private IntPtr _parent;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _oldBitmap;
    private IntPtr _bits;

    private int _width = 1;
    private int _height = 1;
    private byte[] _canvas = new byte[4];
    private bool _disposed;

    public ChildOverlay(IntPtr parent)
    {
        _parent = parent;
        _wndProc = WindowProcedure;
        CreateWindow();
        CreateSurface(1, 1);
        WindowStatus = "child=created";
    }

    public bool IsVisible { get; private set; }

    public string WindowStatus { get; private set; } = "child=hidden";

    public IntPtr Handle => _hwnd;

    public string ParentStatus { get; private set; } = "parent=none";

    public IntPtr Parent
    {
        get => _parent;
        set
        {
            if (value == _parent || value == IntPtr.Zero)
            {
                return;
            }

            _parent = value;
            Reparent(_parent);
            DebugLog.Write("overlay", $"child re-parented to 0x{value.ToInt64():X}");
        }
    }

    /// <summary>Positions the child in *chart client coordinates*.</summary>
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

        if (!Win32.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                x,
                y,
                width,
                height,
                Win32.SwpNoZOrder | Win32.SwpNoActivate | Win32.SwpShowWindow))
        {
            WindowStatus = $"child=pos-failed({Marshal.GetLastWin32Error()})";
            IsVisible = false;
            return;
        }

        _ = Win32.ShowWindow(_hwnd, Win32.SwShowNoActivate);
        IsVisible = Win32.IsWindowVisible(_hwnd);
        WindowStatus = IsVisible
            ? $"child=visible {width}x{height}@{x},{y} (client) {ParentStatus}"
            : $"child=hidden-by-parent {width}x{height} {ParentStatus}";
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero)
        {
            _ = Win32.ShowWindow(_hwnd, Win32.SwHide);
        }

        IsVisible = false;
        WindowStatus = "child=hidden";
    }

    public void Render(byte[] frame, int frameWidth, int frameHeight, LayoutBox box, float backdropAlpha, bool debugBorder)
    {
        if (_disposed || _bits == IntPtr.Zero)
        {
            return;
        }

        OverlayComposer.Compose(_canvas, _width, _height, frame, frameWidth, frameHeight, box, backdropAlpha, debugBorder);
        Marshal.Copy(_canvas, 0, _bits, Math.Min(_canvas.Length, _width * _height * 4));

        if (!IsVisible)
        {
            return;
        }

        // Child mode: destination DC comes from the window, so the blit lands inside
        // the chart instead of on the screen.
        using var dc = new WindowDc(_hwnd);
        if (dc.IsInvalid)
        {
            WindowStatus = "child=dc-failed";
            return;
        }

        var destination = new NativePoint(0, 0);
        var size = new NativeSize(_width, _height);
        var source = new NativePoint(0, 0);
        var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };

        if (!UpdateLayeredWindow(_hwnd, dc.Handle, ref destination, ref size, _memDc, ref source, 0, ref blend, UlwAlpha))
        {
            var error = Marshal.GetLastWin32Error();
            WindowStatus = $"child=update-failed({error})";
            DebugLog.WriteEvery("child-render-fail", "overlay", $"UpdateLayeredWindow @Render failed: {error} ({_width}x{_height})", TimeSpan.FromSeconds(2));
        }
    }

    public bool TrySaveFrame(string path)
    {
        try
        {
            using var bitmap = new Bitmap(_width, _height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bitmap.LockBits(
                new Rectangle(0, 0, _width, _height),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            Marshal.Copy(_canvas, 0, data.Scan0, _width * _height * 4);
            bitmap.UnlockBits(data);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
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
            throw new InvalidOperationException($"CreateDIBSection({width}x{height}) failed: {Marshal.GetLastWin32Error()}");
        }

        _oldBitmap = SelectObject(_memDc, _dib);
        _width = width;
        _height = height;
        _canvas = new byte[Math.Max(4, width * height * 4)];
        DebugLog.Write("overlay", $"child surface {width}x{height}");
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

        // CreateWindowEx refuses a WS_CHILD window whose parent belongs to another
        // process (ERROR_ACCESS_DENIED, 5), and Taskmgr always is another process.
        // The supported route is a popup first, then SetParent into the chart.
        const uint exStyle = Win32.WsExLayered | Win32.WsExTransparent | Win32.WsExNoActivate | Win32.WsExToolWindow;
        _hwnd = Win32.CreateWindowEx(
            exStyle,
            _className,
            "TaskmgrVideo Overlay (child)",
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

        Reparent(_parent);
        DebugLog.Write("overlay", $"child overlay 0x{_hwnd.ToInt64():X} under 0x{_parent.ToInt64():X}");
    }

    /// <summary>Moves the window under the chart and turns it into a real child.</summary>
    private void Reparent(IntPtr parent)
    {
        if (parent == IntPtr.Zero)
        {
            return;
        }

        _ = Win32.SetParent(_hwnd, parent);
        if (Win32.GetParent(_hwnd) != parent)
        {
            var error = Marshal.GetLastWin32Error();
            ParentStatus = $"parent=denied({error})";
            throw new InvalidOperationException($"SetParent failed: {error}");
        }

        var style = Win32.GetWindowLongPtr(_hwnd, Win32.GwlStyle).ToInt64();
        style = (style & ~(long)Win32.WsPopupStyle) | Win32.WsChild | Win32.WsClipChildren;
        _ = Win32.SetWindowLongPtr(_hwnd, Win32.GwlStyle, new IntPtr(style));
        ParentStatus = $"parent=0x{parent.ToInt64():X}";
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

    private readonly struct WindowDc : IDisposable
    {
        private readonly IntPtr _window;

        public WindowDc(IntPtr window)
        {
            _window = window;
            Handle = Win32.GetDC(window);
        }

        public IntPtr Handle { get; }

        public bool IsInvalid => Handle == IntPtr.Zero;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                _ = Win32.ReleaseDC(_window, Handle);
            }
        }
    }
}