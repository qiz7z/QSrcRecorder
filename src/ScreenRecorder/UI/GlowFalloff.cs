using System;

namespace ScreenRecorder.UI;

/// <summary>卡片光晕的亮度曲线。纯算法，不依赖 WPF，方便单测。</summary>
public static class GlowFalloff
{
    /// <summary>
    /// 算出离卡片边缘 distance（DIP）处光该有多浓（0 ~ 1）。
    /// </summary>
    /// <param name="distance">离卡片边缘多远。</param>
    /// <param name="radius">光向外延伸的距离（同 DropShadowEffect.BlurRadius）。</param>
    /// <param name="opacity">发光体自己的不透明度：原来阴影是卡片轮廓的模糊，半透明的卡片投出来的光也淡。</param>
    public static double Intensity(double distance, double radius, double opacity)
    {
        if (radius <= 0 || opacity <= 0 || distance < 0 || distance >= radius)
            return 0;
        // 模糊是 σ = radius / 3 的高斯模糊；离边缘越远，剩在那里的光越少
        double sigma = radius / 3.0;
        return opacity * NormalTail(distance / sigma);
    }

    /// <summary>标准正态分布落在 x 之外的比例 Q(x) = erfc(x / √2) / 2。绝对误差小于 1.5e-7。</summary>
    public static double NormalTail(double x)
    {
        // Q(x) = erfc(x / sqrt(2)) / 2。erf 近似的输入要先除以 sqrt(2)。
        bool negative = x < 0;
        x = Math.Abs(x) / Math.Sqrt(2.0);
        double t = 1.0 / (1.0 + 0.3275911 * x);
        double erf = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592)
            * t * Math.Exp(-x * x);
        double tail = (1.0 - erf) / 2.0;
        return negative ? 1.0 - tail : tail;
    }
}
