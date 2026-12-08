using System;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ScreenRecorder.Audio;

/// <summary>
/// 录制麦克风 PCM 音频到临时 WAV 文件。
///
/// 用 WasapiCapture（而非 WaveInEvent）：实测本机 Realtek“麦克风阵列”在 WinMM
/// 立体声模式下输入电平几乎为 0（人声录不上），WASAPI 用设备原生格式可录到满电平。
/// </summary>
public sealed class AudioCapture : IDisposable
{
    private readonly string _tempFolder;
    private string _wavePath = "";
    private WasapiCapture? _capture;
    private WaveFileWriter? _writer;
    private readonly object _lock = new();
    private volatile bool _recording;
    private long _startTimestamp;
    private readonly ActiveTimelineClock _timelineClock = new();
    private static readonly byte[] Silence = new byte[38400];

    public string WavePath => _wavePath;
    public int SampleRate => 44100;
    public int Channels => 2;

    /// <summary>开始采集那一刻的 Stopwatch 时间戳；音频文件的 0 点对它应，合成时用它和画面对齐。</summary>
    public long StartTimestamp => _startTimestamp;

    public AudioCapture(string tempFolder)
    {
        _tempFolder = tempFolder;
        Directory.CreateDirectory(tempFolder);
        _wavePath = Path.Combine(tempFolder, $"audio_{DateTime.Now:yyyyMMdd_HHmmss_fff}.wav");
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_recording) return;

            _recording = true;
            // WASAPI 默认捕获设备（Realtek 麦克风阵列），使用设备原生格式
            _capture = new WasapiCapture();
            _capture.DataAvailable += OnDataAvailable;
            _startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _timelineClock.Reset();
            _writer = new WaveFileWriter(_wavePath, _capture.WaveFormat);
            _capture.StartRecording();
        }
    }

    private void OnDataAvailable(object sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (!_recording || _paused || _writer == null) return;
            // 设备偶尔停摆会少给数据：按真实时钟把缺的时间用静音填上，音画才不会越录越偏
            var format = _writer.WaveFormat;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            int pad = TimelinePadding.PadBytes(_startTimestamp, _timelineClock.EffectiveTimestamp(now),
                System.Diagnostics.Stopwatch.Frequency, _writer.Length, e.BytesRecorded,
                format.AverageBytesPerSecond, format.BlockAlign);
            if (pad > 0)
                WriteSilence(pad);
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
        }
    }

    private bool _paused;

    public void Pause()
    {
        lock (_lock)
        {
            if (!_recording || _paused) return;
            _paused = true;
            _timelineClock.Pause(System.Diagnostics.Stopwatch.GetTimestamp());
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (!_recording || !_paused) return;
            _timelineClock.Resume(System.Diagnostics.Stopwatch.GetTimestamp());
            _paused = false;
        }
    }

    private void WriteSilence(int bytes)
    {
        while (bytes > 0)
        {
            int n = Math.Min(bytes, Silence.Length);
            _writer!.Write(Silence, 0, n);
            bytes -= n;
        }
    }

    public void Stop()
    {
        WasapiCapture? capture;
        WaveFileWriter? writer;
        lock (_lock)
        {
            _recording = false;
            _paused = false;
            capture = _capture;
            writer = _writer;
            _capture = null;
            _writer = null;
        }

        // 不要持有 _lock 调用 StopRecording：设备停止时可能等待 DataAvailable 回调返回，
        // 而回调本身也需要这把锁。
        if (capture != null)
        {
            try { capture.DataAvailable -= OnDataAvailable; } catch { }
            try { capture.StopRecording(); } catch { }
            try { capture.Dispose(); } catch { }
        }
        try { writer?.Dispose(); } catch { }
    }

    public void Dispose() => Stop();
}
