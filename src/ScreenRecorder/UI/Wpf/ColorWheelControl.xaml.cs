using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenRecorder.UI.Wpf;

/// <summary>
/// HSV 色环选择器：色环选色相+饱和度，右侧亮度条调明暗，实时预览与 hex 同步。
/// 自绘 WriteableBitmap 渲染，无第三方依赖。
/// </summary>
public partial class ColorWheelControl : System.Windows.Controls.UserControl
{
    private const int DisplaySize = 100;
    private const int Scale = 3;
    private const int WheelSize = DisplaySize * Scale;

    private WriteableBitmap? _wheel;
    private double _hue;         // 0-360
    private double _sat;         // 0-1
    private double _value;       // 0-1
    private bool _draggingWheel;
    private bool _draggingBrightness;

    public event EventHandler? ColorChanged;
    /// <summary>松手后再通知外部保存，避免拖动时每个像素都写一次配置。</summary>
    public event EventHandler? ColorCommitted;

    private byte[]? _straight;
    private int _stride;
    private bool _valueApplyQueued;
    private readonly SolidColorBrush _liveBrush = new();

    public ColorWheelControl()
    {
        InitializeComponent();
        _value = 1.0;
        Loaded += (_, _) => UpdateIndicator();
        PreviewBox.Fill = _liveBrush;
        BrightnessThumb.Fill = _liveBrush;
        EnsureBase();
        ApplyValue();
        UpdateBrightnessBar();
        UpdatePreview();
    }

    /// <summary>设置当前颜色（外部恢复设置时调用）。</summary>
    public void SetColor(string hex)
    {
        var (b, g, r) = Overlays.ClickHighlightEngine.ParseColor(hex);
        RgbToHsv(r, g, b, out _hue, out _sat, out _value);
        ApplyValue();
        UpdateBrightnessBar();
        UpdatePreview();
        UpdateIndicator();
    }

    public string HexValue
    {
        get
        {
            var (r, g, b) = HsvToRgb(_hue, _sat, _value);
            return $"#{r:X2}{g:X2}{b:X2}";
        }
    }

    // ── 色环渲染 ────────────────────────────────
    /// <summary>色环本身只跟色相和饱和度有关，亮度用缓存相乘，避免拖动时重算。</summary>
    private void EnsureBase()
    {
        if (_straight != null)
            return;
        _wheel = new WriteableBitmap(WheelSize, WheelSize, 96, 96, PixelFormats.Pbgra32, null);
        _stride = _wheel.BackBufferStride;
        _straight = new byte[_stride * WheelSize];
        double cx = (WheelSize - 1) / 2.0, cy = (WheelSize - 1) / 2.0;
        double outerR = WheelSize / 2.0 - 1.25;
        for (int y = 0; y < WheelSize; y++)
        {
            int row = y * _stride;
            for (int x = 0; x < WheelSize; x++)
            {
                double dx = x - cx, dy = y - cy;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                int i = row + x * 4;
                double coverage = outerR - dist + 0.85;
                if (coverage <= 0)
                    continue;
                double sat = Math.Clamp(dist / outerR, 0, 1);
                double hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                if (hue < 0)
                    hue += 360.0;
                var (r, g, b) = HsvToRgb(hue, sat, 1.0);
                _straight[i] = b;
                _straight[i + 1] = g;
                _straight[i + 2] = r;
                _straight[i + 3] = (byte)(Math.Min(1.0, coverage) * 255);
            }
        }
        WheelImage.Source = _wheel;
    }

    private void ApplyValue()
    {
        if (_wheel == null || _straight == null)
            return;
        _wheel.Lock();
        unsafe
        {
            byte* dst = (byte*)_wheel.BackBuffer;
            double v = _value;
            for (int i = 0; i < _straight.Length; i += 4)
            {
                byte a = _straight[i + 3];
                dst[i] = (byte)(_straight[i] * v * a / 255);
                dst[i + 1] = (byte)(_straight[i + 1] * v * a / 255);
                dst[i + 2] = (byte)(_straight[i + 2] * v * a / 255);
                dst[i + 3] = a;
            }
        }
        _wheel.AddDirtyRect(new Int32Rect(0, 0, WheelSize, WheelSize));
        _wheel.Unlock();
    }

    private void QueueApplyValue()
    {
        if (_valueApplyQueued)
            return;
        _valueApplyQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _valueApplyQueued = false;
            ApplyValue();
        }, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void UpdateIndicator()
    {
        double size = WheelHost.ActualWidth > 1 ? WheelHost.ActualWidth : DisplaySize;
        double cx = size / 2.0, cy = size / 2.0;
        double outerR = size / 2.0 - 1;
        double angle = _hue * Math.PI / 180.0;
        double radius = Math.Clamp(_sat, 0, 1) * outerR;
        double ix = cx + Math.Cos(angle) * radius;
        double iy = cy + Math.Sin(angle) * radius;
        Canvas.SetLeft(WheelThumb, ix - WheelThumb.Width / 2);
        Canvas.SetTop(WheelThumb, iy - WheelThumb.Height / 2);
    }

    // ── 亮度条 ──────────────────────────────────
    private void UpdateBrightnessBar()
    {
        var (r, g, b) = HsvToRgb(_hue, _sat, 1.0);
        var top = System.Windows.Media.Color.FromRgb(r, g, b);
        var grad = new LinearGradientBrush(top, Colors.Black, 90.0);
        BrightnessGradient.Background = grad;

        double track = (BrightnessHost.ActualHeight > 1 ? BrightnessHost.ActualHeight : DisplaySize) - BrightnessThumb.Height;
        BrightnessThumb.Margin = new Thickness(0, (1.0 - _value) * track, 0, 0);
    }

    private void UpdatePreview()
    {
        var (r, g, b) = HsvToRgb(_hue, _sat, _value);
        _liveBrush.Color = System.Windows.Media.Color.FromRgb(r, g, b);
        HexText.Text = $"#{r:X2}{g:X2}{b:X2}";
    }

    private void NotifyChanged()
    {
        UpdatePreview();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── 鼠标交互 ────────────────────────────────
    private void Wheel_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingWheel = true;
        WheelHost.CaptureMouse();
        PickWheel(e.GetPosition(WheelHost));
    }

    private void Wheel_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_draggingWheel)
            PickWheel(e.GetPosition(WheelHost));
    }

    private void Wheel_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _draggingWheel = false;
        WheelHost.ReleaseMouseCapture();
        ColorCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void PickWheel(System.Windows.Point pos)
    {
        double cx = WheelImage.ActualWidth / 2.0;
        double cy = WheelImage.ActualHeight / 2.0;
        double outerR = Math.Min(cx, cy) - 1;
        double dx = pos.X - cx, dy = pos.Y - cy;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist > outerR && dist > 0)
        {
            dx *= outerR / dist;
            dy *= outerR / dist;
            dist = outerR;
        }

        _hue = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        if (_hue < 0)
            _hue += 360.0;
        _sat = Math.Min(1.0, dist / outerR);
        UpdateIndicator();
        UpdateBrightnessBar();
        NotifyChanged();
    }

    private void Brightness_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingBrightness = true;
        BrightnessHost.CaptureMouse();
        PickBrightness(e.GetPosition(BrightnessGradient));
    }

    private void Brightness_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_draggingBrightness)
            PickBrightness(e.GetPosition(BrightnessGradient));
    }

    private void Brightness_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _draggingBrightness = false;
        BrightnessHost.ReleaseMouseCapture();
        ApplyValue();
        ColorCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void PickBrightness(System.Windows.Point pos)
    {
        double h = BrightnessGradient.ActualHeight;
        if (h <= 0)
            return;
        _value = Math.Clamp(1.0 - pos.Y / h, 0.0, 1.0);
        UpdateBrightnessBar();
        QueueApplyValue();
        NotifyChanged();
    }

    // ── HSV ↔ RGB（全 0-255 分量） ──────────────
    private static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double delta = max - min;
        v = max;
        s = max == 0 ? 0 : delta / max;

        if (delta == 0)
        {
            h = 0;
        }
        else if (max == rd)
        {
            h = 60.0 * (((gd - bd) / delta) % 6.0);
        }
        else if (max == gd)
        {
            h = 60.0 * (((bd - rd) / delta) + 2.0);
        }
        else
        {
            h = 60.0 * (((rd - gd) / delta) + 4.0);
        }
        if (h < 0)
            h += 360.0;
    }
}
