using System.Collections.Generic;
using System.Linq;

namespace ScreenRecorder.UI.Wpf;

/// <summary>主界面三套配色。改的是窗口资源里的画刷，界面会跟着变。</summary>
internal sealed class AppTheme
{
    public string Id { get; }
    public string Label { get; }
    public double HudOpacity { get; }
    public IReadOnlyDictionary<string, string> Colors { get; }

    private AppTheme(string id, string label, double hudOpacity, IReadOnlyDictionary<string, string> colors)
    {
        Id = id;
        Label = label;
        HudOpacity = hudOpacity;
        Colors = colors;
    }

    public override string ToString() => Label;

    public static IReadOnlyList<AppTheme> All { get; } = new[]
    {
        new AppTheme("starry", "星空", 1, new Dictionary<string, string>
        {
            ["WindowBg"] = "#05070C",
            ["CaptionBg"] = "#F205070C",
            ["CaptionFg"] = "#E7F6FF",
            ["CaptionHover"] = "#1A22D3EE",
            ["FrameBorder"] = "#3322D3EE",
            ["TextPrimary"] = "#E7F6FF",
            ["TextSecondary"] = "#9FB6C9",
            ["TextTertiary"] = "#6E879C",
            ["Brand"] = "#22D3EE",
            ["BrandHover"] = "#67E8F9",
            ["Accent"] = "#22D3EE",
            ["AccentSubtle"] = "#142833",
            ["CardBorder"] = "#5538E8FF",
            ["FieldBorder"] = "#334155",
            ["FieldBg"] = "#CC0C141C",
            ["HoverBg"] = "#E014222C",
            ["Panel"] = "#C00B1016",
            ["PopupBg"] = "#F0101820",
            ["ModeCardBg"] = "#B010161E",
            ["ModeChipBg"] = "#122028",
            ["ModeChipOn"] = "#134E4A",
            ["CheckBg"] = "#0C141C",
            ["RecordBg"] = "#D00B1218",
            ["RecordHover"] = "#E0122430",
            ["RecordPressed"] = "#E0061018",
            ["RecordFg"] = "#E7F6FF",
            ["Chevron"] = "#94A3B8",
        }),
        new AppTheme("daylight", "白昼", 0, new Dictionary<string, string>
        {
            ["WindowBg"] = "#F3F7FB",
            ["CaptionBg"] = "#F7FBFF",
            ["CaptionFg"] = "#102033",
            ["CaptionHover"] = "#D6E8F5",
            ["FrameBorder"] = "#B7D4EA",
            ["TextPrimary"] = "#102033",
            ["TextSecondary"] = "#3E5670",
            ["TextTertiary"] = "#5C738A",
            ["Brand"] = "#0369A1",
            ["BrandHover"] = "#0284C7",
            ["Accent"] = "#0369A1",
            ["AccentSubtle"] = "#E0F2FE",
            ["CardBorder"] = "#9EC5DE",
            ["FieldBorder"] = "#C5D2DE",
            ["FieldBg"] = "#FFFFFFFF",
            ["HoverBg"] = "#E7F1F8",
            ["Panel"] = "#F7FBFF",
            ["PopupBg"] = "#FFFFFFF5",
            ["ModeCardBg"] = "#F7FBFF",
            ["ModeChipBg"] = "#E8F2F8",
            ["ModeChipOn"] = "#BAE6FD",
            ["CheckBg"] = "#FFFFFF",
            ["RecordBg"] = "#0369A1",
            ["RecordHover"] = "#0284C7",
            ["RecordPressed"] = "#075985",
            ["RecordFg"] = "#F8FBFF",
            ["Chevron"] = "#5C738A",
        }),
        new AppTheme("dusk", "暮色", 0.45, new Dictionary<string, string>
        {
            ["WindowBg"] = "#14111F",
            ["CaptionBg"] = "#F014111F",
            ["CaptionFg"] = "#F4E9FF",
            ["CaptionHover"] = "#332E1060",
            ["FrameBorder"] = "#446C5CE7",
            ["TextPrimary"] = "#F4E9FF",
            ["TextSecondary"] = "#C4B5D6",
            ["TextTertiary"] = "#8E80A8",
            ["Brand"] = "#A78BFA",
            ["BrandHover"] = "#DDD6FE",
            ["Accent"] = "#C4B5FD",
            ["AccentSubtle"] = "#2A2140",
            ["CardBorder"] = "#668C7CFF",
            ["FieldBorder"] = "#4C3F66",
            ["FieldBg"] = "#CC1C1730",
            ["HoverBg"] = "#E0282144",
            ["Panel"] = "#C0161224",
            ["PopupBg"] = "#F0181428",
            ["ModeCardBg"] = "#B0181428",
            ["ModeChipBg"] = "#241C38",
            ["ModeChipOn"] = "#4C1D95",
            ["CheckBg"] = "#1C1730",
            ["RecordBg"] = "#D01E1630",
            ["RecordHover"] = "#E02A2048",
            ["RecordPressed"] = "#E0120C20",
            ["RecordFg"] = "#F4E9FF",
            ["Chevron"] = "#A89BB8",
        }),
    };

    public static AppTheme Find(string? id)
        => All.FirstOrDefault(t => t.Id == id) ?? All[0];
}
