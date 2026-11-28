using System.Text.Json.Nodes;
using ShiKe.Tools.Craft;

internal static class PresetChecks
{
    public static void LegacyMixedAffixesRoundTripWithOriginalFields()
    {
        var legacy = JsonNode.Parse("""
            {"primary_affixes":["生命",{"text":"物理伤害"},null,42,"  "],"primary_hit_count":2,
             "secondary_affixes":[{"text":"攻击速度"}],"secondary_hit_count":1,
             "exclude_affixes":["敏捷",{"text":"智慧"}],"unknown_legacy_field":true}
            """)!.AsObject();
        var preset = CraftPreset.FromJson(legacy);
        Require(preset.PrimaryAffixes.SequenceEqual(new[] { "生命", "物理伤害" }) &&
                preset.SecondaryAffixes.SequenceEqual(new[] { "攻击速度" }) &&
                preset.ExcludeAffixes.SequenceEqual(new[] { "敏捷", "智慧" }),
            "旧字符串/字典混合词缀必须按原顺序读取，忽略非词缀条目");
        var serialized = preset.ToJson();
        Require(serialized.Select(pair => pair.Key).Order(StringComparer.Ordinal).SequenceEqual(new[]
            { "exclude_affixes", "goal_groups", "map_strategy", "primary_affixes", "primary_hit_count", "secondary_affixes", "secondary_hit_count" }),
            "输出须保留旧五字段并增加 goal_groups 与 map_strategy");
        var restored = CraftPreset.FromJson(JsonNode.Parse(serialized.ToJsonString())!.AsObject());
        Require(restored.PrimaryHitCount == 2 && restored.SecondaryHitCount == 1 &&
                restored.PrimaryAffixes.SequenceEqual(preset.PrimaryAffixes) &&
                restored.SecondaryAffixes.SequenceEqual(preset.SecondaryAffixes) &&
                restored.ExcludeAffixes.SequenceEqual(preset.ExcludeAffixes),
            "保存后必须保留命中数量和三组词缀");
    }

    public static void PresetSnapshotKeepsSingleCurrencyCountsAndIndependentAffixes()
    {
        var rules = new CraftRules { Mode = CraftMode.Single, PrimaryHitCount = 3, SecondaryHitCount = 2 };
        rules.PrimaryAffixes.Add(new AffixRule { Text = "生命" });
        rules.SecondaryAffixes.Add(new AffixRule { Text = "攻击速度" });
        rules.ExcludeAffixes.Add(new AffixRule { Text = "敏捷" });
        var preset = CraftPreset.FromRules(rules);
        rules.PrimaryAffixes.Clear();
        rules.SecondaryAffixes.Clear();
        rules.ExcludeAffixes.Clear();
        rules.Mode = CraftMode.AltAug;
        Require(preset.PrimaryHitCount == 1 && preset.SecondaryHitCount == 0,
            "单通货保存仍为主1次0，不泄漏隐藏的多通货数量");
        Require(preset.PrimaryAffixes.Single() == "生命" && preset.SecondaryAffixes.Single() == "攻击速度" &&
                preset.ExcludeAffixes.Single() == "敏捷",
            "预设必须持有独立内容快照，不随之后的规则编辑改变");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void GroupedPresetPreservesPropertiesGroupsAndFallbackFields()
    {
        var legacy = CraftPreset.FromJson(JsonNode.Parse("""
            {"primary_affixes":["生命"],"primary_hit_count":1,"secondary_hit_count":0}
            """)!.AsObject());
        Require(legacy.GoalGroups.Count == 1 && legacy.GoalGroups[0].PrimaryAffixes.Single().Text == "生命",
            "旧格式必须读为单组");
        var rules = new CraftRules { Mode = CraftMode.Harvest };
        legacy.ApplyTo(rules);
        rules.GoalGroups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m, Max = 50m });
        var other = new GoalGroup();
        other.Properties.Add(new PropertyRequirement { Key = "more_currency", Min = 90m });
        rules.GoalGroups.Add(other);
        var preset = CraftPreset.FromRules(rules);
        rules.GoalGroups[0].Properties[0].Min = 1m;
        rules.PrimaryAffixes.Clear();
        var json = preset.ToJson();
        Require(json["primary_affixes"]![0]!.GetValue<string>() == "生命" && json["primary_hit_count"]!.GetValue<int>() == 1 &&
                json["goal_groups"]!.AsArray().Count == 2, "新格式同时保存第一组的旧字段，且快照独立");
        var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
        Require(JsonNode.DeepEquals(json, restored.ToJson()) && restored.GoalGroups[0].Properties[0].Min == 40m &&
                restored.GoalGroups[0].Properties[0].Max == 50m && restored.GoalGroups[1].Properties[0].Max is null,
            "属性边界、两组 OR 与回退字段往返不丢失");
        restored.ApplyTo(rules);
        restored.GoalGroups[1].Properties[0].Min = 1m;
        Require(rules.GoalGroups[1].Properties[0].Min == 90m, "应用预设时也须深拷贝");
        var draft = CraftPreset.FromRules(new CraftRules { Mode = CraftMode.Harvest, PrimaryHitCount = 0 });
        draft.GoalGroups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m });
        Require(draft.ToJson()["goal_groups"]!.AsArray().Count == 1, "旧草稿补齐属性条件后能保存为合法新格式");
    }

}
