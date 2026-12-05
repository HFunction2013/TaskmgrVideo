using System.Diagnostics;
using System.Runtime.InteropServices;
using TaskmgrVideo.Logic;
using Vortice;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;
using PixelFormat = Vortice.DCommon.PixelFormat;

namespace TaskmgrVideo.App;

/// <summary>
/// Click-through, always-on-top window that paints the decoded video over the
/// Taskmgr chart. It never activates, so all mouse input reaches Taskmgr.
/// </summary>
internal sealed class VideoOverlay : IOverlay
{
    private readonly Win32.WndProc _wndProc;
    private readonly string _className = $"TaskmgrVideo.Overlay.{Guid.NewGuid():N}";

    private IntPtr _hwnd;
    private ID2D1Factory? _factory;
    private ID2D1HwndRenderTarget? _target;
    private ID2D1Bitmap? _bitmap;
    private ID2D1SolidColorBrush? _backdropBrush;
    private ID2D1SolidColorBrush? _debugBrush;

    private int _width = 1;
    private int _height = 1;
    private int _frameWidth;
    private int _frameHeight;
    private bool _disposed;

    public VideoOverlay()
    {
        _wndProc = WindowProcedure;
        CreateWindow();
    }

    public bool IsVisible { get; private set; }

    public IntPtr Handle => _hwnd;

    /// <summary>Direct2D keeps the frame on the GPU; nothing to hand back as pixels.</summary>
    public bool TrySaveFrame(string path) => false;

    public string WindowStatus { get; private set; } = "window=hidden";

    public void Show(int x, int y, int width, int height)
    {
        if (width < 1 || height < 1)
        {
            Hide();
            return;
        }

        if (width != _width || height != _height)
        {
            _width = width;
            _height = height;
            try
            {
                _target?.Resize(new SizeI(width, height));
            }
            catch (Exception ex)
            {
                Logic.DebugLog.Write("overlay", $"resize to {width}x{height} failed: {ex.Message}");
                DisposeTarget();
            }
        }

        if (!Win32.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                x,
                y,
                width,
                height,
                Win32.SwpNoZOrder | Win32.SwpNoActivate | Win32.SwpNoOwnerZOrder | Win32.SwpShowWindow))
        {
            WindowStatus = $"window=pos-fail({Marshal.GetLastWin32Error()})";
            IsVisible = false;
            return;
        }

        IsVisible = true;
        WindowStatus = "window=visible";
    }

    public void Hide()
    {
        if (!IsVisible || _hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = Win32.ShowWindow(_hwnd, Win32.SwHide);
        IsVisible = false;
        WindowStatus = "window=hidden";
    }

    /// <summary>Uploads one premultiplied BGRA frame and paints it at <paramref name="box"/>.</summary>
    public void Render(byte[] frame, int frameWidth, int frameHeight, LayoutBox box, float backdropAlpha, bool debugBorder)
    {
        if (!IsVisible || _disposed)
        {
            return;
        }

        try
        {
            var target = EnsureTarget();
            if (target is null)
            {
                return;
            }

            EnsureBitmap(target, frameWidth, frameHeight);
            if (_bitmap is not null)
            {
                unsafe
                {
                    fixed (byte* pointer = frame)
                    {
                        _bitmap.CopyFromMemory((IntPtr)pointer, (uint)(frameWidth * 4));
                    }
                }
            }

            target.BeginDraw();
            target.Clear(new Color4(0f, 0f, 0f, 0f));

            if (backdropAlpha > 0.01f && _backdropBrush is not null)
            {
                _backdropBrush.Color = new Color4(0f, 0f, 0f, backdropAlpha);
                target.FillRectangle(new RawRectF(0f, 0f, _width, _height), _backdropBrush);
            }

            if (_bitmap is not null && box.Width > 0 && box.Height > 0)
            {
                target.PushAxisAlignedClip(
                    new RawRectF(0f, 0f, _width, _height),
                    AntialiasMode.Aliased);
                target.DrawBitmap(
                    _bitmap,
                    new Rect(box.X, box.Y, box.Width, box.Height),
                    1f,
                    BitmapInterpolationMode.Linear,
                    new Rect(0f, 0f, frameWidth, frameHeight));
                target.PopAxisAlignedClip();
            }

            if (debugBorder && _debugBrush is not null)
            {
                _debugBrush.Color = new Color4(0.86f, 0.24f, 0.24f, 0.9f);
                target.DrawRectangle(
                    new Rect(1f, 1f, Math.Max(1, _width - 2f), Math.Max(1, _height - 2f)),
                    _debugBrush,
                    2f);
            }

            target.EndDraw(out _, out _);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Overlay render failed: {ex}");
            Logic.DebugLog.Write("overlay", "render failed: " + ex.Message);
            DisposeTarget();
        }
    }

    private ID2D1HwndRenderTarget? EnsureTarget()
    {
        if (_target is not null)
        {
            return _target;
        }

        _factory ??= D2D1.D2D1CreateFactory<ID2D1Factory>();

        var properties = new RenderTargetProperties(
            RenderTargetType.Default,
            new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
            96f,
            96f,
            RenderTargetUsage.None,
            FeatureLevel.Default);
        var hwndProperties = new HwndRenderTargetProperties
        {
            Hwnd = _hwnd,
            PixelSize = new SizeI(_width, _height),
            PresentOptions = PresentOptions.Immediately,
        };

        _target = _factory.CreateHwndRenderTarget(properties, hwndProperties);
        _backdropBrush = _target.CreateSolidColorBrush(new Color4(0f, 0f, 0f, 0.4f));
        _debugBrush = _target.CreateSolidColorBrush(new Color4(0.86f, 0.24f, 0.24f, 0.9f));
        return _target;
    }

    private void EnsureBitmap(ID2D1HwndRenderTarget target, int frameWidth, int frameHeight)
    {
        if (_bitmap is not null && _frameWidth == frameWidth && _frameHeight == frameHeight)
        {
            return;
        }

        _bitmap?.Dispose();
        _bitmap = target.CreateBitmap(
            new SizeI(frameWidth, frameHeight),
            new BitmapProperties(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied)));
        _frameWidth = frameWidth;
        _frameHeight = frameHeight;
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
            "TaskmgrVideo Overlay",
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

        // Per-pixel alpha: let DWM treat the client area as glass so the cleared
        // (transparent) pixels really show the chart underneath.
        var margins = new Margins(-1, -1, -1, -1);
        _ = Win32.DwmExtendFrameIntoClientArea(_hwnd, ref margins);
        _ = Win32.SetLayeredWindowAttributes(_hwnd, 0, 255, Win32.LwaAlpha);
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

    private void DisposeTarget()
    {
        _bitmap?.Dispose();
        _backdropBrush?.Dispose();
        _debugBrush?.Dispose();
        _target?.Dispose();
        _bitmap = null;
        _backdropBrush = null;
        _debugBrush = null;
        _target = null;
        _frameWidth = 0;
        _frameHeight = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeTarget();
        _factory?.Dispose();
        _factory = null;

        if (_hwnd != IntPtr.Zero)
        {
            _ = Win32.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        _ = Win32.UnregisterClass(_className, Win32.GetModuleHandle(null));
        GC.KeepAlive(_wndProc);
    }
}