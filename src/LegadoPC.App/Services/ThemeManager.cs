using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LegadoPC.App.Services;

/// <summary>浅色 / 深色 / 跟随系统 主题切换（全部界面为原生 WPF 控件，不使用任何 Web 技术）。</summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; } = false;
    public static event Action? ThemeChanged;

    private static readonly Dictionary<string, string> Light = new()
    {
        ["BgWindow"] = "#F4F1EB",
        ["BgSurface"] = "#FFFFFF",
        ["BgSurfaceAlt"] = "#FAF8F4",
        ["BgHover"] = "#F0EBE2",
        ["BgSelected"] = "#F8E9E1",
        ["BorderSubtle"] = "#E8E2D8",
        ["BorderStrong"] = "#D6CEC1",
        ["TextPrimary"] = "#26221E",
        ["TextSecondary"] = "#6F675E",
        ["TextTertiary"] = "#9A9187",
        ["Accent"] = "#B5542F",
        ["AccentHover"] = "#9C4524",
        ["AccentSoft"] = "#F9EAE2",
        ["AccentText"] = "#FFFFFF",
        ["Danger"] = "#C0392B",
        ["DangerSoft"] = "#FBE9E7",
        ["Success"] = "#2E7D5B",
        ["SuccessSoft"] = "#E6F3EC",
        ["Warning"] = "#B7791F",
        ["WarningSoft"] = "#FBF2E2",
        ["CoverFallback1"] = "#E8D9C8",
        ["CoverFallback2"] = "#C9B39B",
        ["Overlay"] = "#66000000",
        ["ShadowColor"] = "#22000000",
        ["ReaderPanel"] = "#F7F4EE",
        ["ReaderPanelBorder"] = "#E3DCCF",
    };

    private static readonly Dictionary<string, string> Dark = new()
    {
        ["BgWindow"] = "#191715",
        ["BgSurface"] = "#221F1C",
        ["BgSurfaceAlt"] = "#282420",
        ["BgHover"] = "#302B26",
        ["BgSelected"] = "#3A2A22",
        ["BorderSubtle"] = "#342F2A",
        ["BorderStrong"] = "#4A433B",
        ["TextPrimary"] = "#EFE9E1",
        ["TextSecondary"] = "#ABA195",
        ["TextTertiary"] = "#7E756B",
        ["Accent"] = "#DE8559",
        ["AccentHover"] = "#EB9A72",
        ["AccentSoft"] = "#3A2A22",
        ["AccentText"] = "#1E1510",
        ["Danger"] = "#E0685A",
        ["DangerSoft"] = "#3B2320",
        ["Success"] = "#5FBF92",
        ["SuccessSoft"] = "#1F3329",
        ["Warning"] = "#D9A84E",
        ["WarningSoft"] = "#3A2F1C",
        ["CoverFallback1"] = "#3D372F",
        ["CoverFallback2"] = "#2C2723",
        ["Overlay"] = "#99000000",
        ["ShadowColor"] = "#66000000",
        ["ReaderPanel"] = "#221F1C",
        ["ReaderPanelBorder"] = "#342F2A",
    };

    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch { }
        return false;
    }

    public static bool ResolveDark(string themeSetting)
    {
        return themeSetting switch
        {
            "dark" => true,
            "light" => false,
            _ => SystemPrefersDark()
        };
    }

    public static void Apply(string themeSetting)
    {
        IsDark = ResolveDark(themeSetting);
        var palette = IsDark ? Dark : Light;
        var res = Application.Current.Resources;
        foreach (var kv in palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(kv.Value);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[kv.Key] = brush;
        }
        ThemeChanged?.Invoke();
    }

    public static Brush Brush(string key)
    {
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }
}
