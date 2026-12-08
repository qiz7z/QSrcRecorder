namespace ScreenRecorder.Audio;

/// <summary>把暂停期间的真实时间从录音时间轴中扣除。</summary>
internal sealed class ActiveTimelineClock
{
    private long _pauseStartedAt;
    private long _pausedTicks;

    public void Reset()
    {
        _pauseStartedAt = 0;
        _pausedTicks = 0;
    }

    public void Pause(long timestamp)
    {
        if (_pauseStartedAt == 0)
            _pauseStartedAt = timestamp;
    }

    public void Resume(long timestamp)
    {
        if (_pauseStartedAt == 0)
            return;

        _pausedTicks += Math.Max(0, timestamp - _pauseStartedAt);
        _pauseStartedAt = 0;
    }

    public long EffectiveTimestamp(long timestamp)
    {
        long paused = _pausedTicks;
        if (_pauseStartedAt != 0)
            paused += Math.Max(0, timestamp - _pauseStartedAt);
        return timestamp - paused;
    }
}
