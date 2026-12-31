using System.Runtime.InteropServices;
using TaskmgrVideo.Logic;

namespace TaskmgrVideo.App;

/// <summary>
/// Low-level keyboard hook (WH_KEYBOARD_LL). The callback decides per key press
/// whether the player consumes it; returning true swallows the key so it never
/// reaches Task Manager. Auto-repeat key-down messages of a consumed key are
/// swallowed too but reported only once.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    private readonly Func<int, bool> _onKeyDown;
    private readonly LowLevelKeyboardProc _proc;
    private readonly HashSet<int> _down = new();
    private readonly HashSet<int> _swallowed = new();
    private IntPtr _hook;
    private bool _disposed;

    public KeyboardHook(Func<int, bool> onKeyDown)
    {
        _onKeyDown = onKeyDown;
        // The delegate must stay reachable for as long as the hook is installed.
        _proc = Callback;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, Win32.GetModuleHandle(null), 0);
        DebugLog.Write("keys", _hook == IntPtr.Zero ? "keyboard hook not installed" : "keyboard hook installed");
    }

    public bool IsInstalled => _hook != IntPtr.Zero;

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var message = wParam.ToInt32();
            if (message is WmKeyDown or WmSysKeyDown or WmKeyUp or WmSysKeyUp)
            {
                // KBDLLHOOKSTRUCT starts with the virtual-key code.
                var vk = Marshal.ReadInt32(lParam);
                var isDown = message is WmKeyDown or WmSysKeyDown;
                try
                {
                    if (isDown)
                    {
                        if (_down.Add(vk))
                        {
                            // First key-down (not auto-repeat).
                            if (_onKeyDown(vk))
                            {
                                _swallowed.Add(vk);
                                return (IntPtr)1;
                            }
                        }
                        else if (_swallowed.Contains(vk))
                        {
                            return (IntPtr)1;
                        }
                    }
                    else
                    {
                        _down.Remove(vk);
                        if (_swallowed.Remove(vk))
                        {
                            return (IntPtr)1;
                        }
                    }
                }
                catch (Exception)
                {
                    // A hook must never throw into the system.
                }
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookId, LowLevelKeyboardProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
}
