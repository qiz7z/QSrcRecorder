using System;

namespace ScreenRecorder.Audio;

/// <summary>
/// 按真实时钟给录音补时间轴。
/// WASAPI 回环采集（系统声音）在系统没有声音可采时不产出任何数据，文件里不会留下这段静音——
/// 静音多久，声音就比画面提前多久。所以每次写入前对一下真实时钟，落后了就先补静音。
/// </summary>
public static class TimelinePadding
{
    /// <summary>落后超过这个值才补；正常采集的抖动和十几毫秒延迟不会触发。</summary>
    public const double ThresholdMs = 60;

    /// <summary>采集本身有延迟，补的时候留出的余量。</summary>
    public const double SlackMs = 20;

    /// <summary>单次补静音的上限，防止时间戳异常时写出离谱的文件。</summary>
    public const int MaxPadBytes = 256 * 1024 * 1024;

    /// <summary>
    /// 写入一段刚采到的数据之前，应先补多少字节静音（0 = 不用补）。
    /// </summary>
    /// <param name="startTimestamp">开始采集时的 Stopwatch 时间戳。</param>
    /// <param name="nowTimestamp">现在的 Stopwatch 时间戳。</param>
    /// <param name="writtenBytes">已经写进文件的字节数。</param>
    /// <param name="incomingBytes">这段数据的字节数。</param>
    public static int PadBytes(long startTimestamp, long nowTimestamp, long frequency,
        long writtenBytes, int incomingBytes, int averageBytesPerSecond, int blockAlign)
    {
        if (averageBytesPerSecond <= 0 || blockAlign <= 0 || frequency <= 0)
            return 0;
        double elapsedSeconds = Math.Max(0, nowTimestamp - startTimestamp) / (double)frequency;
        return PadBytes(elapsedSeconds,
            writtenBytes / (double)averageBytesPerSecond,
            incomingBytes / (double)averageBytesPerSecond,
            averageBytesPerSecond, blockAlign);
    }

    /// <inheritdoc cref="PadBytes(long, long, long, long, int, int, int)"/>
    public static int PadBytes(double elapsedSeconds, double writtenSeconds, double incomingSeconds,
        int averageBytesPerSecond, int blockAlign)
    {
        if (averageBytesPerSecond <= 0 || blockAlign <= 0)
            return 0;
        double behindMs = (elapsedSeconds - writtenSeconds - incomingSeconds) * 1000.0;
        if (behindMs <= ThresholdMs)
            return 0;
        double padSeconds = (behindMs - SlackMs) / 1000.0;
        long bytes = (long)Math.Round(padSeconds * averageBytesPerSecond / blockAlign) * blockAlign;
        if (bytes <= 0)
            return 0;
        return (int)Math.Min(bytes, MaxPadBytes);
    }
}
