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
    public IReadOnlyList<GoalGroup> GoalGroups { get; init; } = [];
    public MapStrategy MapStrategy { get; init; } = MapStrategy.AlchScourExalt;
    private bool LegacyDraft { get; init; }

    public static CraftPreset FromRules(CraftRules rules) => new(
        rules.PrimaryAffixes.Select(rule => rule.Text).ToArray(), rules.RequiredPrimaryHits,
        rules.SecondaryAffixes.Select(rule => rule.Text).ToArray(), rules.RequiredSecondaryHits,
        rules.ExcludeAffixes.Select(rule => rule.Text).ToArray())
        {
            GoalGroups = rules.CreateGoal().Groups.Select(group => group.CreateSnapshot()).ToArray(),
            MapStrategy = rules.MapStrategy,
            LegacyDraft = !rules.Validate().Ok && rules.GoalGroups.Count <= 1 &&
                          rules.GoalGroups.All(group => group.Properties.Count == 0),
        };

    public static CraftPreset FromJson(JsonObject data)
    {
        var legacy = new CraftPreset(ReadAffixes(data, "primary_affixes"), ReadInt(data, "primary_hit_count"),
            ReadAffixes(data, "secondary_affixes"), ReadInt(data, "secondary_hit_count"), ReadAffixes(data, "exclude_affixes"))
            { MapStrategy = ReadMapStrategy(data) };
        if (!data.ContainsKey("goal_groups")) return legacy with { GoalGroups = legacy.CopyGroups() };
        if (data["goal_groups"] is not JsonArray entries || entries.Count == 0)
            throw new InvalidDataException("goal_groups 必须是非空条件组数组");
        var groups = entries.Select(entry => entry is JsonObject group
            ? ReadGroup(group) : throw new InvalidDataException("goal_groups 中的条件组必须是对象")).ToArray();
        var goal = new CraftGoal();
        goal.Groups.AddRange(groups);
        goal.ExcludeAffixes.AddRange(legacy.ExcludeAffixes.Select(text => new AffixRule { Text = text }));
        var validation = goal.Validate();
        if (!validation.Ok) throw new InvalidDataException(validation.Message);
        var first = groups[0];
        return new CraftPreset(first.PrimaryAffixes.Select(rule => rule.Text).ToArray(), first.RequiredPrimaryHits,
            first.SecondaryAffixes.Select(rule => rule.Text).ToArray(), first.RequiredSecondaryHits, legacy.ExcludeAffixes)
            { GoalGroups = groups, MapStrategy = legacy.MapStrategy };
    }

    public JsonObject ToJson()
    {
        var groups = CopyGroups();
        var first = groups[0];
        var data = WriteGroup(first);
        data.Remove("properties");
        data["exclude_affixes"] = new JsonArray(ExcludeAffixes.Select(text => (JsonNode)text).ToArray());
        data["map_strategy"] = MapStrategy switch
        {
            MapStrategy.AlchScourExalt => "alch_scour_exalt",
            MapStrategy.ChaosExalt => "chaos_exalt",
            _ => throw new InvalidDataException("地图策略无法识别"),
        };
        var goal = new CraftGoal();
        goal.Groups.AddRange(groups);
        goal.ExcludeAffixes.AddRange(ExcludeAffixes.Select(text => new AffixRule { Text = text }));
        if ((!LegacyDraft || groups.Count > 1 || first.Properties.Count > 0) && goal.Validate().Ok)
            data["goal_groups"] = new JsonArray(groups.Select(group => (JsonNode)WriteGroup(group)).ToArray());
        else if (groups.Count > 1 || first.Properties.Count > 0)
            throw new InvalidDataException(goal.Validate().Message);
        // 旧装备编辑器允许保存未配置/编辑中的单池。沿用旧字段存这种草稿，避免生成非法 goal_groups。
        return data;
    }

    public void ApplyTo(CraftRules rules)
    {
        rules.MapStrategy = MapStrategy;
        rules.GoalGroups.Clear();
        rules.GoalGroups.AddRange(CopyGroups());
        rules.ExcludeAffixes.Clear();
        rules.ExcludeAffixes.AddRange(ExcludeAffixes.Select(text => new AffixRule { Text = text }));
    }

    internal static MapStrategy ReadMapStrategy(JsonObject data)
    {
        if (!data.ContainsKey("map_strategy")) return MapStrategy.AlchScourExalt;
        return data["map_strategy"] is JsonValue value && value.TryGetValue<string>(out var strategy)
            ? strategy switch
            {
                "alch_scour_exalt" => MapStrategy.AlchScourExalt,
                "chaos_exalt" => MapStrategy.ChaosExalt,
                _ => throw new InvalidDataException("map_strategy 必须是 alch_scour_exalt / chaos_exalt"),
            }
            : throw new InvalidDataException("map_strategy 必须是地图策略字符串");
    }

    private List<GoalGroup> CopyGroups()
    {
        if (GoalGroups.Count > 0) return GoalGroups.Select(group => group.CreateSnapshot()).ToList();
        var group = new GoalGroup { RequiredPrimaryHits = PrimaryHitCount, RequiredSecondaryHits = SecondaryHitCount };
        group.PrimaryAffixes.AddRange(PrimaryAffixes.Select(text => new AffixRule { Text = text }));
        group.SecondaryAffixes.AddRange(SecondaryAffixes.Select(text => new AffixRule { Text = text }));
        return [group];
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

    private static int ReadInt(JsonObject data, string key)
        => data[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;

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
