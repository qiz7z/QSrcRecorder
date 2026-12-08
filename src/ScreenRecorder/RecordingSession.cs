using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using ScreenRecorder.Audio;
using ScreenRecorder.Capture;
using ScreenRecorder.Encoding;
using ScreenRecorder.Interop;

namespace ScreenRecorder;

public enum RecordMode
{
    FullScreen,
    Region,
    Window,
}

public sealed record RecordingOptions
{
    public RecordMode Mode { get; init; } = RecordMode.FullScreen;
    /// <summary>全屏 / 区域模式：目标显示器句柄。</summary>
    public IntPtr MonitorHandle { get; init; }
    /// <summary>窗口模式：目标窗口句柄。</summary>
    public IntPtr WindowHandle { get; init; }
    /// <summary>区域模式：裁剪矩形，显示器相对物理坐标（Region 专用）。</summary>
    public Rectangle? Region { get; init; }
    public int Fps { get; init; } = 30;
    public QualityPreset Quality { get; init; } = QualityPreset.Medium;
    /// <summary>输出分辨率相对源的比例（0.5 = 一半大小，GPU 侧缩放，显著降低开销）。</summary>
    public double Scale { get; init; } = 1.0;
    public EncoderKind Encoder { get; init; } = EncoderKind.Auto;
    public string OutputFolder { get; init; } = "";
    /// <summary>同时录制麦克风声音。</summary>
    public bool RecordAudio { get; init; } = false;
    /// <summary>同时录制系统声音（WASAPI 回环）。</summary>
    public bool RecordSystemAudio { get; init; } = false;
    /// <summary>麦克风音量倍率（0.1 ~ 5.0，默认 1.0）。</summary>
    public double MicVolume { get; init; } = 1.0;
    /// <summary>系统声音音量倍率（0.1 ~ 5.0，默认 1.0）。</summary>
    public double SysVolume { get; init; } = 1.0;
    /// <summary>麦克风降噪门。</summary>
    public bool MicNoiseGate { get; init; } = false;
    /// <summary>系统声音低音增强（-5 ~ +5 dB，默认 0）。</summary>
    public int SysBass { get; init; } = 0;
    /// <summary>系统声音高音增强（-5 ~ +5 dB，默认 0）。</summary>
    public int SysTreble { get; init; } = 0;
    /// <summary>成片角落叠摄像头人像（画中画）。</summary>
    public bool WebcamEnabled { get; init; } = false;
    /// <summary>摄像头设备 Id（空=默认第一台）。</summary>
    public string WebcamDeviceId { get; init; } = "";
    /// <summary>画中画角落：TopLeft/TopRight/BottomLeft/BottomRight。</summary>
    public string WebcamCorner { get; init; } = "BottomRight";
    /// <summary>画中画大小档：0 小 / 1 中 / 2 大。</summary>
    public int WebcamSizeIndex { get; init; } = 1;
    /// <summary>摄像头画面水平镜像（自拍观感，默认开）。</summary>
    public bool WebcamMirror { get; init; } = true;
    /// <summary>画中画自定义位置（相对输出帧的宽高比）。</summary>
    public bool WebcamCustomPosition { get; init; } = false;
    /// <summary>画中画左上角 X 相对输出帧宽的比例（0~1）。</summary>
    public double WebcamPosX { get; init; } = 0.75;
    /// <summary>画中画左上角 Y 相对输出帧高的比例（0~1）。</summary>
    public double WebcamPosY { get; init; } = 0.75;
    /// <summary>画中画宽度相对输出帧宽的比例（0~1）。</summary>
    public double WebcamSizeW { get; init; } = 0.22;
    /// <summary>画中画高度相对输出帧高的比例（0~1）。</summary>
    public double WebcamSizeH { get; init; } = 0.16;
}

public sealed class RecordingResult
{
    public string OutputPath = "";
    public long FrameCount;
    public TimeSpan Duration;
    public string? StopReason;
    public string? Error;
    public bool Success;
    /// <summary>本次实际使用的编码器（Auto 解析后的结果）。</summary>
    public EncoderKind EncoderUsed;
    /// <summary>诊断：采集（回读）累计耗时。</summary>
    public double CaptureMs;
    /// <summary>诊断：写入 ffmpeg 管道累计耗时。</summary>
    public double WriteMs;
    /// <summary>诊断：编码端跟不上时丢弃的帧数。</summary>
    public long DroppedFrames;
    /// <summary>音频合成警告（非致命，视频仍成功）。</summary>
    public string? AudioWarning;
    /// <summary>摄像头/画中画警告（非致命）。</summary>
    public string? WebcamWarning;

    /// <summary>录制刚起步就因编码器失败（典型：双显卡机器上 NVENC 间歇不可用），适合自动降级重录。
    /// 帧数上限放宽到 12.5 秒（300 帧），覆盖编码中途失败的场景。</summary>
    public bool IsEarlyEncoderFailure =>
        !Success && Error != null && EncoderUsed != EncoderKind.SoftwareX264 && FrameCount <= 300;
}

public static class RegionMath
{
    /// <summary>把用户框选的矩形约束到画面内并取偶数尺寸（yuv420p 要求）。过小的输入直接抛异常。</summary>
    public static Rectangle PrepareCrop(Rectangle region, int fullWidth, int fullHeight)
    {
        if (region.Width < 2 || region.Height < 2)
            throw new InvalidOperationException("所选录制区域太小，请重新框选。");
        int x = Math.Clamp(region.X, 0, Math.Max(0, fullWidth - 2));
        int y = Math.Clamp(region.Y, 0, Math.Max(0, fullHeight - 2));
        int w = Math.Clamp(region.Width, 2, fullWidth - x);
        int h = Math.Clamp(region.Height, 2, fullHeight - y);
        w -= w % 2;
        h -= h % 2;
        if (w < 2 || h < 2)
            throw new InvalidOperationException("所选录制区域太小，请重新框选。");
        return new Rectangle(x, y, w, h);
    }
}

public static class OutputFile
{
    public static string DefaultFolder()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "QSrcRecorder");

    public static string BuildPath(string folder)
    {
        Directory.CreateDirectory(folder);
        return Path.Combine(folder,
            $"屏幕录制_{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_{Guid.NewGuid():N}.mp4");
    }
}

/// <summary>
/// 独立写线程 + 有界缓冲池：把“采集节奏”与“管道写入速度”解耦。
/// 队列满了让采集线程等一等（背压），而不是丢帧：丢掉的帧会让画面的时间轴比声音短，
/// 越录越不同步。ffmpeg 刚启动、还没开始读输入的那一小段时间也靠它自然过渡。
/// </summary>
internal sealed class FrameWriterQueue : IDisposable
{
    private const int MaxQueued = 3;
    private const int MaxPooled = 8;

    private readonly Action<byte[], int, int> _write;
    private readonly Queue<(byte[] Buf, int Len)> _queue = new();
    private readonly List<byte[]> _pool = new();
    private readonly object _gate = new();
    private readonly Thread _thread;
    private bool _completed;
    private bool _aborted; // 会话要收场了：别再等队列腾位置
    private bool _disposed;

    public long DroppedFrames { get; private set; }
    public double WriteMs { get; private set; }

    /// <summary>写线程遇到的致命错误（编码器退出等）。设置后采集循环应尽快停止。</summary>
    public volatile string? WriteError;

    /// <param name="write">把一块缓冲写出去（通常是 ffmpeg 管道）。抛异常视为致命错误。</param>
    public FrameWriterQueue(Action<byte[], int, int> write)
    {
        _write = write;
        _thread = new Thread(Consume) { IsBackground = true, Name = "sr-frame-writer" };
    }

    public void Start() => _thread.Start();

    /// <summary>整帧入队（复制到池化缓冲）。队列满时等写线程腾出位置。
    /// 返回 false 表示写线程已出错或会话正在收场，这一帧没有被排进去。</summary>
    public bool EnqueueFull(byte[] frame)
    {
        byte[] buf = Rent(frame.Length);
        Buffer.BlockCopy(frame, 0, buf, 0, frame.Length);
        if (Enqueue(buf, frame.Length))
            return true;
        Return(buf);
        return false;
    }

    /// <summary>借出一块和输出帧一样大的缓冲，调用方填完后用 <see cref="CommitFrame"/> 入队。</summary>
    public byte[] RentFrame(int length) => Rent(length);

    /// <summary>把已填好的缓冲入队。队列已关闭时归还缓冲，返回 false。</summary>
    public bool CommitFrame(byte[] buf)
    {
        if (Enqueue(buf, buf.Length))
            return true;
        Return(buf);
        return false;
    }

    /// <summary>裁剪帧入队：把区域内的行复制到池化缓冲后排队。返回 false 表示没有排进去。</summary>
    public bool EnqueueCropped(byte[] frame, int cropX, int cropY, int cropW, int cropH, int fullWidth)
    {
        int rowBytes = cropW * 4;
        byte[] buf = Rent(rowBytes * cropH);
        int srcPitch = fullWidth * 4;
        for (int y = 0; y < cropH; y++)
            Buffer.BlockCopy(frame, (cropY + y) * srcPitch + cropX * 4, buf, y * rowBytes, rowBytes);
        if (Enqueue(buf, buf.Length))
            return true;
        Return(buf);
        return false;
    }

    /// <summary>会话要收场：唤醒正等着队列腾位置的采集线程。</summary>
    public void Abort()
    {
        lock (_gate)
        {
            _aborted = true;
            Monitor.PulseAll(_gate);
        }
    }

    private byte[] Rent(int length)
    {
        lock (_gate)
        {
            for (int i = 0; i < _pool.Count; i++)
            {
                if (_pool[i].Length == length)
                {
                    byte[] buf = _pool[i];
                    _pool.RemoveAt(i);
                    return buf;
                }
            }
        }
        return new byte[length];
    }

    private void Return(byte[] buf)
    {
        lock (_gate)
        {
            if (_pool.Count < MaxPooled)
                _pool.Add(buf);
        }
    }

    private bool Enqueue(byte[] buf, int len)
    {
        lock (_gate)
        {
            while (_queue.Count >= MaxQueued && !_completed && !_aborted)
                Monitor.Wait(_gate, 250);
            if (_completed || _aborted)
                return false;
            _queue.Enqueue((buf, len));
            Monitor.Pulse(_gate);
            return true;
        }
    }

    private void Consume()
    {
        while (true)
        {
            byte[] buf;
            int len;
            lock (_gate)
            {
                while (_queue.Count == 0 && !_completed)
                    Monitor.Wait(_gate);
                if (_queue.Count == 0 && _completed)
                    return;
                (buf, len) = _queue.Dequeue();
                Monitor.Pulse(_gate); // 腾出了位置，通知可能在等的采集线程
            }
            try
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                _write(buf, 0, len);
                WriteMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0
                    / System.Diagnostics.Stopwatch.Frequency;
            }
            catch (Exception ex)
            {
                // ffmpeg 退出/管道断裂：记录错误并唤醒所有等待方，让会话体面收场
                WriteError = ex.Message;
                lock (_gate)
                {
                    _completed = true;
                    while (_queue.Count > 0)
                    {
                        var (old, _) = _queue.Dequeue();
                        Return(old);
                    }
                    Monitor.PulseAll(_gate);
                }
                return;
            }
            finally
            {
                Return(buf);
            }
        }
    }

    /// <summary>停止：排空队列后结束线程。</summary>
    public void Complete(int joinMs = 30000)
    {
        lock (_gate)
        {
            _completed = true;
            Monitor.Pulse(_gate);
        }
        _thread.Join(joinMs);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Complete(3000);
    }
}

/// <summary>
/// 一次录制会话：启动 WGC 采集与 ffmpeg 编码，在独立线程以恒定帧率推帧。
/// 暂停 = 停止推帧（暂停的时间不会出现在成片中）。
/// 停止：界面线程只调 <see cref="RequestStop"/>，等编码、合成音频这些收尾都在采集线程上做，
/// 做完触发 <see cref="Completed"/>。
/// </summary>
public sealed class RecordingSession : IDisposable
{
    /// <summary>起步阶段入队被卡超过这么久（毫秒），就认定 ffmpeg 还没开始读输入。</summary>
    private const double StartupBlockMs = 8;

    /// <summary>起步阶段的最长时间（毫秒）：过了这个点再被卡，按“编码跟不上”处理。</summary>
    private const int StartupWindowMs = 2000;

    private readonly RecordingOptions _opts;
    private readonly string _ffmpegPath;
    private readonly Overlays.ClickHighlightEngine? _clickEngine;
    private readonly string _clickColorHex;
    private readonly WebcamCapture? _sharedWebcam; // 由调用方提供，overlay 可复用预览
    private D3DContext? _d3d;
    private WgcCapture? _capture;
    private FfmpegVideoEncoder? _encoder;
    private FrameWriterQueue? _writer;
    private Thread? _loop;
    private volatile bool _stop;
    private volatile bool _finalizing;
    private volatile bool _paused;
    private long _framesWritten;
    private int _fullWidth;
    private int _fullHeight;
    private Rectangle _crop;
    private bool _cropped;
    private string _outputPath = "";
    private string? _stopReason;
    private string? _error;
    private double _captureMs;
    private EncoderKind _encoderUsed;
    private AudioCapture? _audioCapture;
    private string? _audioWavePath;
    private long _audioStart;         // 麦克风开始采集的时刻（Stopwatch）
    private SystemAudioCapture? _systemAudioCapture;
    private string? _systemAudioWavePath;
    private long _systemAudioStart;   // 系统声音开始采集的时刻（Stopwatch）
    private string? _tempMuxPath;
    private string? _audioMuxWarning;
    private string? _audioDeviceWarning;
    private string? _webcamWarning;
    private WebcamCapture? _webcam;
    private byte[] _webcamFrameBuffer = Array.Empty<byte>();
    private bool _ownsWebcam; // 仅内部创建的摄像头才需要 dispose
    private Rectangle _monitorRect;
    private readonly bool _mouseHighlight;
    private readonly int _cursorRadiusPx;
    private readonly byte _clickB, _clickG, _clickR;
    private long _videoZero;         // 画面时间轴 0 点对应的实时时刻（Stopwatch），音画对齐的基准

    public event Action<RecordingResult>? Completed;

    public bool IsRecording { get; private set; }
    /// <summary>已请求停止，正在等编码、合成音频；此时画面已经不再采集。</summary>
    public bool IsFinalizing => _finalizing;
    public bool IsPaused => _paused;
    public string OutputPath => _outputPath;
    public TimeSpan RecordedDuration => TimeSpan.FromSeconds(_framesWritten / (double)_opts.Fps);
    /// <summary>诊断：画面时间轴 0 点的 Stopwatch 时间戳。</summary>
    public long VideoZeroTimestamp => _videoZero;

    public RecordingSession(RecordingOptions opts, string ffmpegPath,
        Overlays.ClickHighlightEngine? clickEngine = null,
        string clickColorHex = "#DC2626",
        bool mouseHighlight = false,
        WebcamCapture? sharedWebcam = null)
    {
        _opts = opts;
        _ffmpegPath = ffmpegPath;
        _clickEngine = clickEngine;
        _clickColorHex = clickColorHex;
        _sharedWebcam = sharedWebcam;
        (_clickB, _clickG, _clickR) = Overlays.ClickHighlightEngine.ParseColor(clickColorHex);
        _mouseHighlight = mouseHighlight;
        _cursorRadiusPx = CursorRadiusPx(opts);
    }

    /// <summary>跟随圆在画面上的半径（物理像素）。窗口录制时覆盖层不会被采集进去，按这个半径画进帧里。</summary>
    private static int CursorRadiusPx(RecordingOptions opts)
    {
        uint dpi = 96;
        if (opts.Mode == RecordMode.Window && opts.WindowHandle != IntPtr.Zero)
            dpi = Interop.Win32Native.GetDpiForWindow(opts.WindowHandle);
        if (dpi < 96)
            dpi = 96;
        return Math.Max(8, (int)Math.Round(30.0 * dpi / 96.0));
    }

    public void Start()
    {
        string folder = string.IsNullOrWhiteSpace(_opts.OutputFolder) ? OutputFile.DefaultFolder() : _opts.OutputFolder;
        _outputPath = OutputFile.BuildPath(folder);

        _d3d = new D3DContext();
        try
        {
            _capture = new WgcCapture(_d3d);
            _capture.SourceClosed += RequestStop;

            var size = _opts.Mode == RecordMode.Window
                ? _capture.StartForWindow(_opts.WindowHandle, _opts.Scale)
                : _capture.StartForMonitor(_opts.MonitorHandle, _opts.Scale);
            _fullWidth = size.Width;
            _fullHeight = size.Height;

            _cropped = _opts.Mode == RecordMode.Region && _opts.Region.HasValue;
            if (_cropped)
            {
                // 区域坐标是源像素，换算到（可能已缩放的）帧池坐标
                var region = _opts.Region!.Value;
                var scaled = new Rectangle(
                    (int)(region.X * _opts.Scale), (int)(region.Y * _opts.Scale),
                    (int)(region.Width * _opts.Scale), (int)(region.Height * _opts.Scale));
                _crop = RegionMath.PrepareCrop(scaled, size.Width, size.Height);
            }

            // 点击坐标换算用的监视器矩形（窗口模式用客户区原点，ScreenToClient 处理）
            if (_opts.Mode == RecordMode.Window)
                _monitorRect = Rectangle.Empty;
            else
                _monitorRect = Interop.Win32Native.MonitorRect(_opts.MonitorHandle);

            // 等第一帧，确认画面可用
            var sw = Stopwatch.StartNew();
            while (!_capture.TryReadFrame())
            {
                if (sw.ElapsedMilliseconds > 3000)
                    throw new InvalidOperationException("无法获取屏幕画面（可能显示器不支持捕获）。");
                Thread.Sleep(10);
            }

            if (_opts.WebcamEnabled)
            {
                if (_sharedWebcam != null)
                    _webcam = _sharedWebcam;
                else
                {
                    _webcam = new WebcamCapture();
                    try { _webcam.Start(string.IsNullOrWhiteSpace(_opts.WebcamDeviceId) ? null : _opts.WebcamDeviceId); }
                    catch (Exception ex)
                    {
                        _webcamWarning = "摄像头不可用，已跳过人像画中画：" + ex.Message;
                        try { _webcam?.Dispose(); } catch { }
                        _webcam = null;
                    }
                }
                // 若外部已提供共享实例，不释放（overlay 还在用）
                if (_sharedWebcam == null)
                    _ownsWebcam = true;
            }

            int outW = _cropped ? _crop.Width : size.Width;
            int outH = _cropped ? _crop.Height : size.Height;

            var kind = _opts.Encoder == EncoderKind.Auto
                ? HardwareEncoderDetector.Detect(_ffmpegPath)
                : _opts.Encoder;
            _encoderUsed = kind;
            var settings = new EncoderSettings(
                kind,
                _opts.Fps,
                _opts.Quality,
                outW,
                outH);

            // ffmpeg 拉起后不干等它初始化：先去起音频设备，这一两百毫秒正好重叠
            _encoder = CreateEncoderWithFallback(settings);
            StartAudio();
            if (_encoder.HasExited && _encoderUsed != EncoderKind.SoftwareX264)
            {
                // 起音频的这段时间里 ffmpeg 也可能初始化失败：再接一次，仍然无缝换成软件编码
                _encoder.Dispose();
                _encoderUsed = EncoderKind.SoftwareX264;
                _encoder = CreateEncoder(settings with { Encoder = EncoderKind.SoftwareX264 });
            }

            _writer = new FrameWriterQueue(_encoder.Write);
            _writer.Start();

            IsRecording = true;
            _loop = new Thread(Loop) { IsBackground = true, Name = "sr-capture-loop" };
            _loop.Start();
        }
        catch
        {
            // 共享摄像头由调用方持有（预览窗口还要用，失败时也由调用方释放）
            ReleaseOwnedWebcam();
            StopAudio();
            _writer?.Dispose();
            _writer = null;
            _capture?.Dispose();
            _capture = null;
            _encoder?.Dispose();
            _encoder = null;
            _d3d.Dispose();
            _d3d = null!;
            throw;
        }
    }

    /// <summary>
    /// 起编码器。硬件编码器起不来（进程拉不起、或启动即退出）时自动回退软件编码，
    /// 对调用方完全透明。
    /// </summary>
    private FfmpegVideoEncoder CreateEncoderWithFallback(EncoderSettings settings)
    {
        try
        {
            var encoder = CreateEncoder(settings);
            try
            {
                encoder.ThrowIfExitedEarly();
            }
            catch
            {
                encoder.Dispose();
                throw;
            }
            return encoder;
        }
        catch (Exception) when (settings.Encoder != EncoderKind.SoftwareX264)
        {
            _encoderUsed = EncoderKind.SoftwareX264;
            return CreateEncoder(settings with { Encoder = EncoderKind.SoftwareX264 });
        }
    }

    private FfmpegVideoEncoder CreateEncoder(EncoderSettings settings)
    {
        var encoder = new FfmpegVideoEncoder(
            _ffmpegPath,
            FfmpegArgumentBuilder.BuildArgs(settings, _outputPath),
            _outputPath);
        encoder.Start();
        return encoder;
    }

    private void StartAudio()
    {
        if (!_opts.RecordAudio && !_opts.RecordSystemAudio)
            return;
        var tempFolder = Path.Combine(Path.GetTempPath(), "QSrcRecorder");
        Directory.CreateDirectory(tempFolder);
        if (_opts.RecordAudio)
        {
            _audioCapture = new AudioCapture(tempFolder);
            _audioWavePath = _audioCapture.WavePath;
            try
            {
                _audioCapture.Start();
                _audioStart = _audioCapture.StartTimestamp;
            }
            catch (Exception ex) { AddAudioWarning("麦克风设备不可用，已继续纯视频录制：" + ex.Message); }
        }
        if (_opts.RecordSystemAudio)
        {
            _systemAudioCapture = new SystemAudioCapture(tempFolder);
            _systemAudioWavePath = _systemAudioCapture.WavePath;
            try
            {
                _systemAudioCapture.Start();
                _systemAudioStart = _systemAudioCapture.StartTimestamp;
            }
            catch (Exception ex) { AddAudioWarning("系统声音设备不可用，已继续纯视频录制：" + ex.Message); }
        }
    }

    // 音频设备打不开不该让整段录像算失败（那样成片会被当成残留文件删掉），只记成警告
    private void AddAudioWarning(string warning)
        => _audioDeviceWarning = _audioDeviceWarning == null ? warning : _audioDeviceWarning + "\n" + warning;

    private static string? JoinWarnings(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a)) return b;
        if (string.IsNullOrEmpty(b)) return a;
        return a + "\n" + b;
    }

    private void StopAudio()
    {
        _audioCapture?.Stop(); _audioCapture?.Dispose(); _audioCapture = null;
        _systemAudioCapture?.Stop(); _systemAudioCapture?.Dispose(); _systemAudioCapture = null;
    }

    private void Loop()
    {
        var capture = _capture!;
        var srcBuffer = capture.FrameBuffer;
        long frequency = Stopwatch.Frequency;
        long interval = frequency / _opts.Fps;
        long next = Stopwatch.GetTimestamp();
        int outW = _cropped ? _crop.Width : _fullWidth;
        int outH = _cropped ? _crop.Height : _fullHeight;
        bool drawCursor = _mouseHighlight && _opts.Mode == RecordMode.Window;
        bool alwaysCompose = _cropped || _webcam != null || drawCursor;
        var pipCorner = PipCompositor.ParseCorner(_opts.WebcamCorner);
        IntPtr hwnd = _opts.WindowHandle;

        // 画面时间轴的 0 点 = 第一帧的采集时刻；音频合成时按它对齐
        _videoZero = next;
        bool starting = true;
        long startingUntil = next + StartupWindowMs * frequency / 1000;
        using var timer = new HighResolutionTimer();

        try
        {
            while (!_stop)
            {
                if (_paused)
                {
                    timer.WaitMs(30);
                    next = Stopwatch.GetTimestamp();
                    continue;
                }

                if (_writer!.WriteError is string we)
                {
                    _error = we;
                    break;
                }

                long t0 = Stopwatch.GetTimestamp();
                capture.TryReadFrame(); // 无新帧则复用上一帧内容
                _captureMs += (Stopwatch.GetTimestamp() - t0) * 1000.0 / frequency;

                long nowMs = Environment.TickCount64;
                bool clicks = _clickEngine != null && _clickEngine.HasActivity(nowMs);
                // 只在确实要改画面时复制一帧。点击高亮不再先拷到工作缓冲再拷进编码队列。
                bool compose = alwaysCompose || clicks;

                long beforeEnqueue = Stopwatch.GetTimestamp();
                bool queued;
                if (compose)
                {
                    int len = outW * outH * 4;
                    byte[] dest = _writer!.RentFrame(len);
                    if (_cropped)
                        PipCompositor.CopyCrop(srcBuffer, _fullWidth, _fullHeight, _crop, dest);
                    else
                        Buffer.BlockCopy(srcBuffer, 0, dest, 0, len);

                    if (clicks)
                        DrawClickOverlays(dest, outW, outH, hwnd);
                    if (drawCursor)
                        DrawCursorSpot(dest, outW, outH, hwnd);
                    DrawWebcamPip(dest, outW, outH, pipCorner);
                    queued = _writer.CommitFrame(dest);
                }
                else
                {
                    queued = _writer!.EnqueueFull(srcBuffer);
                }
                if (!queued)
                    break; // 写线程出错，或会话正在收场
                _framesWritten++;

                if (starting)
                {
                    long afterEnqueue = Stopwatch.GetTimestamp();
                    if (afterEnqueue > startingUntil)
                    {
                        starting = false;
                    }
                    else if ((afterEnqueue - beforeEnqueue) * 1000.0 / frequency > StartupBlockMs)
                    {
                        // 起步时被 ffmpeg 卡住（它还没开始读输入）。不补拍——补出来的会是一串
                        // 重复画面；直接把时间轴 0 点挪到现在，音频合成时按新的 0 点裁齐，音画仍然同步。
                        long now = Stopwatch.GetTimestamp();
                        _videoZero = now - _framesWritten * interval;
                        next = now - interval; // 紧接着采下一帧
                        starting = false;
                    }
                }

                if (capture.SizeChanged)
                {
                    _stopReason = "画面尺寸已变化（窗口大小改变或分辨率切换），录制已自动结束。";
                    break;
                }

                next += interval;
                long wait = next - Stopwatch.GetTimestamp();
                if (wait > 0)
                {
                    timer.WaitUntil(next);
                }
                else if (wait < -frequency)
                {
                    next = Stopwatch.GetTimestamp(); // 落后超过 1 秒，重新对齐（等效丢帧）
                }
            }
        }
        catch (Exception ex)
        {
            _error = "录制中途出错：" + ex.Message;
        }

        FinishLoop();
    }

    private void DrawClickOverlays(byte[] frame, int width, int height, IntPtr hwnd)
    {
        if (_clickEngine == null)
            return;

        long now = Environment.TickCount64;
        var clicks = _clickEngine.GetActiveClicks(now);
        if (clicks.Count == 0)
            return;

        int pitch = width * 4;
        Rectangle? cropForMap = _cropped ? _crop : null;
        Func<int, int, (int X, int Y)>? toClient = null;
        if (_opts.Mode == RecordMode.Window && hwnd != IntPtr.Zero)
        {
            toClient = (sx, sy) =>
            {
                var pt = new Interop.Win32Native.POINT { X = sx, Y = sy };
                _ = Interop.Win32Native.ScreenToClient(hwnd, ref pt);
                return (pt.X, pt.Y);
            };
        }

        foreach (var (sx, sy, t) in clicks)
        {
            var (bigA, rippleR, rippleA) = Overlays.ClickHighlightEngine.Animate(t, now);
            if (bigA <= 0 && rippleA <= 0)
                continue;

            var (fx, fy) = Overlays.ClickHighlightEngine.ScreenToFrame(
                sx, sy, _opts.Mode, _monitorRect, _opts.Scale, cropForMap, toClient);

            if (bigA > 0)
            {
                Overlays.ClickHighlightEngine.DrawCircleFill(
                    frame, width, height, pitch,
                    fx, fy, Overlays.ClickHighlightEngine.BigRadius,
                    Math.Max(1, bigA / 3), bigA, _clickB, _clickG, _clickR);
            }
            if (rippleA > 0 && rippleR > 0)
            {
                Overlays.ClickHighlightEngine.DrawCircleRing(
                    frame, width, height, pitch,
                    fx, fy, rippleR, rippleA, _clickB, _clickG, _clickR);
            }
        }
    }

    /// <summary>窗口录制时把跟随圆画进帧。全屏和区域由屏幕上的小窗口被采集进去，这里不再画第二遍。</summary>
    private void DrawCursorSpot(byte[] frame, int width, int height, IntPtr hwnd)
    {
        if (!Interop.Win32Native.GetCursorPos(out var pt))
            return;
        var (fx, fy) = Overlays.ClickHighlightEngine.ScreenToFrame(
            pt.X, pt.Y, _opts.Mode, _monitorRect, _opts.Scale, _cropped ? _crop : null,
            hwnd != IntPtr.Zero
                ? (sx, sy) =>
                {
                    var p = new Interop.Win32Native.POINT { X = sx, Y = sy };
                    _ = Interop.Win32Native.ScreenToClient(hwnd, ref p);
                    return (p.X, p.Y);
                }
                : null);
        Overlays.ClickHighlightEngine.DrawCircleFill(
            frame, width, height, width * 4,
            fx, fy, _cursorRadiusPx * _opts.Scale,
            110, 230, _clickB, _clickG, _clickR);
    }

    private void DrawWebcamPip(byte[] frame, int width, int height, PipCorner corner)
    {
        if (_webcam == null)
            return;
        if (!_webcam.CopyLatestFrameTo(ref _webcamFrameBuffer, out int cw, out int ch) || cw < 1 || ch < 1)
            return;
        byte[] cam = _webcamFrameBuffer;

        Rectangle rect;
        if (_opts.WebcamCustomPosition)
            rect = PipCompositor.ComputeCustomRect(width, height,
                _opts.WebcamPosX, _opts.WebcamPosY, _opts.WebcamSizeW, _opts.WebcamSizeH);
        else
            rect = PipCompositor.ComputeRect(width, height, corner, _opts.WebcamSizeIndex,
                marginPx: 12, sourceW: cw, sourceH: ch);

        if (rect.Width < 2 || rect.Height < 2)
            return;

        // 把实时摄像头帧写进输出缓冲前，先校验像素内容（防止 NV12/BGRA 误判导致全黑/偏色）
        if (IsFramePlausible(cam, cw, ch))
            PipCompositor.Blit(frame, width, height, cam, cw, ch, rect, _opts.WebcamMirror, drawBorder: true);
    }

    /// <summary>粗略校验一帧是否包含合理像素内容（非全黑/全白/异常纯色）。</summary>
    private static bool IsFramePlausible(byte[] bgra, int w, int h)
    {
        if (bgra == null || bgra.Length < w * h * 4)
            return false;
        // 采样四个角 + 中心，至少有一个通道 > 16
        int[] offsetsX = [0, w - 1, 0, w - 1, w / 2];
        int[] offsetsY = [0, 0, h - 1, h - 1, h / 2];
        for (int k = 0; k < offsetsX.Length; k++)
        {
            int x = offsetsX[k], y = offsetsY[k];
            int i = (y * w + x) * 4;
            if (bgra[i] > 16 || bgra[i + 1] > 16 || bgra[i + 2] > 16)
                return true;
        }
        return false;
    }

    private void FinishLoop()
    {
        bool encodeOk = false;
        try
        {
            _writer?.Complete();
            encodeOk = _encoder!.Finish();
        }
        catch (Exception ex)
        {
            _error ??= ex.Message;
        }
        if (_writer?.WriteError is string writerError)
            _error ??= writerError;
        if (!encodeOk && _error == null)
            _error = "ffmpeg 编码失败：" + _encoder!.ErrorTail;

        // 视频编码完成但输出无有效视频流（典型：双显卡机器上 NVENC 间歇性失败，
        // 但 ffmpeg 进程仍以退出码 0 结束）：必须视为编码失败，否则合成阶段
        // 会用"只有音频"的结果覆盖掉唯一有效的视频
        if (encodeOk && (!File.Exists(_outputPath)
            || new FileInfo(_outputPath).Length < 1000
            || !HasVideoStream(_outputPath)))
        {
            encodeOk = false;
            _error = "视频编码输出无效（无视频流），将自动改用软件编码重录";
        }

        if (!encodeOk)
            _encoder?.DumpDiagnostics();

        double writeMs = _writer?.WriteMs ?? 0;
        long dropped = _writer?.DroppedFrames ?? 0;
        _writer?.Dispose();
        _writer = null;
        _capture?.Dispose();
        _capture = null;
        _d3d?.Dispose();
        _d3d = null;
        _encoder?.Dispose();
        _encoder = null;

        // 先把音频文件收尾（WAV 头要写回真实长度），再合成
        StopAudio();
        // 共享实例不在这里 Stop：录制结束后预览窗口还要继续显示画面
        ReleaseOwnedWebcam();

        if (encodeOk)
            _audioMuxWarning = MuxAudio();
        else
            CleanupTempFiles(); // 视频都没成，临时录音也就没有用了

        IsRecording = false;

        var result = new RecordingResult
        {
            OutputPath = _outputPath,
            FrameCount = _framesWritten,
            Duration = RecordedDuration,
            StopReason = _stopReason,
            Error = _error,
            AudioWarning = JoinWarnings(_audioMuxWarning, _audioDeviceWarning),
            WebcamWarning = _webcamWarning,
            Success = encodeOk && _error == null && File.Exists(_outputPath),
            EncoderUsed = _encoderUsed,
            CaptureMs = _captureMs,
            WriteMs = writeMs,
            DroppedFrames = dropped,
        };

        // 失败时清掉没有内容的残留文件，避免留下打不开的 mp4
        if (!result.Success)
        {
            try { if (File.Exists(_outputPath)) File.Delete(_outputPath); } catch { }
        }

        var handlers = Completed?.GetInvocationList();
        if (handlers == null)
            return;
        foreach (var handler in handlers)
        {
            try { ((Action<RecordingResult>)handler)(result); }
            catch { /* UI teardown must not crash the capture thread. */ }
        }
    }

    private static bool HasAudioContent(string? path)
        // WAV 头 + 少量数据才算有效；设备异常时会留下几十字节的空文件
        => !string.IsNullOrEmpty(path) && File.Exists(path) && new FileInfo(path).Length > 100;

    /// <summary>
    /// 把录好的音频合进视频（-c:v copy，不重新编码画面）。返回警告信息；返回 null 表示没问题，
    /// 或者没有任何一路音频采到内容（例如只录系统声音而全程静音），这时保留无声视频。
    /// </summary>
    private string? MuxAudio()
    {
        bool hasMic = HasAudioContent(_audioWavePath);
        bool hasSys = HasAudioContent(_systemAudioWavePath);
        if (!hasMic && !hasSys)
            return null;

        string sysFilter = BuildSysAudioFilter();
        string micFilter = BuildMicAudioFilter();

        // 音画对齐：每路音频的 0 点是它开始采集的时刻，画面的 0 点是 _videoZero。
        // 音频比画面早开始的那一段裁掉（-ss），晚开始的往后推（-itsoffset）。
        void AddAudioInput(List<string> args, long startTimestamp, string path)
        {
            var (option, seconds) = AudioSync.InputOption(
                AudioSync.LeadSeconds(startTimestamp, _videoZero, Stopwatch.Frequency));
            if (option.Length > 0)
            {
                args.Add(option);
                args.Add(seconds.ToString("0.###", CultureInfo.InvariantCulture));
            }
            args.Add("-i");
            args.Add(path);
        }

        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", _outputPath };
        if (hasMic && hasSys)
        {
            AddAudioInput(args, _systemAudioStart, _systemAudioWavePath!); // 输入 1 = 系统声音
            AddAudioInput(args, _audioStart, _audioWavePath!);            // 输入 2 = 麦克风
            args.AddRange(new[]
            {
                "-c:v", "copy",
                "-filter_complex", BuildDualChannelFilterComplex(sysFilter, micFilter),
                "-map", "0:v:0", "-map", "[aout]",
            });
        }
        else if (hasSys)
        {
            AddAudioInput(args, _systemAudioStart, _systemAudioWavePath!);
            args.AddRange(new[] { "-c:v", "copy" });
            // 单通道滤镜必须带 [1:a] 输入标记（输入 1 = 系统声音），
            // 并且要同时 -map 0:v:0（视频）和 [aout]（音频），否则输出只含一轨
            if (!string.IsNullOrEmpty(sysFilter))
                args.AddRange(new[] { "-filter_complex", "[1:a]" + sysFilter + "[aout]", "-map", "0:v:0", "-map", "[aout]" });
            else
                args.AddRange(new[] { "-map", "0:v:0", "-map", "1:a:0" });
        }
        else
        {
            AddAudioInput(args, _audioStart, _audioWavePath!);
            args.AddRange(new[] { "-c:v", "copy" });
            // 单通道滤镜必须带 [1:a] 输入标记（输入 1 = 麦克风），
            // 并且要同时 -map 0:v:0（视频）和 [aout]（音频），否则输出只含一轨
            if (!string.IsNullOrEmpty(micFilter))
                args.AddRange(new[] { "-filter_complex", "[1:a]" + micFilter + "[aout]", "-map", "0:v:0", "-map", "[aout]" });
            else
                args.AddRange(new[] { "-map", "0:v:0", "-map", "1:a:0" });
        }
        args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart" });

        // 与最终文件放在同一目录/卷上，便于安全替换，避免跨卷移动失败。
        _tempMuxPath = Path.Combine(Path.GetDirectoryName(_outputPath)!, $".qsrc_mux_{Guid.NewGuid():N}.mp4");
        args.Add(_tempMuxPath);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _ffmpegPath, UseShellExecute = false,
                CreateNoWindow = true, RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null)
                return "无法启动音频合成进程，视频已保存（不含音频）";

            // 异步排空 stderr，避免重定向管道写满；先等进程退出，不能用 ReadToEnd 阻塞在超时之前。
            Task<string> stderrRead = proc.StandardError.ReadToEndAsync();
            bool exited = proc.WaitForExit(30000);
            if (!exited)
            {
                try { proc.Kill(true); } catch { }
                exited = proc.WaitForExit(3000);
            }
            if (!exited)
                return "音频合成超时且无法结束 ffmpeg，视频已保存（不含音频）";

            string stderr;
            try
            {
                stderr = stderrRead.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                return "读取音频合成日志超时，视频已保存（不含音频）";
            }

            bool muxOk = proc.ExitCode == 0;
            if (!muxOk)
            {
                try { proc.Kill(true); } catch { }
                return "音频合成失败，视频已保存（不含音频）：" + FirstLine(stderr);
            }

            // 关键防御：mux 输出必须同时含视频流和音频流才替换原视频，
            // 防止 ffmpeg 在视频源异常时只输出音频、覆盖掉唯一有效的视频
            if (!HasVideoStream(_tempMuxPath) || !HasAudioStream(_tempMuxPath))
                return "音频合成输出异常，已保留原视频（不含音频）";

            try
            {
                if (File.Exists(_outputPath))
                    File.Replace(_tempMuxPath, _outputPath, null);
                else
                    File.Move(_tempMuxPath, _outputPath);
                _tempMuxPath = null;
                return null;
            }
            catch (Exception ex)
            {
                return "音频合成后替换文件失败：" + ex.Message;
            }
        }
        catch (Exception ex)
        {
            return "音频合成出错：" + ex.Message;
        }
        finally
        {
            CleanupTempFiles();
        }
    }

    /// <summary>清掉临时录音和没替换成功的合成结果。</summary>
    private void CleanupTempFiles()
    {
        try { if (!string.IsNullOrEmpty(_audioWavePath) && File.Exists(_audioWavePath)) File.Delete(_audioWavePath); } catch { }
        _audioWavePath = null;
        try { if (!string.IsNullOrEmpty(_systemAudioWavePath) && File.Exists(_systemAudioWavePath)) File.Delete(_systemAudioWavePath); } catch { }
        _systemAudioWavePath = null;
        try { if (!string.IsNullOrEmpty(_tempMuxPath) && File.Exists(_tempMuxPath)) File.Delete(_tempMuxPath); } catch { }
        _tempMuxPath = null;
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        string line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 200 ? line[..200] : line;
    }

    private bool HasVideoStream(string path) => ProbeHasStream(path, "Video:");

    private bool HasAudioStream(string path) => ProbeHasStream(path, "Audio:");

    private bool ProbeHasStream(string path, string streamKind)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _ffmpegPath, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(path);
            psi.ArgumentList.Add("-hide_banner");
            using var p = Process.Start(psi);
            if (p == null) return false;
            Task<string> stderrRead = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(3000))
            {
                try
                {
                    p.Kill(true);
                    _ = p.WaitForExit(1000);
                }
                catch { }
                return false;
            }
            string err = stderrRead.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            return err.Contains("Stream #") && err.Contains(streamKind);
        }
        catch
        {
            return false;
        }
    }

    private string BuildSysAudioFilter()
    {
        // 系统声音为设备原生格式（可能 48000Hz float），统一转换到 44100Hz 16bit 立体声
        // 以便与麦克风 amix 混音（amix 要求输入格式一致）
        var parts = new List<string> { "aformat=channel_layouts=stereo:sample_fmts=s16:sample_rates=44100" };
        if (Math.Abs(_opts.SysVolume - 1.0) > 0.01)
            parts.Add($"volume={_opts.SysVolume.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (_opts.SysBass != 0) parts.Add($"bass=g={_opts.SysBass}:f=100:w=0.7");
        if (_opts.SysTreble != 0) parts.Add($"treble=g={_opts.SysTreble}:f=3000:w=0.7");
        return string.Join(",", parts);
    }

    private string BuildMicAudioFilter()
    {
        // 麦克风为设备原生格式（可能 48000Hz float），统一转换到 44100Hz 16bit 立体声
        var parts = new List<string> { "aformat=channel_layouts=stereo:sample_fmts=s16:sample_rates=44100" };
        if (Math.Abs(_opts.MicVolume - 1.0) > 0.01)
            parts.Add($"volume={_opts.MicVolume.ToString("0.###", CultureInfo.InvariantCulture)}");
        if (_opts.MicNoiseGate)
            // 阈值压到 -60dB：只过滤绝对静音，避免把正常说话（尤其音量偏小）当噪声关掉。
            // attack 从 200ms 缩短到 20ms，避免吞掉语音开头的辅音。
            parts.Add("agate=threshold=0.001:attack=20:release=400");
        return string.Join(",", parts);
    }

    private string BuildDualChannelFilterComplex(string sysFilter, string micFilter)
    {
        // 滤镜可能为空（未启用音效）；ffmpeg 不接受空滤镜名，用 anull 占位保证语法合法
        string sysPart = string.IsNullOrEmpty(sysFilter) ? "[1:a]anull[sys]" : $"[1:a]{sysFilter}[sys]";
        string micPart = string.IsNullOrEmpty(micFilter) ? "[2:a]anull[mic]" : $"[2:a]{micFilter}[mic]";
        return $"{sysPart};{micPart};[sys][mic]amix=inputs=2:duration=longest:dropout_transition=2[aout]";
    }

    /// <summary>只释放会话自己创建的摄像头。共享实例留给预览窗口。</summary>
    private void ReleaseOwnedWebcam()
    {
        if (_webcam == null)
            return;
        if (_ownsWebcam)
        {
            try { _webcam.Dispose(); } catch { /* ignore */ }
        }
        _webcam = null;
    }

    /// <summary>
    /// 请求停止并立即返回。等编码、合成音频这些收尾都在采集线程上做，做完触发 <see cref="Completed"/>。
    /// 界面线程只调这个，不会被收尾过程卡住。
    /// </summary>
    public void RequestStop()
    {
        if (_finalizing)
            return;
        _finalizing = true;
        _stop = true;
        // 采集线程可能正等着写线程腾队列位置：唤醒它，让它去看 _stop
        _writer?.Abort();
    }

    /// <summary>阻塞到会话真正结束（收尾做完、Completed 已触发）。返回是否在超时前结束。</summary>
    public bool WaitForCompletion(int timeoutMs = 60000)
        => _loop?.Join(timeoutMs) ?? true;

    /// <summary>请求停止，并等收尾做完再返回。界面线程请用 <see cref="RequestStop"/>。</summary>
    public void Stop()
    {
        RequestStop();
        WaitForCompletion();
    }

    public void Pause()
    {
        if (_paused)
            return;
        _paused = true;
        _audioCapture?.Pause();
        _systemAudioCapture?.Pause();
    }

    public void Resume()
    {
        if (!_paused)
            return;
        _audioCapture?.Resume();
        _systemAudioCapture?.Resume();
        _paused = false;
    }

    public void Dispose()
    {
        try { Stop(); } catch { }
    }
}
