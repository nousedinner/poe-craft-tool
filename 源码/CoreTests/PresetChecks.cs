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
            { "exclude_affixes", "primary_affixes", "primary_hit_count", "secondary_affixes", "secondary_hit_count" }),
            "旧装备预设只输出原有五字段，不补写地图段");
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
        Require(preset.PrimaryHitCount == 1 && preset.SecondaryHitCount == 0 &&
                rules.RequiredPrimaryHits == 3 && rules.RequiredSecondaryHits == 2,
            "单通货预设按主1次0保存，源编辑配置切回多通货仍保留共享数量");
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
        Require(legacy.Map.Groups.Count == 1 && legacy.Map.Groups[0].PrimaryAffixes.Count == 0,
            "旧装备格式不向地图默认组复制词缀");
        var rules = new CraftRules { Mode = CraftMode.Harvest };
        legacy.ApplyTo(rules, rules.Mode);
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m, Max = 50m });
        var other = new GoalGroup();
        other.Properties.Add(new PropertyRequirement { Key = "more_currency", Min = 90m });
        rules.Map.Groups.Add(other);
        var preset = CraftPreset.FromRules(rules);
        rules.Map.Groups[0].Properties[0].Min = 1m;
        rules.PrimaryAffixes.Clear();
        var json = preset.ToJson();
        Require(json["primary_affixes"]![0]!.GetValue<string>() == "生命" && json["primary_hit_count"]!.GetValue<int>() == 1 &&
                json["map"]!["goal_groups"]!.AsArray().Count == 2, "新格式分别保存装备与地图，且快照独立");
        var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject(), isRulesFile: true);
        Require(JsonNode.DeepEquals(json, restored.ToJson()) && restored.Map.Groups[0].Properties[0].Min == 40m &&
                restored.Map.Groups[0].Properties[0].Max == 50m && restored.Map.Groups[1].Properties[0].Max is null,
            "属性边界、两组 OR 与回退字段往返不丢失");
        restored.ApplyMapTo(rules);
        restored.Map.Groups[1].Properties[0].Min = 1m;
        Require(rules.Map.Groups[1].Properties[0].Min == 90m, "应用预设时也须深拷贝");
        var draft = CraftPreset.FromRules(new CraftRules { Mode = CraftMode.Harvest, PrimaryHitCount = 0 });
        draft.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m });
        Require(draft.ToJson()["map"]!["goal_groups"]!.AsArray().Count == 1, "地图草稿始终存入 map 段");
    }

    public static void PresetsFromRulesContainOnlyTheRequestedSection()
    {
        var rules = new CraftRules { Mode = CraftMode.AltAugRegal, PrimaryHitCount = 2, SecondaryHitCount = 1 };
        rules.PrimaryAffixes.AddRange(new[] { "装备主1", "装备主2" }.Select(text => new AffixRule { Text = text }));
        rules.SecondaryAffixes.Add(new AffixRule { Text = "装备次" });
        rules.ExcludeAffixes.Add(new AffixRule { Text = "装备排除" });
        rules.Map.Strategy = MapStrategy.ChaosExalt;
        rules.Map.UseExalt = true;
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40, Max = 60 });
        rules.Map.Groups.Add(new GoalGroup { RequiredPrimaryHits = 1, PrimaryAffixes = { new() { Text = "地图词缀" } } });
        rules.Map.ExcludeAffixes.Add(new AffixRule { Text = "地图排除" });
        var full = CraftPreset.FromRules(rules).ToJson();
        var gearKeys = new[] { "primary_affixes", "primary_hit_count", "secondary_affixes", "secondary_hit_count", "exclude_affixes" };
        Require(full.Count == 6 && gearKeys.All(full.ContainsKey) && full.ContainsKey("map"), "仅完整规则同时包含两段");
        foreach (var mode in Enum.GetValues<CraftMode>())
        {
            rules.Mode = mode;
            var preset = CraftPreset.FromRules(rules, mode);
            var json = preset.ToJson();
            if (mode == CraftMode.Map)
            {
                Require(json.Count == 1 && json.ContainsKey("map") && gearKeys.All(key => !json.ContainsKey(key)) &&
                        preset.PrimaryAffixes.Count == 0 && preset.SecondaryAffixes.Count == 0 && preset.ExcludeAffixes.Count == 0 &&
                        preset.PrimaryHitCount == 0 && preset.SecondaryHitCount == 0, "地图预设只含地图，装备快照为空");
                rules.Map.Groups[0].Properties[0].Min = 1;
                Require(preset.Map.Groups[0].Properties[0].Min == 40, "地图预设独立深拷贝属性");
                rules.Map.Groups[0].Properties[0].Min = 40;
            }
            else
                Require(json.Count == 5 && gearKeys.All(json.ContainsKey) && !json.ContainsKey("map") &&
                        preset.PrimaryHitCount == (mode == CraftMode.Single ? 1 : 2) &&
                        preset.SecondaryHitCount == (mode == CraftMode.Single ? 0 : 1) &&
                        preset.Map.Groups.Count == 1 && preset.Map.Groups[0].Properties.Count == 0 &&
                        preset.Map.Groups[0].PrimaryAffixes.Count == 0 && preset.Map.ExcludeAffixes.Count == 0 &&
                        preset.Map.Strategy == MapStrategy.AlchScourExalt && !preset.Map.UseExalt,
                    "四种装备模式只保存装备段，地图快照为独立默认空组");
            var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            Require(JsonNode.DeepEquals(json, restored.ToJson()), "按模式保存的预设应稳定往返");
        }
    }
}
