using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Magnet.Services;

public sealed class AppBarDock : IDisposable
{
    private const uint ABM_NEW = 0x00000000;
    private const uint ABM_REMOVE = 0x00000001;
    private const uint ABM_QUERYPOS = 0x00000002;
    private const uint ABM_SETPOS = 0x00000003;
    private const uint ABM_ACTIVATE = 0x00000006;
    private const uint ABM_WINDOWPOSCHANGED = 0x00000009;
    private const uint ABE_RIGHT = 2;
    private const int ABN_POSCHANGED = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOOWNERZORDER = 0x0200;

    private readonly Window _window;
    private HwndSource? _source;
    private IntPtr _handle;
    private uint _callbackMessage;
    private bool _isRegistered;
    private bool _isApplyingBounds;
    private double _restoreLeft;
    private double _restoreTop;
    private double _restoreWidth;
    private double _restoreHeight;
    private bool _hasRestoreBounds;

    public AppBarDock(Window window)
    {
        _window = window;
        _window.SizeChanged += (_, _) =>
        {
            if (IsDocked && !_isApplyingBounds)
            {
                Refresh();
            }
        };
        _window.DpiChanged += (_, _) =>
        {
            if (IsDocked)
            {
                Refresh();
            }
        };
        _window.LocationChanged += (_, _) =>
        {
            if (IsDocked && !_isApplyingBounds)
            {
                Refresh();
            }
        };
    }

    public bool IsDocked => _isRegistered;

    public void Attach()
    {
        if (_handle != IntPtr.Zero)
        {
            return;
        }

        _handle = new WindowInteropHelper(_window).Handle;
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        _source = HwndSource.FromHwnd(_handle);
        _callbackMessage = RegisterWindowMessage("MagnetAppBarPositionChanged");
        _source?.AddHook(WndProc);
    }

    public void Dock()
    {
        Attach();
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        if (!_isRegistered)
        {
            if (!_hasRestoreBounds)
            {
                _restoreLeft = _window.Left;
                _restoreTop = _window.Top;
                _restoreWidth = _window.Width;
                _restoreHeight = _window.Height;
                _hasRestoreBounds = true;
            }

            var data = CreateAppBarData();
            if (SHAppBarMessage(ABM_NEW, ref data) == UIntPtr.Zero)
            {
                return;
            }

            _isRegistered = true;
        }

        Refresh();
    }

    public void Refresh()
    {
        if (!_isRegistered || _handle == IntPtr.Zero || _window.Width <= 0)
        {
            return;
        }

        var monitor = MonitorFromWindow(_handle, MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new MONITORINFO
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFO>()
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(_window);
        var widthPixels = (int)Math.Round(Math.Max(_window.Width, _window.MinWidth) * dpi.DpiScaleX);
        var monitorWidth = monitorInfo.rcMonitor.Right - monitorInfo.rcMonitor.Left;
        widthPixels = Math.Clamp(widthPixels, 1, Math.Max(1, monitorWidth));

        var data = CreateAppBarData();
        data.rc = new RECT
        {
            Left = monitorInfo.rcMonitor.Right - widthPixels,
            Top = monitorInfo.rcMonitor.Top,
            Right = monitorInfo.rcMonitor.Right,
            Bottom = monitorInfo.rcMonitor.Bottom
        };

        SHAppBarMessage(ABM_QUERYPOS, ref data);
        data.rc.Left = data.rc.Right - widthPixels;
        SHAppBarMessage(ABM_SETPOS, ref data);
        SHAppBarMessage(ABM_ACTIVATE, ref data);
        SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref data);

        _isApplyingBounds = true;
        try
        {
            SetWindowPos(
                _handle,
                IntPtr.Zero,
                data.rc.Left,
                data.rc.Top,
                data.rc.Right - data.rc.Left,
                data.rc.Bottom - data.rc.Top,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
        finally
        {
            _isApplyingBounds = false;
        }
    }

    public void Suspend()
    {
        if (!_isRegistered)
        {
            return;
        }

        var data = CreateAppBarData();
        SHAppBarMessage(ABM_REMOVE, ref data);
        _isRegistered = false;
    }

    public void Undock()
    {
        if (!_isRegistered)
        {
            return;
        }

        Suspend();

        if (_hasRestoreBounds)
        {
            _isApplyingBounds = true;
            try
            {
                _window.Width = _restoreWidth;
                _window.Height = _restoreHeight;
                _window.Left = _restoreLeft;
                _window.Top = _restoreTop;
            }
            finally
            {
                _isApplyingBounds = false;
            }

            _hasRestoreBounds = false;
        }
    }

    public void Dispose()
    {
        Undock();
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    private APPBARDATA CreateAppBarData()
    {
        return new APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
            hWnd = _handle,
            uCallbackMessage = _callbackMessage,
            uEdge = ABE_RIGHT
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((uint)msg == _callbackMessage && wParam.ToInt32() == ABN_POSCHANGED)
        {
            _window.Dispatcher.BeginInvoke(() =>
            {
                if (IsDocked)
                {
                    Refresh();
                }
            });
        }

        return IntPtr.Zero;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
