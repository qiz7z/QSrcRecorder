using System;

namespace ScreenRecorder.Audio;

/// <summary>音画对齐的小算法：算出每路音频相对画面 0 点的时间差，换成 ffmpeg 的输入选项。</summary>
public static class AudioSync
{
    /// <summary>不到 10ms 的差忽略，省得给 ffmpeg 加没必要的选项。</summary>
    public const double MinimumSeconds = 0.01;

    /// <summary>音频比画面 0 点早开始多少秒（负数 = 晚开始）。时间戳是 Stopwatch 的。</summary>
    public static double LeadSeconds(long audioStartTimestamp, long videoZeroTimestamp, long frequency)
    {
        if (audioStartTimestamp <= 0 || frequency <= 0)
            return 0;
        return (videoZeroTimestamp - audioStartTimestamp) / (double)frequency;
    }

    /// <summary>
    /// 换成放在对应 -i 前面的选项：早开始 → "-ss" 裁掉开头；晚开始 → "-itsoffset" 往后推（补静音）。
    /// </summary>
    public static (string Option, double Seconds) InputOption(double leadSeconds)
    {
        if (leadSeconds > MinimumSeconds)
            return ("-ss", leadSeconds);
        if (leadSeconds < -MinimumSeconds)
            return ("-itsoffset", -leadSeconds);
        return ("", 0);
    }
}
