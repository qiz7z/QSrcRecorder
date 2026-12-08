using System;
using System.IO;
using NAudio.Wave;

namespace ScreenRecorder.Audio;

/// <summary>
/// 录制系统声音（WASAPI 回放设备回环）到临时 WAV 文件。
/// 采样率 44100Hz、立体声、16-bit。
/// </summary>
public sealed class SystemAudioCapture : IDisposable
{
    private readonly string _tempFolder;
    private string _wavePath = "";
    private WasapiLoopbackCapture? _capture;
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

    public SystemAudioCapture(string tempFolder)
    {
        _tempFolder = tempFolder;
        Directory.CreateDirectory(tempFolder);
        _wavePath = Path.Combine(tempFolder, $"sysaudio_{DateTime.Now:yyyyMMdd_HHmmss_fff}.wav");
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_recording) return;

            _recording = true;
            // WASAPI 回环必须使用设备原生采样格式，不能手动指定 WaveFormat，
            // 否则捕获不到任何数据（WAV 文件几乎为空）。
            _capture = new WasapiLoopbackCapture();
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
            // 系统没声音可采时回环采集不产出数据。按真实时钟把这段静音补上，
            // 否则静音多久，后面的声音就比画面提前多久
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
        WasapiLoopbackCapture? capture;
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
