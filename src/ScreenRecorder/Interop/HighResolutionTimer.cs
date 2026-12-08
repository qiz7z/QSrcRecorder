using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ScreenRecorder.Interop;

/// <summary>
/// 高精度等待。Windows 默认定时精度约 15.6ms，Thread.Sleep / Task.Delay 都会被量化到它的整数倍
/// （要求等 16ms 实际要等 31ms）。这里改用系统的高精度可等待定时器，帧节奏和轮询间隔才准。
/// 旧系统（Win10 1803 之前）创建不出来时退回 Thread.Sleep + 短空转。
/// </summary>
internal sealed class HighResolutionTimer : IDisposable
{
    private IntPtr _handle;

    public bool IsHighResolution => _handle != IntPtr.Zero;

    public HighResolutionTimer()
    {
        const uint CREATE_WAITABLE_TIMER_MANUAL_RESET = 0x00000001;
        const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        const uint TIMER_ALL_ACCESS = 0x1F0003;
        // 手动复位：到点后一直保持 signaled，中途被提前唤醒也能立刻再等回去
        _handle = Win32Native.CreateWaitableTimerEx(
            IntPtr.Zero, IntPtr.Zero, CREATE_WAITABLE_TIMER_MANUAL_RESET | CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (_handle == IntPtr.Zero)
            _handle = Win32Native.CreateWaitableTimerEx(IntPtr.Zero, IntPtr.Zero, CREATE_WAITABLE_TIMER_MANUAL_RESET, TIMER_ALL_ACCESS);
    }

    /// <summary>等到 Stopwatch 时间戳 <paramref name="timestamp"/>（相对等待，不受系统时间调整影响）。</summary>
    public void WaitUntil(long timestamp)
    {
        long remaining = timestamp - Stopwatch.GetTimestamp();
        if (remaining <= 0)
            return;

        if (_handle == IntPtr.Zero)
        {
            int ms = (int)(remaining * 1000 / Stopwatch.Frequency);
            if (ms > 1)
                Thread.Sleep(ms - 1);
            while (Stopwatch.GetTimestamp() < timestamp)
                Thread.SpinWait(64);
            return;
        }

        // 负数表示相对时间，单位 100ns；多减 1 个单位，宁可晚 0.1 微秒也别提前醒
        long due = -(remaining * 10_000_000 / Stopwatch.Frequency) - 1;
        if (!Win32Native.SetWaitableTimer(_handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            Thread.Sleep(1);
            return;
        }
        // SetWaitableTimer 会先把定时器复位成无信号，到点后一直保持有信号；
        // 循环只是为了兜底：万一被提前唤醒（时间戳还没到），再等回去即可。
        while (Stopwatch.GetTimestamp() < timestamp)
            Win32Native.WaitForSingleObject(_handle, 250);
    }

    /// <summary>等待指定毫秒数（高精度）。</summary>
    public void WaitMs(double milliseconds)
        => WaitUntil(Stopwatch.GetTimestamp() + (long)(milliseconds * Stopwatch.Frequency / 1000.0));

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            Win32Native.CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
