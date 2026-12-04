using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using ShiKe.Services;

namespace ShiKe.Themes;

internal sealed record AppearanceSettings(
    ThemePreset Theme, int ClassicSpeed, ImmutableDictionary<string, int> ThemeSpeeds)
{
    internal static AppearanceSettings Default { get; } =
        new(ThemeResources.Classic, SettingsDefaults.GradientSpeed, ImmutableDictionary<string, int>.Empty);

    internal int SpeedFor(ThemePreset theme) =>
        theme == ThemeResources.Classic ? ClassicSpeed : ThemeSpeeds.GetValueOrDefault(theme.Id);

    internal AppearanceSettings WithSpeed(int speed) => Theme == ThemeResources.Classic
        ? this with { ClassicSpeed = speed }
        : this with { ThemeSpeeds = ThemeSpeeds.SetItem(Theme.Id, speed) };

    internal static AppearanceSettings Read(JsonElement section)
    {
        var theme = ThemeResources.FromId(section.TryGetProperty("theme", out var savedTheme) &&
            savedTheme.ValueKind == JsonValueKind.String ? savedTheme.GetString() : null);
        var classicSpeed = ReadSpeed(section, "gradient_speed") ?? SettingsDefaults.GradientSpeed;
        var speeds = ImmutableDictionary.CreateBuilder<string, int>();
        if (section.TryGetProperty("theme_gradient_speeds", out var savedSpeeds) &&
            savedSpeeds.ValueKind == JsonValueKind.Object)
        {
            foreach (var preset in ThemeResources.Presets)
                if (preset != ThemeResources.Classic && ReadSpeed(savedSpeeds, preset.Id) is { } speed)
                    speeds[preset.Id] = speed;
        }
        return new AppearanceSettings(theme, classicSpeed, speeds.ToImmutable());
    }

    internal void Write(JsonObject section)
    {
        section["gradient_speed"] = ClassicSpeed;
        // 淡彩是旧配置的隐式默认值，只为实际使用的主题偏好添加字段。
        if (Theme == ThemeResources.Classic) section.Remove("theme");
        else section["theme"] = Theme.Id;
        if (ThemeSpeeds.IsEmpty)
        {
            section.Remove("theme_gradient_speeds");
            return;
        }
        var speeds = new JsonObject();
        foreach (var (id, speed) in ThemeSpeeds.OrderBy(item => item.Key, StringComparer.Ordinal))
            speeds[id] = speed;
        section["theme_gradient_speeds"] = speeds;
    }

    private static int? ReadSpeed(JsonElement section, string key) =>
        section.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var speed) && speed is >= 0 and <= 5 ? speed : null;
}
