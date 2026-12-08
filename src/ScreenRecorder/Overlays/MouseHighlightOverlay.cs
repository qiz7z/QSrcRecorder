using System;
using System.Runtime.InteropServices;
using System.Threading;
using ScreenRecorder.Interop;

namespace ScreenRecorder.Overlays;

/// <summary>
/// 鼠标跟随圆。独立线程上的小块分层窗口，圆只画一次，之后只移动窗口位置。
/// 不占用界面线程，也不铺全屏透明层。
/// </summary>
public sealed class MouseHighlightOverlay : IDisposable
{
    private const string ClassName = "QSrcSpot";
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int SwShowNoActivate = 4;
    private const uint PmRemove = 1;

    private static readonly Win32Native.WndProc WndProcKeepAlive = static (h, m, w, l) =>
        Win32Native.DefWindowProc(h, m, w, l);
    private static bool _classRegistered;

    private readonly object _life = new();
    private Thread? _thread;
    private volatile bool _stop;
    private byte _r = 0xDC, _g = 0x26, _b = 0x26;
    private IntPtr _dpiMonitor;   // 上次查过 DPI 的显示器：跨屏才重新查
    private int _dpiRadius;

    public void SetColor(string hex)
    {
        var (b, g, r) = ClickHighlightEngine.ParseColor(hex);
        _b = b;
        _g = g;
        _r = r;
    }

    public void Show()
    {
        lock (_life)
        {
            if (_thread != null)
                return;
            _stop = false;
            _dpiMonitor = IntPtr.Zero;
            _thread = new Thread(WindowThread)
            {
                IsBackground = true,
                Name = "mouse-spot",
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
        }
    }

    public void Close() => Dispose();

    public void Dispose()
    {
        Thread? thread;
        lock (_life)
        {
            _stop = true;
            thread = _thread;
            _thread = null;
        }
        if (thread != null && thread.IsAlive)
            thread.Join(800);
    }

    private void WindowThread()
    {
        EnsureClass();
        using var timer = new HighResolutionTimer();
        if (!Win32Native.GetCursorPos(out var start))
            start = new Win32Native.POINT();
        _dpiMonitor = Win32Native.MonitorFromPoint(start, Win32Native.MONITOR_DEFAULTTONEAREST);
        _dpiRadius = RadiusForMonitor(_dpiMonitor);

        int radius = _dpiRadius;
        int side = radius * 2;

        IntPtr hwnd = Win32Native.CreateWindowEx(
            WsExLayered | WsExTransparent | WsExTopmost | WsExToolWindow | WsExNoActivate,
            ClassName, null, WsPopup,
            start.X - radius, start.Y - radius, side, side,
            IntPtr.Zero, IntPtr.Zero, Win32Native.GetModuleHandle(IntPtr.Zero), IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            return;

        try
        {
            Paint(hwnd, radius);
            _ = Win32Native.ShowWindow(hwnd, SwShowNoActivate);

            int lastX = int.MinValue, lastY = int.MinValue;
            while (!_stop)
            {
                while (Win32Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, PmRemove))
                {
                    _ = Win32Native.TranslateMessage(ref msg);
                    _ = Win32Native.DispatchMessage(ref msg);
                }

                if (!Win32Native.GetCursorPos(out var pt))
                {
                    timer.WaitMs(8);
                    continue;
                }

                // 跟着鼠标换显示器时缩放会变：只在换屏时重新查一次 DPI
                IntPtr monitor = Win32Native.MonitorFromPoint(pt, Win32Native.MONITOR_DEFAULTTONEAREST);
                if (monitor != _dpiMonitor)
                {
                    _dpiMonitor = monitor;
                    _dpiRadius = RadiusForMonitor(monitor);
                }
                if (_dpiRadius != radius)
                {
                    radius = _dpiRadius;
                    side = radius * 2;
                    Paint(hwnd, radius);
                    _ = Win32Native.SetWindowPos(
                        hwnd, IntPtr.Zero, pt.X - radius, pt.Y - radius, side, side,
                        Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOZORDER);
                    lastX = pt.X;
                    lastY = pt.Y;
                }
                else if (pt.X != lastX || pt.Y != lastY)
                {
                    lastX = pt.X;
                    lastY = pt.Y;
                    _ = Win32Native.SetWindowPos(
                        hwnd, IntPtr.Zero, pt.X - radius, pt.Y - radius, 0, 0,
                        Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOZORDER);
                }

                // 高精度等 4ms：圆跟得紧。普通 Sleep 会被系统定时精度（约 15.6ms）拖慢
                timer.WaitMs(4);
            }
        }
        finally
        {
            _ = Win32Native.DestroyWindow(hwnd);
        }
    }

    private static int RadiusForMonitor(IntPtr monitor)
    {
        uint dpi = 96;
        if (monitor != IntPtr.Zero
            && Win32Native.GetDpiForMonitor(monitor, Win32Native.MDT_EFFECTIVE_DPI, out uint x, out _) == 0
            && x >= 96)
            dpi = x;
        return Math.Max(8, (int)Math.Round(30.0 * dpi / 96.0));
    }

    private void Paint(IntPtr hwnd, int radius)
    {
        int side = radius * 2;
        var header = new Win32Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
            biWidth = side,
            biHeight = -side,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
        };

        IntPtr screen = Win32Native.GetDC(IntPtr.Zero);
        IntPtr mem = Win32Native.CreateCompatibleDC(screen);
        IntPtr dib = Win32Native.CreateDIBSection(screen, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (dib != IntPtr.Zero)
                _ = Win32Native.DeleteObject(dib);
            _ = Win32Native.DeleteDC(mem);
            _ = Win32Native.ReleaseDC(IntPtr.Zero, screen);
            return;
        }

        byte br = _b, bg = _g, rr = _r;
        unsafe
        {
            byte* p = (byte*)bits;
            double cx = (side - 1) / 2.0;
            double outer = side / 2.0 - 0.5;
            double edge = Math.Max(1.5, outer * 0.08);
            for (int y = 0; y < side; y++)
            {
                for (int x = 0; x < side; x++)
                {
                    double dx = x - cx, dy = y - cx;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    byte* dst = p + (y * side + x) * 4;
                    if (dist > outer)
                    {
                        dst[0] = dst[1] = dst[2] = dst[3] = 0;
                        continue;
                    }
                    byte a = (byte)(dist >= outer - edge ? 230 : 110);
                    dst[0] = (byte)(br * a / 255);
                    dst[1] = (byte)(bg * a / 255);
                    dst[2] = (byte)(rr * a / 255);
                    dst[3] = a;
                }
            }
        }

        IntPtr old = Win32Native.SelectObject(mem, dib);
        var size = new Win32Native.SIZE { cx = side, cy = side };
        var srcPt = new Win32Native.POINT();
        var blend = new Win32Native.BLENDFUNCTION
        {
            BlendOp = Win32Native.AC_SRC_OVER,
            SourceConstantAlpha = 255,
            AlphaFormat = Win32Native.AC_SRC_ALPHA,
        };
        _ = Win32Native.UpdateLayeredWindowNoMove(hwnd, screen, IntPtr.Zero, ref size, mem, ref srcPt, 0, ref blend, Win32Native.ULW_ALPHA);
        _ = Win32Native.SelectObject(mem, old);
        _ = Win32Native.DeleteObject(dib);
        _ = Win32Native.DeleteDC(mem);
        _ = Win32Native.ReleaseDC(IntPtr.Zero, screen);
    }

    private static void EnsureClass()
    {
        if (_classRegistered)
            return;
        var wc = new Win32Native.WNDCLASS
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcKeepAlive),
            hInstance = Win32Native.GetModuleHandle(IntPtr.Zero),
            lpszClassName = ClassName,
        };
        _classRegistered = Win32Native.RegisterClass(ref wc) != 0 || Marshal.GetLastWin32Error() == 1410;
    }
}
