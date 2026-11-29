using System.Text.Json.Nodes;
using System.Globalization;

namespace ShiKe.Tools.Craft;

/// <summary>预设的无界面数据边界；保留既有 JSON 字段及字符串/字典词缀兼容性。</summary>
public sealed record CraftPreset(
    IReadOnlyList<string> PrimaryAffixes,
    int PrimaryHitCount,
    IReadOnlyList<string> SecondaryAffixes,
    int SecondaryHitCount,
    IReadOnlyList<string> ExcludeAffixes)
{
    public MapConfig Map { get; init; } = new() { Groups = { new GoalGroup() } };
    // 无对应段的旧预设仅能应用其实际包含的配置，不把默认地图草稿覆盖到当前地图。
    private bool HasGear { get; init; } = true;
    private bool HasMap { get; init; } = true;

    public static CraftPreset FromRules(CraftRules rules, CraftMode? onlyMode = null)
    {
        var includeGear = onlyMode != CraftMode.Map;
        var includeMap = onlyMode is null or CraftMode.Map;
        return new CraftPreset(
            includeGear ? rules.PrimaryAffixes.Select(rule => rule.Text).ToArray() : [],
            includeGear ? rules.RequiredPrimaryHits : 0,
            includeGear ? rules.SecondaryAffixes.Select(rule => rule.Text).ToArray() : [],
            includeGear ? rules.RequiredSecondaryHits : 0,
            includeGear ? rules.ExcludeAffixes.Select(rule => rule.Text).ToArray() : [])
        {
            Map = includeMap ? rules.Map.CreateSnapshot() : new MapConfig { Groups = { new GoalGroup() } },
            HasGear = includeGear,
            HasMap = includeMap,
        };
    }

    public static CraftPreset FromJson(JsonObject data, Action<string>? log = null, bool isRulesFile = false)
    {
        var legacy = new CraftPreset(ReadAffixes(data, "primary_affixes"), ReadInt(data, "primary_hit_count", 1),
            ReadAffixes(data, "secondary_affixes"), ReadInt(data, "secondary_hit_count"), ReadAffixes(data, "exclude_affixes"))
        {
            HasGear = new[] { "primary_affixes", "primary_hit_count", "secondary_affixes", "secondary_hit_count", "exclude_affixes" }
                .Any(data.ContainsKey),
            HasMap = false,
        };
        var strategy = ReadMapStrategy(data);
        // 新 map 段优先；旧根级分组只在没有新段时迁移。
        if (data.ContainsKey("map"))
            return legacy with { Map = ReadMap(data["map"]), HasMap = true, HasGear = isRulesFile && legacy.HasGear };
        var groups = data.ContainsKey("goal_groups") ? ReadGroups(data["goal_groups"]) : null;
        var isMap = data["mode"] is JsonValue mode &&
            (mode.TryGetValue<int>(out var number) && number == (int)CraftMode.Map ||
             mode.TryGetValue<string>(out var name) && name == "map");
        // B2 装备预设也写默认点金策略；显式装备 mode 优先，缺 mode 时再按组和策略辨别。
        if (!data.ContainsKey("mode") && data.ContainsKey("map_strategy"))
            isMap = groups is not { Count: > 0 } || groups.Count > 1 ||
                groups.Any(group => group.Properties.Count > 0) || strategy == MapStrategy.ChaosExalt;
        if (isMap && (groups is not null || data.ContainsKey("map_strategy")))
        {
            var map = new MapConfig { Strategy = strategy };
            map.Groups.AddRange(groups ?? [new GoalGroup()]);
            map.ExcludeAffixes.AddRange(legacy.ExcludeAffixes.Select(text => new AffixRule { Text = text }));
            return legacy with { Map = map, HasMap = true, HasGear = isRulesFile && legacy.HasGear };
        }
        if (groups is not { Count: > 0 }) return legacy;
        if (groups.Count > 1) log?.Invoke($"[洗装] 迁移旧装备 goal_groups：仅保留第一组，丢弃其余 {groups.Count - 1} 组。");
        var first = groups[0];
        return legacy with
        {
            PrimaryAffixes = first.PrimaryAffixes.Select(rule => rule.Text).ToArray(), PrimaryHitCount = first.RequiredPrimaryHits,
            SecondaryAffixes = first.SecondaryAffixes.Select(rule => rule.Text).ToArray(), SecondaryHitCount = first.RequiredSecondaryHits,
            HasGear = true,
        };
    }

    public JsonObject ToJson()
    {
        var data = new JsonObject();
        if (HasGear)
        {
            data["primary_affixes"] = new JsonArray(PrimaryAffixes.Select(text => (JsonNode)text).ToArray());
            data["primary_hit_count"] = PrimaryHitCount;
            data["secondary_affixes"] = new JsonArray(SecondaryAffixes.Select(text => (JsonNode)text).ToArray());
            data["secondary_hit_count"] = SecondaryHitCount;
            data["exclude_affixes"] = new JsonArray(ExcludeAffixes.Select(text => (JsonNode)text).ToArray());
        }
        if (HasMap)
            data["map"] = new JsonObject
            {
                ["strategy"] = Map.Strategy switch
                {
                    MapStrategy.AlchScourExalt => "alch_scour_exalt",
                    MapStrategy.ChaosExalt => "chaos_exalt",
                    _ => throw new InvalidDataException("地图策略无法识别"),
                },
                ["use_exalt"] = Map.UseExalt,
                ["goal_groups"] = new JsonArray(Map.Groups.Select(group => (JsonNode)WriteGroup(group)).ToArray()),
                ["exclude_affixes"] = new JsonArray(Map.ExcludeAffixes.Select(rule => (JsonNode)rule.Text).ToArray()),
            };
        return data;
    }

    public void ApplyGearTo(CraftRules rules)
    {
        if (!HasGear) return;
        rules.PrimaryHitCount = PrimaryHitCount;
        rules.SecondaryHitCount = SecondaryHitCount;
        rules.PrimaryAffixes.Clear();
        rules.PrimaryAffixes.AddRange(PrimaryAffixes.Select(text => new AffixRule { Text = text }));
        rules.SecondaryAffixes.Clear();
        rules.SecondaryAffixes.AddRange(SecondaryAffixes.Select(text => new AffixRule { Text = text }));
        rules.ExcludeAffixes.Clear();
        rules.ExcludeAffixes.AddRange(ExcludeAffixes.Select(text => new AffixRule { Text = text }));
    }

    public void ApplyMapTo(CraftRules rules)
    {
        if (!HasMap) return;
        var map = Map.CreateSnapshot();
        rules.Map.Strategy = map.Strategy;
        rules.Map.UseExalt = map.UseExalt;
        rules.Map.Groups.Clear();
        rules.Map.Groups.AddRange(map.Groups);
        rules.Map.ExcludeAffixes.Clear();
        rules.Map.ExcludeAffixes.AddRange(map.ExcludeAffixes);
    }

    public void ApplyTo(CraftRules rules, CraftMode mode)
    {
        if (mode == CraftMode.Map) ApplyMapTo(rules);
        else ApplyGearTo(rules);
    }

    internal static MapStrategy ReadMapStrategy(JsonObject data, string key = "map_strategy")
    {
        if (!data.ContainsKey(key)) return MapStrategy.AlchScourExalt;
        return data[key] is JsonValue value && value.TryGetValue<string>(out var strategy)
            ? strategy switch
            {
                "alch_scour_exalt" => MapStrategy.AlchScourExalt,
                "chaos_exalt" => MapStrategy.ChaosExalt,
                _ => throw new InvalidDataException($"{key} 必须是 alch_scour_exalt / chaos_exalt"),
            }
            : throw new InvalidDataException($"{key} 必须是地图策略字符串");
    }

    private static MapConfig ReadMap(JsonNode? node)
    {
        if (node is not JsonObject data) throw new InvalidDataException("map 必须是地图配置对象");
        CheckFields(data, "strategy", "use_exalt", "goal_groups", "exclude_affixes");
        var map = new MapConfig { Strategy = ReadMapStrategy(data, "strategy") };
        if (data.ContainsKey("use_exalt"))
            map.UseExalt = data["use_exalt"] is JsonValue value && value.TryGetValue<bool>(out var enabled)
                ? enabled : throw new InvalidDataException("map.use_exalt 必须是布尔值");
        map.Groups.AddRange(data.ContainsKey("goal_groups") ? ReadGroups(data["goal_groups"]) : [new GoalGroup()]);
        map.ExcludeAffixes.AddRange(ReadAffixes(data, "exclude_affixes", strict: true).Select(text => new AffixRule { Text = text }));
        return map;
    }

    private static List<GoalGroup> ReadGroups(JsonNode? node)
        => node is JsonArray entries ? entries.Select(entry => entry is JsonObject group
            ? ReadGroup(group) : throw new InvalidDataException("goal_groups 中的条件组必须是对象")).ToList()
            : throw new InvalidDataException("goal_groups 必须是条件组数组");

    private static void CheckFields(JsonObject data, params string[] fields)
    {
        foreach (var (key, _) in data)
            if (!fields.Contains(key, StringComparer.Ordinal)) throw new InvalidDataException($"无法识别的配置字段：{key}");
    }

    private static JsonObject WriteGroup(GoalGroup group) => new()
    {
        ["properties"] = new JsonArray(group.Properties.Select(property => (JsonNode)new JsonObject
            { ["key"] = property.Key, ["min"] = property.Min == decimal.MinValue ? null : property.Min,
                ["max"] = property.Max }).ToArray()),
        ["primary_affixes"] = new JsonArray(group.PrimaryAffixes.Select(rule => (JsonNode)rule.Text).ToArray()),
        ["primary_hit_count"] = group.RequiredPrimaryHits,
        ["secondary_affixes"] = new JsonArray(group.SecondaryAffixes.Select(rule => (JsonNode)rule.Text).ToArray()),
        ["secondary_hit_count"] = group.RequiredSecondaryHits,
    };

    private static GoalGroup ReadGroup(JsonObject data)
    {
        CheckFields(data, "properties", "primary_affixes", "primary_hit_count", "secondary_affixes", "secondary_hit_count");
        var group = new GoalGroup { RequiredPrimaryHits = ReadGroupCount("primary_hit_count"),
            RequiredSecondaryHits = ReadGroupCount("secondary_hit_count") };
        group.PrimaryAffixes.AddRange(ReadAffixes(data, "primary_affixes", strict: true).Select(text => new AffixRule { Text = text }));
        group.SecondaryAffixes.AddRange(ReadAffixes(data, "secondary_affixes", strict: true).Select(text => new AffixRule { Text = text }));
        if (data.ContainsKey("properties"))
        {
            if (data["properties"] is not JsonArray properties) throw new InvalidDataException("properties 必须是属性数组");
            foreach (var entry in properties)
            {
                if (entry is not JsonObject property || property["key"] is not JsonValue key || !key.TryGetValue<string>(out var name))
                    throw new InvalidDataException("属性条件必须含 key 字符串");
                CheckFields(property, "key", "min", "max");
                if (!PropertyRequirement.KnownKeys.Contains(name)) throw new InvalidDataException($"未知地图属性：{name}");
                group.Properties.Add(new PropertyRequirement { Key = name,
                    Min = property["min"] is { } minNode ? ReadDecimal(minNode) : decimal.MinValue,
                    Max = property["max"] is { } max ? ReadDecimal(max) : null });
            }
        }
        return group;

        int ReadGroupCount(string key)
        {
            if (!data.ContainsKey(key)) return 0;
            return data[key] is JsonValue value && value.TryGetValue<int>(out var count)
                ? count : throw new InvalidDataException($"{key} 必须是整数");
        }
    }

    private static decimal ReadDecimal(JsonNode? node)
    {
        try
        {
            if (node is JsonValue && node.GetValueKind() == System.Text.Json.JsonValueKind.Number &&
                decimal.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return number;
        }
        catch (ArgumentException) { }
        throw new InvalidDataException("属性 min/max 必须是 decimal 范围内的数值");
    }

    private static int ReadInt(JsonObject data, string key, int fallback = 0)
        => data[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : fallback;

    private static IReadOnlyList<string> ReadAffixes(JsonObject data, string key, bool strict = false)
    {
        if (data[key] is not JsonArray values)
        {
            if (strict && data.ContainsKey(key)) throw new InvalidDataException($"{key} 必须是词缀数组");
            return [];
        }
        var result = new List<string>();
        foreach (var item in values)
        {
            var text = item switch
            {
                JsonValue value when value.TryGetValue<string>(out var candidate) => candidate,
                JsonObject obj when obj["text"] is JsonValue value && value.TryGetValue<string>(out var candidate) => candidate,
                _ => null,
            };
            if (strict && text is null) throw new InvalidDataException($"{key} 中的词缀必须是字符串或含 text 字符串的对象");
            if (!string.IsNullOrWhiteSpace(text)) result.Add(text);
        }
        return result;
    }
}
