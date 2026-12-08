using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color; // 这个工程同时引用了 WinForms，不写别名就和 System.Drawing.Color 撞名

namespace ScreenRecorder.UI.Wpf;

/// <summary>
/// 带一圈柔光的卡片边框，用来代替 DropShadowEffect。
///
/// 阴影特效的坑：卡片里任何东西一变（悬停变色、展开、拖滑块），WPF 都要把整张卡片重画一遍，
/// 再重算一次模糊。在 Intel 核显 + D3D9 驱动的机器上这一下要十几到几十毫秒的 CPU，
/// 鼠标每划过一个控件就触发一次，界面看上去就是一顿一顿的。
///
/// 这里改成在 OnRender 里直接画：卡片轮廓底下铺一层淡淡的光色，外面再画十几圈由深到浅的圆角描边。
/// 都是普通的矢量图形，卡片里的内容怎么变都不会让它重画。亮度按高斯分布算（见 GlowFalloff），观感和原来的模糊阴影一致。
/// </summary>
public class GlowBorder : Border
{
    /// <summary>光晕分成这么多圈，相邻两圈亮度只差几个千分位，看不出台阶。</summary>
    private const int Bands = 14;

    public static readonly DependencyProperty GlowColorProperty = DependencyProperty.Register(
        nameof(GlowColor), typeof(Color), typeof(GlowBorder),
        new FrameworkPropertyMetadata(Colors.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlowRadiusProperty = DependencyProperty.Register(
        nameof(GlowRadius), typeof(double), typeof(GlowBorder),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlowOpacityProperty = DependencyProperty.Register(
        nameof(GlowOpacity), typeof(double), typeof(GlowBorder),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>光的颜色。</summary>
    public Color GlowColor
    {
        get => (Color)GetValue(GlowColorProperty);
        set => SetValue(GlowColorProperty, value);
    }

    /// <summary>光向外延伸的距离（和原来 DropShadowEffect.BlurRadius 的含义一致）。</summary>
    public double GlowRadius
    {
        get => (double)GetValue(GlowRadiusProperty);
        set => SetValue(GlowRadiusProperty, value);
    }

    /// <summary>光的浓度，0 ~ 1。</summary>
    public double GlowOpacity
    {
        get => (double)GetValue(GlowOpacityProperty);
        set => SetValue(GlowOpacityProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        DrawGlow(dc);
        // 先画光，再让 Border 画自己的底色和描边，光才会像原来一样垫在卡片底下
        base.OnRender(dc);
    }

    private void DrawGlow(DrawingContext dc)
    {
        if (GlowRadius <= 0 || GlowOpacity <= 0 || GlowColor.A == 0 || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        // 光的浓度跟卡片自己有多“实”有关：半透明的卡片，投出来的光也淡
        double opacity = Background is SolidColorBrush solid ? solid.Color.A / 255.0 : 1.0;
        if (opacity <= 0)
            return;

        double radius = CornerRadius.TopLeft;
        byte r = GlowColor.R, g = GlowColor.G, b = GlowColor.B;

        // 卡片轮廓底下那层：原来模糊阴影在卡片范围内也是有的，隔着半透明底色透出来一点光色
        const double MinimumAlpha = 1.0 / 510.0; // 不到半个色阶就别画了
        double fillAlpha = GlowOpacity * opacity;
        if (fillAlpha >= MinimumAlpha)
        {
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb((byte)Math.Round(fillAlpha * 255), r, g, b)), null,
                new Rect(0, 0, ActualWidth, ActualHeight), radius, radius);
        }

        double band = GlowRadius / Bands;
        // 从外往里画，相邻两圈稍微叠一点，缝里不会露出底色
        for (int i = Bands; i >= 1; i--)
        {
            double distance = (i - 0.5) * band; // 这一圈的中心线离卡片边缘多远
            double alpha = GlowFalloff.Intensity(distance, GlowRadius, opacity) * GlowOpacity;
            if (alpha < MinimumAlpha)
                continue;
            double grow = distance;
            var rect = new Rect(-grow, -grow, ActualWidth + 2 * grow, ActualHeight + 2 * grow);
            // 描边以矩形轮廓为中心线向两侧展开
            dc.DrawRoundedRectangle(
                null,
                new System.Windows.Media.Pen(
                    new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), r, g, b)), band + 0.6),
                rect, radius + grow, radius + grow);
        }
    }
}
