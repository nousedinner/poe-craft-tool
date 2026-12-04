using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ShiKe.Themes;

internal sealed record ThemePreset(string Id, string Name, string? PaletteFile);

internal static class ThemeResources
{
    private const string PalettePath = "/拾刻;component/Themes/Palettes/";
    private const int CaptionColorAttribute = 35;
    private const int CaptionTextColorAttribute = 36;
    private const uint DefaultCaptionColor = uint.MaxValue;

    internal static readonly ThemePreset Classic = new("classic", "拾刻淡彩", null);
    internal static IReadOnlyList<ThemePreset> Presets { get; } =
    [
        Classic,
        new("warm", "暖白", "Warm.xaml"),
        new("graphite", "石墨深色", "Graphite.xaml"),
        new("midnight", "午夜蓝", "Midnight.xaml"),
    ];

    internal static ThemePreset FromId(string? id) =>
        Presets.FirstOrDefault(preset => preset.Id == id) ?? Classic;

    internal static void Apply(ThemePreset preset)
    {
        if (Application.Current is not { } app) return;
        var dictionaries = app.Resources.MergedDictionaries;
        var previous = dictionaries.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.StartsWith(PalettePath, StringComparison.Ordinal) == true);
        if (preset.PaletteFile is null)
        {
            if (previous is not null) dictionaries.Remove(previous);
            return;
        }

        var source = PalettePath + preset.PaletteFile;
        if (previous?.Source.OriginalString == source) return;
        var palette = LoadPalette(preset.PaletteFile);
        if (previous is null) dictionaries.Add(palette);
        else dictionaries[dictionaries.IndexOf(previous)] = palette;
    }

    // 提示窗也可能在应用资源建立之前使用，例如独立诊断和启动出错。
    internal static void EnsurePalette(FrameworkElement element)
    {
        if (element.TryFindResource("PromptSurface") is null)
            element.Resources.MergedDictionaries.Add(LoadPalette("Classic.xaml"));
    }

    internal static void ApplyCaption(Window window, ThemePreset preset)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        var background = CaptionColor(window, preset, "CardBackground");
        var foreground = CaptionColor(window, preset, "TextPrimary");
        DwmSetWindowAttribute(handle, CaptionColorAttribute, in background, sizeof(uint));
        DwmSetWindowAttribute(handle, CaptionTextColorAttribute, in foreground, sizeof(uint));
    }

    private static ResourceDictionary LoadPalette(string name) =>
        new() { Source = new Uri(PalettePath + name, UriKind.Relative) };

    private static uint CaptionColor(Window window, ThemePreset preset, string key)
    {
        if (preset == Classic || window.TryFindResource(key) is not SolidColorBrush brush)
            return DefaultCaptionColor;
        var color = brush.Color;
        return (uint)(color.R | color.G << 8 | color.B << 16);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in uint value, int size);
}
