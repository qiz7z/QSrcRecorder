using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenRecorder.Capture;
using ScreenRecorder.Encoding;
using ScreenRecorder.Interop;
using ScreenRecorder.Overlays;
using ScreenRecorder.Settings;
using MessageBox = System.Windows.MessageBox;

namespace ScreenRecorder.UI.Wpf;

/// <summary>
/// QSrcRecorder 主界面（WPF 壳层；录制逻辑与 WinForms 版完全一致）。
/// </summary>
public partial class MainView : Window
{
    private const int WM_HOTKEY = 0x0312;
    private const int HotkeyToggle = 1;
    private const int HotkeyPause = 2;

    private RecordingSession? _session;
    private RecordingBarForm? _bar;
    private ScreenRecorder.Overlays.MouseHighlightOverlay? _spot;
    private PipOverlayWindow? _pipOverlay;
    private WebcamCapture? _previewWebcam;
    private bool _closing;
    private RecordingOptions? _lastOptions;
    private bool _softwareRetryUsed;
    private bool _starting; // 防止启动过程中重复点击/热键
    private bool _exitWhenDone; // 录制中点了退出：等这一段收好尾再真正退出
    private int _webcamPreviewGeneration;
    private bool _updatingEncoderChoices;
    private CancellationTokenSource? _countdownCts;
    private DispatcherTimer? _autoStopTimer;
    private DispatcherTimer? _settingsSaveTimer;
    private int _autoStopMinutes;
    private Win32Native.WinWindowInfo? _window;
    private AppSettings _settings = new();
    private bool _loadingSettings; // 初始化期间阻止事件处理器触发 SaveSettings
    private readonly ScreenRecorder.Overlays.ClickHighlightEngine _clickEngine = new();
    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Windows.Forms.ContextMenuStrip? _trayMenu;
    private bool _trayVisible;

    /// <summary>页眉只用 ico 里的 32×32 帧，和任务栏小图标同一张，不放大 256 那一帧。</summary>
    private static BitmapSource LoadIconFrame(int size)
    {
        var uri = new Uri("pack://application:,,,/Assets/QSrcRecorder.ico", UriKind.Absolute);
        var decoder = BitmapDecoder.Create(uri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames.FirstOrDefault(f => f.PixelWidth == size) ?? decoder.Frames[0];
        if (frame.CanFreeze) frame.Freeze();
        return frame;
    }

    public MainView()
    {
        InitializeComponent();
        var mark = LoadIconFrame(32);
        CaptionMark.Source = mark;
        CornerMark.Source = mark;

        // 静态选项（构造期填充，LoadSettings 之前必须就绪）
        CboFps.Items.Add("24");
        CboFps.Items.Add("30");
        CboFps.Items.Add("60");
        CboFps.SelectedIndex = 1;
        CboScale.Items.Add("100%");
        CboScale.Items.Add("75%");
        CboScale.Items.Add("50%");
        CboScale.SelectedIndex = 0;
        CboQuality.Items.Add("高");
        CboQuality.Items.Add("中");
        CboQuality.Items.Add("低");
        CboQuality.SelectedIndex = 1;
        CboEncoder.Items.Add(EncoderNames.Display(EncoderKind.Auto));
        CboEncoder.Items.Add("正在检测硬件编码器…");
        CboEncoder.Items.Add(EncoderNames.Display(EncoderKind.SoftwareX264));
        CboEncoder.SelectedIndex = 0;
        CboEncoder.SelectionChanged += (_, _) =>
        {
            if (!_updatingEncoderChoices)
                SaveSettings();
        };
        AddDurationChoice(CboCountdown, "关", 0);
        AddDurationChoice(CboCountdown, "3 秒", 3);
        AddDurationChoice(CboCountdown, "5 秒", 5);
        AddDurationChoice(CboCountdown, "10 秒", 10);
        CboCountdown.SelectedIndex = 0;
        AddDurationChoice(CboAutoStop, "关", 0);
        AddDurationChoice(CboAutoStop, "1 分钟", 1);
        AddDurationChoice(CboAutoStop, "5 分钟", 5);
        AddDurationChoice(CboAutoStop, "10 分钟", 10);
        AddDurationChoice(CboAutoStop, "30 分钟", 30);
        AddDurationChoice(CboAutoStop, "60 分钟", 60);
        CboAutoStop.SelectedIndex = 0;
        foreach (var theme in AppTheme.All)
            CboTheme.Items.Add(theme);
        CboTheme.SelectedIndex = 0;

        CboWebcamDevice.DisplayMemberPath = nameof(WebcamDeviceInfo.Name);

        Loaded += (_, _) =>
        {
            RefreshScreens();
            LoadSettings();
            _ = DetectEncoderAsync();
            _ = LoadWebcamDevicesAsync();
            InitTray();
        };
        Closing += (_, e) =>
        {
            // 录制中（或还在保存上一段、或正在启动）关窗口：先停下、把文件收好再退出，别留下一段坏录像
            if ((_session != null || _starting) && !_exitWhenDone)
            {
                e.Cancel = true;
                if (_session != null)
                {
                    ExitApp();
                }
                else
                {
                    // 会话还在起：记下要退出，等它起完（或失败）再处理
                    _exitWhenDone = true;
                    _closing = true;
                    _countdownCts?.Cancel();
                }
                return;
            }
            _closing = true;
            _countdownCts?.Cancel();
            StopAutoStop();
            SaveSettings();
            ClosePipOverlay();
            _clickEngine.Stop();
            _tray?.Dispose();
            _tray = null;
        };
        StateChanged += (_, _) =>
        {
            // 最小化 → 隐藏到托盘（录制中悬浮条一起隐藏，画面干净）
            if (WindowState == WindowState.Minimized && !_trayVisible)
            {
                _trayVisible = true;
                _tray!.Visible = true;
                Hide();
                _bar?.Hide();
            }
        };
    }

    // ── 系统托盘 ─────────────────────────────────
    private System.Windows.Forms.ToolStripMenuItem? _trayPauseItem;
    private System.Windows.Forms.ToolStripMenuItem? _trayStopItem;

    private void InitTray()
    {
        _trayMenu = new System.Windows.Forms.ContextMenuStrip();
        _trayPauseItem = new System.Windows.Forms.ToolStripMenuItem("暂停");
        _trayPauseItem.Click += (_, _) => TogglePause();
        _trayStopItem = new System.Windows.Forms.ToolStripMenuItem("结束录制");
        _trayStopItem.Click += (_, _) => ToggleRecord();
        var miShow = new System.Windows.Forms.ToolStripMenuItem("显示主界面");
        miShow.Click += (_, _) => RestoreFromTray();
        var miExit = new System.Windows.Forms.ToolStripMenuItem("退出");
        miExit.Click += (_, _) => ExitApp();
        _trayMenu.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { _trayPauseItem, _trayStopItem, miShow, new System.Windows.Forms.ToolStripSeparator(), miExit });
        // 菜单打开时按录制状态刷新"暂停/结束"可用性与文案
        _trayMenu.Opening += (_, _) => RefreshTrayMenu();

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Text = "QSrcRecorder",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(
                System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName)!,
            ContextMenuStrip = _trayMenu,
            Visible = false,
        };
        // 左键点击托盘：显示计时器悬浮条（未录制则显示主界面）
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
            {
                if (_session is { IsRecording: true })
                    ShowBarFromTray();
                else
                    RestoreFromTray();
            }
        };
    }

    private void RefreshTrayMenu()
    {
        bool recording = _session is { IsRecording: true };
        if (_trayPauseItem != null)
        {
            _trayPauseItem.Enabled = recording;
            _trayPauseItem.Text = _session is { IsPaused: true } ? "继续" : "暂停";
        }
        if (_trayStopItem != null)
        {
            _trayStopItem.Enabled = recording;
            _trayStopItem.Text = "结束录制";
        }
    }

    private void RestoreFromTray()
    {
        _trayVisible = false;
        if (_tray != null)
            _tray.Visible = false;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        // 录制中恢复窗口时，悬浮条也恢复（方便控制录制）
        if (_session is { IsRecording: true } && _bar != null)
            _bar.Show();
    }

    /// <summary>托盘左键/菜单"显示计时器"：恢复悬浮条，托盘图标保留以便随时再隐藏。</summary>
    private void ShowBarFromTray()
    {
        if (_session is not { IsRecording: true } || _bar == null)
            return;
        _bar.Show();
        _trayVisible = false; // 悬浮条已恢复，录制结束走正常提示
        // 托盘图标保留（录制期间可随时再点隐藏）
        if (_tray != null)
            _tray.Visible = true;
        UpdateTrayText("正在录制…");
    }

    /// <summary>
    /// 退出。录制中或还在保存时不硬来：先发停止请求，等 Completed 回来把文件收好，再真正关窗口。
    /// </summary>
    private void ExitApp()
    {
        if (_exitWhenDone)
            return;
        if (_session != null)
        {
            _exitWhenDone = true;
            _closing = true;
            _countdownCts?.Cancel();
            StopAutoStop();
            _session.RequestStop();
            UpdateTrayText("正在保存…");
            // 悬浮条上会显示“保存中”，让用户知道在等什么
            if (_bar is { IsDisposed: false } && !_trayVisible)
                _bar.Show();
            return;
        }
        Close(); // 真正的清理在 Closing 里做
    }

    private void Caption_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Settings_Click(object sender, RoutedEventArgs e)
        => SettingsPopup.IsOpen = !SettingsPopup.IsOpen;

    private void Content_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (SettingsPopup.IsOpen)
            SettingsPopup.IsOpen = false;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    // ── 热键（挂在 WPF 窗口句柄上） ────────────────
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        ScreenRecorder.UI.Theme.ApplyDarkTitleBar(hwnd);
        _ = Win32Native.RegisterHotKey(hwnd, HotkeyToggle, 0, Win32Native.VK_F9);
        _ = Win32Native.RegisterHotKey(hwnd, HotkeyPause, 0, Win32Native.VK_F10);
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyToggle)
                ToggleRecord();
            else if (id == HotkeyPause)
                TogglePause();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ── 编码器后台探测 ─────────────────────────────
    private async Task DetectEncoderAsync()
    {
        string? detected = null;
        try
        {
            var ffmpeg = FfmpegVideoEncoder.LocateFfmpeg();
            var kind = await Task.Run(() => HardwareEncoderDetector.Detect(ffmpeg));
            detected = EncoderNames.Display(kind);
        }
        catch
        {
            detected = "未找到 ffmpeg";
        }
        int sel = CboEncoder.SelectedIndex;
        _updatingEncoderChoices = true;
        try
        {
            CboEncoder.Items.Clear();
            CboEncoder.Items.Add(EncoderNames.Display(EncoderKind.Auto));
            CboEncoder.Items.Add(detected);
            CboEncoder.Items.Add(EncoderNames.Display(EncoderKind.SoftwareX264));
            CboEncoder.SelectedIndex = sel >= 0 ? sel : 0;
        }
        finally { _updatingEncoderChoices = false; }
    }

    // ── 录制流程 ───────────────────────────────────
    private void RecordButton_Click(object sender, RoutedEventArgs e) => ToggleRecord();

    /// <summary>必须用 async void，确保异常能传播到 DispatcherUnhandledException 并弹窗。</summary>
    private async void ToggleRecord()
    {
        if (_countdownCts != null)
        {
            _countdownCts.Cancel();
            return;
        }
        if (_starting)
            return;
        if (_session is { IsRecording: true })
        {
            // 只发请求就返回，收尾在后台做；界面不会在按停止的那一下卡住
            if (!_session.IsFinalizing)
            {
                _session.RequestStop();
                UpdateTrayText("正在保存…");
            }
            return;
        }
        try
        {
            await StartRecordingAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "录制启动失败：" + ex.Message, "QSrcRecorder", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TogglePause()
    {
        if (_session is not { IsRecording: true } || _session.IsFinalizing)
            return;
        if (_session.IsPaused)
            _session.Resume();
        else
            _session.Pause();
    }

    private void StartRecording(RecordingOptions? preset = null) => _ = StartRecordingAsync(preset);

    /// <summary>
    /// 启动录制：UI 立即响应（状态 + 隐藏主窗），重初始化（D3D/WGC/等首帧/硬编探测/ffmpeg）放到后台线程，避免点按钮卡顿。
    /// </summary>
    private async Task StartRecordingAsync(RecordingOptions? preset = null)
    {
        if (_starting || _session is { IsRecording: true })
            return;

        RecordingOptions opts;
        if (preset != null)
        {
            opts = preset;
        }
        else
        {
            var built = BuildOptions();
            if (built == null)
                return;
            opts = built;
            _softwareRetryUsed = false;
        }
        _lastOptions = opts;
        _autoStopMinutes = SelectedDuration(CboAutoStop);

        if (preset == null && !await RunCountdownAsync(SelectedDuration(CboCountdown)))
            return;

        // Acquire the startup guard before any slow async work (notably opening a camera).
        _starting = true;
        WebcamCapture? sharedWebcam = null;
        RecordingSession? session = null;
        try
        {
        bool clickHighlight = _settings.ClickHighlight;
        string clickColor = _settings.ClickHighlightColor;
        bool mouseHighlight = _settings.MouseHighlight;
        bool webcamEnabled = _settings.WebcamEnabled;
        string webcamDeviceId = _settings.WebcamDeviceId;
        var clickEngine = clickHighlight ? _clickEngine : null;

        SetStatus("正在启动录制…");
        UpdateTrayText("正在启动录制…");
        SaveSettings();

        // 参数已确定后再关上一轮预览：取消框选时不拆掉窗口，开录前释放摄像头并避免被捕获
        ClosePipOverlay();

        // 共享摄像头实例：session 和 overlay 共用同一个，避免双重占用
        // 摄像头初始化放后台线程，避免阻塞 UI 线程导致死锁
        if (webcamEnabled)
        {
            try
            {
                sharedWebcam = await Task.Run(() =>
                {
                    var wc = new WebcamCapture();
                    wc.Start(string.IsNullOrWhiteSpace(webcamDeviceId) ? null : webcamDeviceId);
                    return wc;
                }).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "摄像头打开失败：" + ex.Message, "QSrcRecorder",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                sharedWebcam = null;
            }
        }

        // 先隐藏主窗，让用户立刻感到已响应；失败时再恢复
        if (!_trayVisible)
            Hide();

        // 点击高亮只在录制期间轮询鼠标；平时不开着这个线程
        if (clickHighlight)
            _clickEngine.Start();

            string ffmpeg = FfmpegVideoEncoder.LocateFfmpeg();
            // D3D/WGC/等首帧/硬编探测/ffmpeg 拉起都较重；WGC 使用 CreateFreeThreaded，可在后台线程初始化
            session = await Task.Run(() =>
            {
                var s = new RecordingSession(opts, ffmpeg, clickEngine, clickColor, mouseHighlight, sharedWebcam);
                s.Start();
                return s;
            }).ConfigureAwait(true);

            session.Completed += OnSessionCompleted;
            _session = session;

            // 启动这段时间里用户点了退出：那就立刻停下，收好尾再退出
            if (_exitWhenDone)
            {
                session.RequestStop();
                UpdateTrayText("正在保存…");
                return;
            }

            // 托盘模式（窗口已隐藏）录制时不显示悬浮条——画面干净；
            // 正常模式录制时显示悬浮条，可点悬浮条"隐藏"按钮收进托盘
            if (!_trayVisible)
            {
                _bar = new RecordingBarForm(_session);
                _bar.HideRequested += OnBarHideRequested;
                _bar.Show();
            }
            SetStatus("正在录制…");
            UpdateTrayText("正在录制…");

            // 鼠标跟随圆：屏幕实时覆盖层（全屏/区域模式会随画面录进成片；窗口模式由软件合帧兜底）
            if (mouseHighlight)
            {
                try
                {
                    _spot = new ScreenRecorder.Overlays.MouseHighlightOverlay();
                    _spot.SetColor(clickColor);
                    _spot.Show();
                }
                catch (Exception ex)
                {
                    System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "spot_diag.log"),
                        $"[{DateTime.Now:HH:mm:ss.fff}] _spot 创建失败: {ex}\n");
                }
            }

            // 录制期间只创建、不显示、不刷新。句柄和排除捕获要等结束后的 Show。
            if (sharedWebcam != null && _session != null)
            {
                try
                {
                    _previewWebcam = sharedWebcam;
                    sharedWebcam = null;
                    _pipOverlay = new PipOverlayWindow(_previewWebcam);
                    _pipOverlay.Closed += OnPipOverlayClosed;
                    _pipOverlay.GeometryCommitted += (_, _) => SavePipGeometry();
                    ApplySavedPipPlacement(_pipOverlay);
                    _pipOverlay.HideAndClear();
                }
                catch (Exception ex)
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(AppContext.BaseDirectory, "pip_overlay_diag.log"),
                        $"[{DateTime.Now:HH:mm:ss.fff}] 画中画覆盖层创建失败: {ex}\n");
                    if (_pipOverlay != null)
                    {
                        try { _pipOverlay.Close(); } catch { /* ignore */ }
                        _pipOverlay = null;
                    }
                    // 摄像头仍由正在进行的会话使用，留给录制结束时释放
                }
            }
            StartAutoStop();
        }
        catch (Exception ex)
        {
            try { session?.Dispose(); } catch { /* ignore */ }
            _session = null;
            _clickEngine.Stop();
            _bar?.Close();
            _bar = null;
            _spot?.Close();
            _spot = null;
            try { sharedWebcam?.Dispose(); } catch { /* ignore */ }
            ClosePipOverlay();
            if (!_trayVisible)
            {
                Show();
                Activate();
            }
            MessageBox.Show(this, "启动录制失败：" + ex.Message, "QSrcRecorder",
                MessageBoxButton.OK, MessageBoxImage.Error);
            SetStatus("就绪");
            UpdateTrayText("就绪");
            if (_exitWhenDone)
                Close(); // 等着退出的：报完错就走
        }
        finally
        {
            _starting = false;
        }
    }

    private void UpdateTrayText(string text)
    {
        if (_tray != null)
            _tray.Text = "QSrcRecorder · " + text;
    }

    /// <summary>悬浮条"隐藏"按钮：收进托盘，录制画面干净；托盘可恢复。</summary>
    private void OnBarHideRequested()
    {
        _bar?.Hide();
        _trayVisible = true;
        if (_tray != null)
            _tray.Visible = true;
        UpdateTrayText("正在录制…（悬浮条已隐藏，双击托盘恢复）");
    }

    private RecordingOptions? BuildOptions()
    {
        int screenIndex = CboScreen.SelectedIndex >= 0 ? CboScreen.SelectedIndex : 0;
        var folder = TxtFolder.Text.Trim();
        var baseOpts = new RecordingOptions
        {
            Fps = int.Parse((string)(CboFps.SelectedItem ?? "30")),
            Quality = (QualityPreset)Math.Max(0, CboQuality.SelectedIndex),
            Scale = CboScale.SelectedIndex switch { 1 => 0.75, 2 => 0.5, _ => 1.0 },
            Encoder = CboEncoder.SelectedIndex switch
            {
                1 => EncoderKind.Auto,   // 探测结果按 Auto 处理（含降级机制）
                2 => EncoderKind.SoftwareX264,
                _ => EncoderKind.Auto,
            },
            OutputFolder = folder,
            RecordAudio = _settings.RecordAudio,
            RecordSystemAudio = _settings.RecordSystemAudio,
            MicVolume = _settings.MicVolume,
            SysVolume = _settings.SysVolume,
            MicNoiseGate = _settings.MicNoiseGate,
            SysBass = _settings.SysBass,
            SysTreble = _settings.SysTreble,
            WebcamEnabled = _settings.WebcamEnabled,
            WebcamDeviceId = _settings.WebcamDeviceId,
            WebcamCorner = _settings.WebcamCorner,
            WebcamSizeIndex = Math.Clamp(_settings.WebcamSizeIndex, 0, 2),
            WebcamMirror = _settings.WebcamMirror,
            WebcamCustomPosition = _settings.WebcamCustomPosition,
            WebcamPosX = _settings.WebcamPosX,
            WebcamPosY = _settings.WebcamPosY,
            WebcamSizeW = _settings.WebcamSizeW,
            WebcamSizeH = _settings.WebcamSizeH,
        };

        if (ModeWindow.IsChecked == true)
        {
            if (_window == null || _window.Hwnd == IntPtr.Zero || !Win32Native.IsWindowVisible(_window.Hwnd))
            {
                MessageBox.Show(this, "请先点击“选择…”指定要录制的窗口。", "QSrcRecorder",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            return baseOpts with { Mode = RecordMode.Window, WindowHandle = _window.Hwnd };
        }

        var screens = WinFormsScreenHelper.Screens;
        var screen = screens.Length > 0
            ? screens[Math.Clamp(screenIndex, 0, screens.Length - 1)]
            : screens[0];
        var monitorHandle = Win32Native.HMonitorFromRectangle(screen.Bounds);

        if (ModeRegion.IsChecked == true)
        {
            using var selector = new RegionSelectorForm(screen);
            if (selector.ShowDialog() != System.Windows.Forms.DialogResult.OK || selector.SelectedRect.Width < 8)
                return null;
            var rect = selector.SelectedRect;
            rect.Offset(-screen.Bounds.X, -screen.Bounds.Y); // 转为显示器相对坐标
            return baseOpts with { Mode = RecordMode.Region, MonitorHandle = monitorHandle, Region = rect };
        }

        return baseOpts with { Mode = RecordMode.FullScreen, MonitorHandle = monitorHandle };
    }

    private void OnSessionCompleted(RecordingResult r)
    {
        Dispatcher.BeginInvoke(() =>
        {
            StopAutoStop();
            _clickEngine.Stop();
            _bar?.Close();
            _bar = null;
            _spot?.Close();
            _spot = null;
            _session = null;

            // 用户在录制中点了退出：文件已经收好，现在才真正退出
            if (_exitWhenDone)
            {
                ClosePipOverlay();
                Close();
                return;
            }

            // 双显卡笔记本上硬编可能间歇不可用：刚起步失败时自动改软编按原参数重录一次
            if (r.IsEarlyEncoderFailure && !_softwareRetryUsed && _lastOptions != null)
            {
                _softwareRetryUsed = true;
                HardwareEncoderDetector.DemoteToSoftware();
                SetStatus("硬件编码暂不可用，已自动改用软件编码重新开始录制…");
                StartRecording(_lastOptions with { Encoder = EncoderKind.SoftwareX264 });
                return;
            }

            if (_closing)
            {
                ClosePipOverlay();
                return;
            }

            // 录制结束：显示预览，让用户拖拽调整位置。下次开录时再 Close。
            if (_pipOverlay != null)
            {
                try
                {
                    ApplySavedPipPlacement(_pipOverlay);
                    _pipOverlay.Show();
                    ApplySavedPipPlacement(_pipOverlay);
                    _pipOverlay.RestoreAndResume();
                }
                catch (Exception ex)
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(AppContext.BaseDirectory, "pip_overlay_diag.log"),
                        $"[{DateTime.Now:HH:mm:ss.fff}] 画中画覆盖层显示失败: {ex}\n");
                    ClosePipOverlay();
                }
            }
            else
            {
                DisposePreviewWebcam();
            }

            // 托盘模式下结束录制：不弹窗不打扰，状态通过托盘提示
            if (_trayVisible)
            {
                UpdateTrayText(r.Success ? "录制完成" : "录制失败");
                if (!r.Success)
                    _tray?.ShowBalloonTip(3000, "QSrcRecorder", "录制失败：" + (r.Error ?? r.StopReason ?? "未知原因"), System.Windows.Forms.ToolTipIcon.Warning);
                return;
            }

            Show();
            Activate();

            if (r.Success)
            {
                SetStatus($"已保存：{Path.GetFileName(r.OutputPath)}（{r.Duration:hh\\:mm\\:ss}）");
                var message = $"录制完成，是否打开所在文件夹？\n{r.OutputPath}";
                if (r.StopReason != null)
                    message = r.StopReason + "\n\n" + message;
                if (!string.IsNullOrEmpty(r.AudioWarning))
                    message = "⚠ " + r.AudioWarning + "\n\n" + message;
                if (!string.IsNullOrEmpty(r.WebcamWarning))
                    message = "⚠ " + r.WebcamWarning + "\n\n" + message;
                if (MessageBox.Show(this, message, "QSrcRecorder",
                        MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                {
                    Process.Start("explorer.exe", $"/select,\"{r.OutputPath}\"");
                }
            }
            else
            {
                SetStatus("录制失败");
                string detail = r.Error ?? r.StopReason ?? "未知原因（输出文件未生成）";
                MessageBox.Show(this, "录制失败：\n" + detail, "QSrcRecorder",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        });
    }

    // ── 界面事件 ───────────────────────────────────
    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        // XAML 解析期 IsChecked=True 会触发本事件，此时后续字段尚未初始化
        if (ModeWindow == null || ScreenRow == null || WindowRow == null)
            return;
        bool windowMode = ModeWindow.IsChecked == true;
        ScreenRow.Visibility = windowMode ? Visibility.Collapsed : Visibility.Visible;
        WindowRow.Visibility = windowMode ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PickWindow_Click(object sender, RoutedEventArgs e)
    {
        // WPF 原生窗口选择器：WinForms 版在 WPF 宿主里 ShowDialog 会抛未处理异常
        var picker = new WindowPickerView { Owner = this };
        if (picker.ShowDialog() == true && picker.Selected != null)
        {
            _window = picker.Selected;
            string title = _window.Title.Length > 30 ? _window.Title[..30] + "…" : _window.Title;
            WindowName.Text = $"{_window.ProcessName} — {title}";
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        // WPF 原生文件夹选择（.NET 8 OpenFolderDialog，模态、自带前置，
        // 旧版 WinForms 对话框在 WPF 宿主里弹不出来，是"路径无法显现"的根源）
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择录制的保存位置",
        };
        if (Directory.Exists(TxtFolder.Text))
            dlg.InitialDirectory = TxtFolder.Text;
        if (dlg.ShowDialog(this) == true)
            TxtFolder.Text = dlg.FolderName;
    }

    private void TxtFolder_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // 悬停显示完整路径（框内显示不下时）
        TxtFolder.ToolTip = TxtFolder.Text;
    }

    // ── 点击高亮设置 ─────────────────────────────
    private void ClickHighlight_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        bool on = ChkClickHighlight.IsChecked == true;
        _settings.ClickHighlight = on;
        RefreshColorRow();
        SaveSettings();
    }

    private void MouseHighlight_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        bool on = ChkMouseHighlight.IsChecked == true;
        _settings.MouseHighlight = on;
        RefreshColorRow();
        SaveSettings();
    }

    private void AudioRecord_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.RecordAudio = ChkAudioRecord.IsChecked == true;
        SaveSettings();
        AudioStatusText.Visibility = _settings.RecordAudio ? Visibility.Visible : Visibility.Collapsed;
        if (_settings.RecordAudio)
            AudioStatusText.Text = "● 开启麦克风录制（结束合成时可能需几秒钟）";
    }

    private void SystemAudioRecord_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.RecordSystemAudio = ChkSystemAudioRecord.IsChecked == true;
        SaveSettings();
    }

    // ── 摄像头人像 ─────────────────────────────────
    private async Task LoadWebcamDevicesAsync()
    {
        try
        {
            var devices = await Task.Run(() => WebcamCapture.EnumerateDevices()).ConfigureAwait(true);
            _loadingSettings = true;
            CboWebcamDevice.Items.Clear();
            if (devices.Count == 0)
            {
                CboWebcamDevice.Items.Add(new WebcamDeviceInfo("", "（未检测到摄像头）"));
                CboWebcamDevice.SelectedIndex = 0;
                WebcamStatusText.Text = "未检测到摄像头设备";
                WebcamStatusText.Visibility = Visibility.Visible;
            }
            else
            {
                int sel = 0;
                for (int i = 0; i < devices.Count; i++)
                {
                    CboWebcamDevice.Items.Add(devices[i]);
                    if (!string.IsNullOrEmpty(_settings.WebcamDeviceId)
                        && devices[i].Id == _settings.WebcamDeviceId)
                        sel = i;
                }
                CboWebcamDevice.SelectedIndex = sel;
                CboWebcamDevice.DisplayMemberPath = nameof(WebcamDeviceInfo.Name);
                WebcamStatusText.Visibility = Visibility.Collapsed;
            }
            _loadingSettings = false;
        }
        catch (Exception ex)
        {
            _loadingSettings = false;
            WebcamStatusText.Text = "枚举摄像头失败：" + ex.Message;
            WebcamStatusText.Visibility = Visibility.Visible;
        }
    }

    private void Webcam_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.WebcamEnabled = ChkWebcam.IsChecked == true;
        WebcamOptionsPanel.Visibility = _settings.WebcamEnabled ? Visibility.Visible : Visibility.Collapsed;
        SaveSettings();
        if (_session is { IsRecording: true })
            return;
        if (_settings.WebcamEnabled)
            _ = ShowAdjustablePreviewAsync();
        else
            ClosePipOverlay();
    }

    private void WebcamOption_Changed(object sender, RoutedEventArgs e) => OnWebcamOptionChanged();

    private void WebcamOption_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => OnWebcamOptionChanged();

    private void OnWebcamOptionChanged()
    {
        if (_loadingSettings) return;
        string previousDevice = _settings.WebcamDeviceId;
        PullWebcamSettingsFromUi();
        SaveSettings();
        if (previousDevice != _settings.WebcamDeviceId
            && _settings.WebcamEnabled
            && _session is not { IsRecording: true })
        {
            ClosePipOverlay();
            _ = ShowAdjustablePreviewAsync();
        }
    }

    private void PullWebcamSettingsFromUi()
    {
        _settings.WebcamEnabled = ChkWebcam.IsChecked == true;
        if (CboWebcamDevice.SelectedItem is WebcamDeviceInfo dev && !string.IsNullOrEmpty(dev.Id))
            _settings.WebcamDeviceId = dev.Id;
        _settings.WebcamMirror = ChkWebcamMirror.IsChecked != false;
    }

    private void ApplyWebcamSettingsToUi()
    {
        ChkWebcam.IsChecked = _settings.WebcamEnabled;
        WebcamOptionsPanel.Visibility = _settings.WebcamEnabled ? Visibility.Visible : Visibility.Collapsed;
        ChkWebcamMirror.IsChecked = _settings.WebcamMirror;
    }

    // ── 音效调节 ──────────────────────────────────
    private void SldMicVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings) return;
        _settings.MicVolume = Math.Round(e.NewValue, 1);
        MicVolText.Text = $"音量 {_settings.MicVolume:N1}×";
        ScheduleSettingsSave();
    }

    private void SldSysVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSettings) return;
        _settings.SysVolume = Math.Round(e.NewValue, 1);
        SysVolText.Text = $"音量 {_settings.SysVolume:N1}×";
        ScheduleSettingsSave();
    }

    private void MicNoiseGate_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.MicNoiseGate = ChkMicNoiseGate.IsChecked == true;
        SaveSettings();
    }

    private void BtnBassDown_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.SysBass = Math.Max(-5, _settings.SysBass - 1);
        SysBassText.Text = _settings.SysBass.ToString();
        SaveSettings();
    }

    private void BtnBassUp_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.SysBass = Math.Min(5, _settings.SysBass + 1);
        SysBassText.Text = _settings.SysBass.ToString();
        SaveSettings();
    }

    private void BtnTrebleDown_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.SysTreble = Math.Max(-5, _settings.SysTreble - 1);
        SysTrebleText.Text = _settings.SysTreble.ToString();
        SaveSettings();
    }

    private void BtnTrebleUp_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.SysTreble = Math.Min(5, _settings.SysTreble + 1);
        SysTrebleText.Text = _settings.SysTreble.ToString();
        SaveSettings();
    }

    private void RefreshColorRow()
    {
        ColorRow.Visibility = (_settings.ClickHighlight || _settings.MouseHighlight)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ColorWheel_ColorChanged(object? sender, EventArgs e)
    {
        if (ColorWheel is not { } wheel)
            return;
        _settings.ClickHighlightColor = wheel.HexValue;
        UpdateColorDot(wheel.HexValue);
    }

    private void ColorWheel_ColorCommitted(object? sender, EventArgs e)
    {
        if (ColorWheel is not { } wheel)
            return;
        _settings.ClickHighlightColor = wheel.HexValue;
        UpdateColorDot(wheel.HexValue);
        UpdatePresetSelection(wheel.HexValue);
        SaveSettings();
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string hex })
            return;
        _settings.ClickHighlightColor = hex;
        SaveSettings();
        UpdateColorDot(hex);
        UpdatePresetSelection(hex);
        ColorWheel.SetColor(hex); // 色环指示点同步
    }

    private void UpdatePresetSelection(string hex)
    {
        foreach (var btn in new[]
                 {
                     Preset1, Preset2, Preset3, Preset4,
                     Preset5, Preset6, Preset7, Preset8,
                 })
        {
            bool selected = string.Equals(btn.Tag as string, hex, StringComparison.OrdinalIgnoreCase);
            btn.BorderBrush = new System.Windows.Media.SolidColorBrush(
                selected
                    ? System.Windows.Media.Color.FromRgb(0x0F, 0x17, 0x2A) // 深色描边 = 选中
                    : System.Windows.Media.Color.FromRgb(0xE2, 0xE8, 0xF0));
            btn.BorderThickness = selected ? new Thickness(2) : new Thickness(1.5);
        }
    }

    private void ColorToggle_Click(object sender, RoutedEventArgs e)
    {
        bool expanded = ColorWheel.Visibility != Visibility.Visible;
        _settings.ColorWheelExpanded = expanded;
        SaveSettings();
        ApplyColorWheelState(expanded);
    }

    private void ApplyColorWheelState(bool expanded)
    {
        ColorWheel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ColorToggleText.Text = expanded ? "颜色 ▴" : "颜色 ▾";
    }

    private void AudioEffectToggle_Click(object sender, RoutedEventArgs e)
    {
        bool expanded = AudioEffectPanel.Visibility != Visibility.Visible;
        _settings.AudioEffectExpanded = expanded;
        SaveSettings();
        ApplyAudioEffectState(expanded);
    }

    private void ApplyAudioEffectState(bool expanded)
    {
        AudioEffectPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        AudioEffectToggleText.Text = expanded ? "音效 ▴" : "音效 ▾";
    }

    private void UpdateColorDot(string hex)
    {
        if (ColorDot is not { } dot)
            return;
        var (b, g, r) = Overlays.ClickHighlightEngine.ParseColor(hex);
        dot.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(r, g, b));
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(TxtFolder.Text))
            Process.Start(new ProcessStartInfo(TxtFolder.Text) { UseShellExecute = true });
    }

    // ── 辅助 ───────────────────────────────────────
    private void SetStatus(string text)
    {
        MainStatusText.Text = text;
        MainStatusText.ToolTip = text;
    }

    /// <summary>滑块拖动会连续触发事件；合并写盘，避免拖动时频繁序列化和替换配置文件。</summary>
    private void ScheduleSettingsSave()
    {
        if (!IsLoaded || _loadingSettings)
            return;
        _settingsSaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Tick -= SettingsSaveTimer_Tick;
        _settingsSaveTimer.Tick += SettingsSaveTimer_Tick;
        _settingsSaveTimer.Start();
    }

    private void SettingsSaveTimer_Tick(object? sender, EventArgs e)
    {
        _settingsSaveTimer?.Stop();
        SaveSettings();
    }

    private void RefreshScreens()
    {
        var screens = WinFormsScreenHelper.Screens;
        CboScreen.Items.Clear();
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            string label = s.Primary ? "主显示器" : $"显示器 {i + 1}";
            CboScreen.Items.Add($"{label}  ({s.Bounds.Width}×{s.Bounds.Height})");
        }
        CboScreen.SelectedIndex = 0;
    }

    private void LoadSettings()
    {
        _loadingSettings = true;
        _settings = AppSettings.Load();
        (_settings.Mode switch
        {
            "Region" => ModeRegion,
            "Window" => ModeWindow,
            _ => ModeFull,
        }).IsChecked = true;
        if (CboScreen.Items.Count > _settings.ScreenIndex && _settings.ScreenIndex >= 0)
            CboScreen.SelectedIndex = _settings.ScreenIndex;
        int fpsIdx = CboFps.Items.IndexOf(_settings.Fps.ToString());
        if (fpsIdx >= 0 && fpsIdx < CboFps.Items.Count)
            CboFps.SelectedIndex = fpsIdx;
        if (CboScale.Items.Count > Math.Clamp(_settings.ScaleIndex, 0, 2))
            CboScale.SelectedIndex = Math.Clamp(_settings.ScaleIndex, 0, 2);
        if (CboQuality.Items.Count > Math.Clamp(_settings.Quality, 0, 2))
            CboQuality.SelectedIndex = Math.Clamp(_settings.Quality, 0, 2);
        CboEncoder.SelectedIndex = _settings.Encoder == (int)EncoderKind.SoftwareX264 ? 2 : 0;
        TxtFolder.Text = string.IsNullOrWhiteSpace(_settings.OutputFolder)
            ? OutputFile.DefaultFolder()
            : _settings.OutputFolder;
        ChkClickHighlight.IsChecked = _settings.ClickHighlight;
        ChkMouseHighlight.IsChecked = _settings.MouseHighlight;
        ColorRow.Visibility = (_settings.ClickHighlight || _settings.MouseHighlight)
            ? Visibility.Visible : Visibility.Collapsed;
        ApplyColorWheelState(_settings.ColorWheelExpanded);
        ApplyAudioEffectState(_settings.AudioEffectExpanded);
        ColorWheel.SetColor(_settings.ClickHighlightColor);
        UpdateColorDot(_settings.ClickHighlightColor);
        UpdatePresetSelection(_settings.ClickHighlightColor);
        ChkAudioRecord.IsChecked = _settings.RecordAudio;
        ChkSystemAudioRecord.IsChecked = _settings.RecordSystemAudio;
        SldMicVolume.Value = _settings.MicVolume;
        SldSysVolume.Value = _settings.SysVolume;
        MicVolText.Text = $"音量 {_settings.MicVolume:N1}×";
        SysVolText.Text = $"音量 {_settings.SysVolume:N1}×";
        ChkMicNoiseGate.IsChecked = _settings.MicNoiseGate;
        SysBassText.Text = _settings.SysBass.ToString();
        SysTrebleText.Text = _settings.SysTreble.ToString();
        ApplyWebcamSettingsToUi();
        SldMicVolume.ValueChanged += (s, e) => SldMicVolume_ValueChanged(s, e);
        SldSysVolume.ValueChanged += (s, e) => SldSysVolume_ValueChanged(s, e);
        CboFps.SelectionChanged += (_, _) => SaveSettings();
        CboScale.SelectionChanged += (_, _) => SaveSettings();
        CboQuality.SelectionChanged += (_, _) => SaveSettings();
        SelectDuration(CboCountdown, _settings.CountdownSeconds);
        SelectDuration(CboAutoStop, _settings.AutoStopMinutes);
        CboCountdown.SelectionChanged += (_, _) => SaveSettings();
        CboAutoStop.SelectionChanged += (_, _) => SaveSettings();
        for (int i = 0; i < CboTheme.Items.Count; i++)
        {
            if (CboTheme.Items[i] is AppTheme theme && theme.Id == _settings.Theme)
            {
                CboTheme.SelectedIndex = i;
                break;
            }
        }
        ApplyTheme(AppTheme.Find(_settings.Theme));
        CboTheme.SelectionChanged += (_, _) => SaveSettings();
        UpdateSettingsMark();
        _loadingSettings = false;
        if (_settings.WebcamEnabled)
            _ = ShowAdjustablePreviewAsync();
    }

    private async Task ShowAdjustablePreviewAsync()
    {
        int generation = ++_webcamPreviewGeneration;
        if (_closing || _session is { IsRecording: true } || !_settings.WebcamEnabled)
            return;
        if (_pipOverlay != null)
        {
            if (_settings.WebcamCustomPosition)
                ApplySavedPipPlacement(_pipOverlay);
            _pipOverlay.Show();
            _pipOverlay.RestoreAndResume();
            return;
        }

        WebcamCapture? cam = null;
        try
        {
            string? deviceId = string.IsNullOrWhiteSpace(_settings.WebcamDeviceId) ? null : _settings.WebcamDeviceId;
            cam = await Task.Run(() =>
            {
                var wc = new WebcamCapture();
                wc.Start(deviceId);
                return wc;
            }).ConfigureAwait(true);
            if (generation != _webcamPreviewGeneration
                || _closing || !_settings.WebcamEnabled || _session is { IsRecording: true }
                || _pipOverlay != null)
            {
                cam.Dispose();
                return;
            }
            _previewWebcam = cam;
            cam = null;
            _pipOverlay = new PipOverlayWindow(_previewWebcam);
            _pipOverlay.Closed += OnPipOverlayClosed;
            _pipOverlay.GeometryCommitted += (_, _) => SavePipGeometry();
            if (_settings.WebcamCustomPosition)
                ApplySavedPipPlacement(_pipOverlay);
            else
                PlaceDefaultPreview(_pipOverlay);
            _pipOverlay.Show();
            _pipOverlay.RestoreAndResume();
            WebcamStatusText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            try { cam?.Dispose(); } catch { /* ignore */ }
            if (generation != _webcamPreviewGeneration || _closing || !_settings.WebcamEnabled)
                return;
            WebcamStatusText.Text = "预览打开失败：" + ex.Message;
            WebcamStatusText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>还没拖过时，预览放在画面右下，大约五分之一宽。</summary>
    private void PlaceDefaultPreview(PipOverlayWindow overlay)
    {
        if (!TryGetAnchorScreenDip(overlay, out double sx, out double sy, out double sw, out double sh))
            return;
        double w = Math.Max(160, sw * 0.22);
        double h = Math.Max(120, sh * 0.22);
        overlay.Width = w;
        overlay.Height = h;
        overlay.Left = sx + sw - w - 24;
        overlay.Top = sy + sh - h - 24;
    }

    private void OnPipOverlayClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _pipOverlay))
            return;
        _webcamPreviewGeneration++;
        _pipOverlay = null;
        if (_session is { IsRecording: true })
            return;
        DisposePreviewWebcam();
    }

    /// <summary>关闭预览窗口并释放共享摄像头。录制进行中不要调用。</summary>
    private void ClosePipOverlay()
    {
        _webcamPreviewGeneration++;
        var overlay = _pipOverlay;
        _pipOverlay = null;
        if (overlay != null)
        {
            try { overlay.Close(); } catch { /* ignore */ }
        }
        DisposePreviewWebcam();
    }

    private void DisposePreviewWebcam()
    {
        var cam = _previewWebcam;
        _previewWebcam = null;
        try { cam?.Dispose(); } catch { /* ignore */ }
    }

    private void SavePipGeometry()
    {
        if (_pipOverlay == null || _closing)
            return;
        if (!TryGetAnchorScreenDip(_pipOverlay, out double sx, out double sy, out double sw, out double sh))
            return;

        double sizeW = Math.Clamp(_pipOverlay.Width / sw, 0.05, 1);
        double sizeH = Math.Clamp(_pipOverlay.Height / sh, 0.05, 1);
        double posX = Math.Clamp((_pipOverlay.Left - sx) / sw, 0, 1 - sizeW);
        double posY = Math.Clamp((_pipOverlay.Top - sy) / sh, 0, 1 - sizeH);

        _settings.WebcamCustomPosition = true;
        _settings.WebcamPosX = posX;
        _settings.WebcamPosY = posY;
        _settings.WebcamSizeW = sizeW;
        _settings.WebcamSizeH = sizeH;
        try { _settings.Save(); } catch { /* 配置写失败不影响预览 */ }
    }

    private void ApplySavedPipPlacement(PipOverlayWindow overlay)
    {
        if (!_settings.WebcamCustomPosition)
            return;
        if (!TryGetAnchorScreenDip(overlay, out double sx, out double sy, out double sw, out double sh))
            return;

        double w = Math.Max(80, Math.Clamp(_settings.WebcamSizeW, 0.05, 1) * sw);
        double h = Math.Max(60, Math.Clamp(_settings.WebcamSizeH, 0.05, 1) * sh);
        overlay.Width = w;
        overlay.Height = h;
        overlay.Left = sx + Math.Clamp(_settings.WebcamPosX, 0, 1) * sw;
        overlay.Top = sy + Math.Clamp(_settings.WebcamPosY, 0, 1) * sh;
    }

    /// <summary>预览坐标相对当前选中的显示器（与成片里的比例一致）。</summary>
    private bool TryGetAnchorScreenDip(Window overlay, out double sx, out double sy, out double sw, out double sh)
    {
        sx = sy = 0;
        sw = sh = 0;
        double dpiX = 1, dpiY = 1;
        try
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(overlay);
            if (dpi.DpiScaleX > 0) dpiX = dpi.DpiScaleX;
            if (dpi.DpiScaleY > 0) dpiY = dpi.DpiScaleY;
        }
        catch { /* 用 96 DPI */ }

        var screens = WinFormsScreenHelper.Screens;
        if (screens.Length == 0)
            return false;
        int index = Math.Clamp(_settings.ScreenIndex, 0, screens.Length - 1);
        var bounds = screens[index].Bounds;
        sx = bounds.X / dpiX;
        sy = bounds.Y / dpiY;
        sw = bounds.Width / dpiX;
        sh = bounds.Height / dpiY;
        return sw > 2 && sh > 2;
    }

    private void SaveSettings()
    {
        if (!IsLoaded || _loadingSettings)
            return;
        _settings.Mode = ModeWindow.IsChecked == true ? "Window"
            : ModeRegion.IsChecked == true ? "Region" : "FullScreen";
        _settings.ScreenIndex = CboScreen.SelectedIndex;
        _settings.Encoder = CboEncoder.SelectedIndex == 2
            ? (int)EncoderKind.SoftwareX264
            : (int)EncoderKind.Auto;
        _settings.Fps = int.Parse((string)(CboFps.SelectedItem ?? "30"));
        _settings.ScaleIndex = CboScale.SelectedIndex;
        _settings.Quality = CboQuality.SelectedIndex;
        _settings.CountdownSeconds = SelectedDuration(CboCountdown);
        _settings.AutoStopMinutes = SelectedDuration(CboAutoStop);
        string themeId = CboTheme.SelectedItem is AppTheme selectedTheme ? selectedTheme.Id : "starry";
        if (_settings.Theme != themeId)
        {
            _settings.Theme = themeId;
            ApplyTheme(AppTheme.Find(themeId));
        }
        _settings.OutputFolder = TxtFolder.Text.Trim();
        _settings.RecordAudio = ChkAudioRecord.IsChecked == true;
        _settings.RecordSystemAudio = ChkSystemAudioRecord.IsChecked == true;
        PullWebcamSettingsFromUi();
        _settings.Save();
        UpdateSettingsMark();
    }

    private void ApplyTheme(AppTheme theme)
    {
        foreach (var pair in theme.Colors)
        {
            if (Resources[pair.Key] is not SolidColorBrush brush)
                continue;
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(pair.Value);
            if (brush.IsFrozen)
                Resources[pair.Key] = new SolidColorBrush(color);
            else
                brush.Color = color;
        }
        HudBg.Opacity = theme.HudOpacity;
    }

    private void UpdateSettingsMark()
    {
        bool active = SelectedDuration(CboCountdown) > 0 || SelectedDuration(CboAutoStop) > 0;
        SettingsMark.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void AddDurationChoice(System.Windows.Controls.ComboBox box, string label, int value)
        => box.Items.Add(new DurationChoice(label, value));

    private static int SelectedDuration(System.Windows.Controls.ComboBox box)
        => box.SelectedItem is DurationChoice choice ? choice.Value : 0;

    private static void SelectDuration(System.Windows.Controls.ComboBox box, int value)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is DurationChoice choice && choice.Value == value)
            {
                box.SelectedIndex = i;
                return;
            }
        }
        box.SelectedIndex = 0;
    }

    /// <summary>录制开始前的全屏倒计时。点窗口或再按一次 F9 会取消。</summary>
    private async Task<bool> RunCountdownAsync(int seconds)
    {
        if (seconds <= 0)
            return true;

        _countdownCts = new CancellationTokenSource();
        var token = _countdownCts.Token;
        var win = new CountdownWindow();
        win.CancelRequested += (_, _) => _countdownCts?.Cancel();
        PlaceOnSelectedScreen(win, 220, 220);
        win.Show();
        try
        {
            for (int i = seconds; i >= 1; i--)
            {
                win.SetNumber(i);
                await Task.Delay(1000, token).ConfigureAwait(true);
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            try { win.Close(); } catch { /* 窗口可能已经关掉 */ }
            _countdownCts.Dispose();
            _countdownCts = null;
        }
    }

    private void PlaceOnSelectedScreen(Window win, double width, double height)
    {
        var screens = WinFormsScreenHelper.Screens;
        if (screens.Length == 0)
            return;
        int index = Math.Clamp(CboScreen.SelectedIndex < 0 ? 0 : CboScreen.SelectedIndex, 0, screens.Length - 1);
        var bounds = screens[index].Bounds;
        double dpi = 1;
        try
        {
            var scale = VisualTreeHelper.GetDpi(this);
            if (scale.DpiScaleX > 0)
                dpi = scale.DpiScaleX;
        }
        catch
        {
            // 还没挂上可视树时按 96 DPI
        }
        win.Left = bounds.X / dpi + (bounds.Width / dpi - width) / 2;
        win.Top = bounds.Y / dpi + (bounds.Height / dpi - height) / 2;
    }

    private void StartAutoStop()
    {
        StopAutoStop();
        if (_autoStopMinutes <= 0 || _session == null)
            return;
        var limit = TimeSpan.FromMinutes(_autoStopMinutes);
        var session = _session;
        _autoStopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _autoStopTimer.Tick += (_, _) =>
        {
            if (!ReferenceEquals(_session, session) || !session.IsRecording)
            {
                StopAutoStop();
                return;
            }
            if (session.IsPaused)
                return;
            if (session.RecordedDuration >= limit)
            {
                StopAutoStop();
                session.RequestStop();
                UpdateTrayText("正在保存…");
            }
        };
        _autoStopTimer.Start();
    }

    private void StopAutoStop()
    {
        _autoStopTimer?.Stop();
        _autoStopTimer = null;
    }
}

file class DurationChoice(string label, int value)
{
    public string Label { get; } = label;
    public int Value { get; } = value;
    public override string ToString() => Label;
}

/// <summary>开始录制前浮在画面中央的倒计时。</summary>
file sealed class CountdownWindow : Window
{
    private readonly System.Windows.Controls.TextBlock _number;
    public event EventHandler? CancelRequested;

    public CountdownWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = true;
        Width = 220;
        Height = 220;
        ResizeMode = ResizeMode.NoResize;
        _number = new System.Windows.Controls.TextBlock
        {
            FontFamily = new System.Windows.Media.FontFamily("Times New Roman"),
            FontSize = 92,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x67, 0xE8, 0xF9)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        };
        Content = new System.Windows.Controls.Border
        {
            CornerRadius = new CornerRadius(28),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE6, 0x05, 0x07, 0x0C)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x22, 0xD3, 0xEE)),
            BorderThickness = new Thickness(2),
            Child = _number,
        };
        MouseLeftButtonDown += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                CancelRequested?.Invoke(this, EventArgs.Empty);
        };
    }

    public void SetNumber(int seconds) => _number.Text = seconds.ToString();
}

/// <summary>WPF 里枚举显示器仍借 WinForms 的 Screen。</summary>
internal static class WinFormsScreenHelper
{
    public static System.Windows.Forms.Screen[] Screens => System.Windows.Forms.Screen.AllScreens;
}
