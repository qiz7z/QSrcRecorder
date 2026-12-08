using System;
using System.IO;
using System.Text.Json;

namespace ScreenRecorder.Settings;

public sealed class AppSettings
{
    public string Mode { get; set; } = "FullScreen";
    public int ScreenIndex { get; set; }
    public int Fps { get; set; } = 30;
    public int ScaleIndex { get; set; } = 0;  // 0=100% 1=75% 2=50%
    public int Quality { get; set; } = 1;     // QualityPreset 下标
    public int Encoder { get; set; } = 0;     // EncoderKind 下标
    /// <summary>开始前倒计时秒数。0 表示关闭，点录制后立即开始。</summary>
    public int CountdownSeconds { get; set; }
    /// <summary>录满多少分钟后自动停止。0 表示一直录到手动停止。</summary>
    public int AutoStopMinutes { get; set; }
    /// <summary>界面主题：starry 星空 / daylight 白昼 / dusk 暮色。</summary>
    public string Theme { get; set; } = "starry";
    public string OutputFolder { get; set; } = "";
    /// <summary>录制时显示鼠标点击高亮光圈。</summary>
    public bool ClickHighlight { get; set; } = true;
    /// <summary>点击高亮光圈颜色（#RRGGBB）。</summary>
    public string ClickHighlightColor { get; set; } = "#DC2626";
    /// <summary>录制时鼠标周围常驻半透明跟随圆。</summary>
    public bool MouseHighlight { get; set; } = true;
    /// <summary>颜色选择色环是否展开。</summary>
    public bool ColorWheelExpanded { get; set; }
    /// <summary>同时录制麦克风声音（音频单独合成，需几秒钟处理时间）。</summary>
    public bool RecordAudio { get; set; }
    /// <summary>同时录制系统声音（WASAPI 回环）。与麦克风独立合成。</summary>
    public bool RecordSystemAudio { get; set; }
    /// <summary>麦克风音量倍率（0.1 ~ 5.0，默认 1.0）。</summary>
    public double MicVolume { get; set; } = 1.0;
    /// <summary>系统声音音量倍率（0.1 ~ 5.0，默认 1.0）。</summary>
    public double SysVolume { get; set; } = 1.0;
    /// <summary>麦克风降噪门（过滤低于阈值的环境噪音）。</summary>
    public bool MicNoiseGate { get; set; }
    /// <summary>音效调节面板是否展开。</summary>
    public bool AudioEffectExpanded { get; set; }
    /// <summary>系统声音低音增强（-5 ~ +5 dB，默认 0）。</summary>
    public int SysBass { get; set; }
    /// <summary>系统声音高音增强（-5 ~ +5 dB，默认 0）。</summary>
    public int SysTreble { get; set; }
    /// <summary>录制时在成片叠摄像头人像（画中画）。</summary>
    public bool WebcamEnabled { get; set; }
    /// <summary>摄像头设备 Id（空=默认第一台）。</summary>
    public string WebcamDeviceId { get; set; } = "";
    /// <summary>画中画角落：TopLeft / TopRight / BottomLeft / BottomRight。</summary>
    public string WebcamCorner { get; set; } = "BottomRight";
    /// <summary>画中画大小：0 小 / 1 中 / 2 大。</summary>
    public int WebcamSizeIndex { get; set; } = 1;
    /// <summary>摄像头画面水平镜像。</summary>
    public bool WebcamMirror { get; set; } = true;
    /// <summary>画中画使用自定义位置（true）还是预设角落（false）。</summary>
    public bool WebcamCustomPosition { get; set; }
    /// <summary>画中画左上角 X 相对屏幕宽度的比例（0~1），自定义模式下有效。</summary>
    public double WebcamPosX { get; set; } = 0.75;
    /// <summary>画中画左上角 Y 相对屏幕高度的比例（0~1），自定义模式下有效。</summary>
    public double WebcamPosY { get; set; } = 0.75;
    /// <summary>画中画宽度相对屏幕宽度的比例（0~1），自定义模式下有效。</summary>
    public double WebcamSizeW { get; set; } = 0.22;
    /// <summary>画中画高度相对屏幕高度的比例（0~1），自定义模式下有效。</summary>
    public double WebcamSizeH { get; set; } = 0.16;

    private static string FolderPath
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QSrcRecorder");

    private static string LegacyFolderPath
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenRecorder");

    private static string FilePath => Path.Combine(FolderPath, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Normalize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings());

            // 软件曾用名 ScreenRecorder：迁移旧配置，保留用户已有的选择
            string legacy = Path.Combine(LegacyFolderPath, "settings.json");
            if (File.Exists(legacy))
            {
                var old = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(legacy));
                if (old != null)
                {
                    old = Normalize(old);
                    old.Save();
                    return old;
                }
            }
        }
        catch
        {
            // 配置损坏时用默认值
        }
        return new AppSettings();
    }

    private static AppSettings Normalize(AppSettings s)
    {
        s.ScreenIndex = Math.Max(0, s.ScreenIndex);
        s.Fps = s.Fps is 24 or 30 or 60 ? s.Fps : 30;
        s.ScaleIndex = Math.Clamp(s.ScaleIndex, 0, 2);
        s.Quality = Math.Clamp(s.Quality, 0, 2);
        s.Encoder = s.Encoder == 1 ? 1 : 0;
        s.CountdownSeconds = s.CountdownSeconds is 0 or 3 or 5 or 10 ? s.CountdownSeconds : 0;
        s.AutoStopMinutes = s.AutoStopMinutes is 0 or 1 or 5 or 10 or 30 or 60 ? s.AutoStopMinutes : 0;
        s.Theme = s.Theme is "starry" or "daylight" or "dusk" ? s.Theme : "starry";
        s.MicVolume = ClampFinite(s.MicVolume, 1.0, 0.1, 5.0);
        s.SysVolume = ClampFinite(s.SysVolume, 1.0, 0.1, 5.0);
        s.SysBass = Math.Clamp(s.SysBass, -5, 5);
        s.SysTreble = Math.Clamp(s.SysTreble, -5, 5);
        s.WebcamSizeIndex = Math.Clamp(s.WebcamSizeIndex, 0, 2);
        s.WebcamPosX = ClampFinite(s.WebcamPosX, 0.75, 0, 1);
        s.WebcamPosY = ClampFinite(s.WebcamPosY, 0.75, 0, 1);
        s.WebcamSizeW = ClampFinite(s.WebcamSizeW, 0.22, 0.05, 1);
        s.WebcamSizeH = ClampFinite(s.WebcamSizeH, 0.16, 0.05, 1);
        if (string.IsNullOrWhiteSpace(s.ClickHighlightColor))
            s.ClickHighlightColor = "#DC2626";
        return s;
    }

    private static double ClampFinite(double value, double fallback, double min, double max)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            string temp = Path.Combine(FolderPath, $"settings.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, JsonSerializer.Serialize(Normalize(this), new JsonSerializerOptions { WriteIndented = true }));
            try
            {
                if (File.Exists(FilePath))
                    File.Replace(temp, FilePath, null);
                else
                    File.Move(temp, FilePath);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        catch
        {
            // 保存失败不影响使用
        }
    }
}
