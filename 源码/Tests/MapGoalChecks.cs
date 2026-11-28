using System.Text.Json.Nodes;
using ShiKe.Tools.Craft;

internal static class MapGoalChecks
{
    public static void MapRegistrationAndSnapshotKeepLegacyModeValues()
    {
        Require(new[] { CraftMode.Single, CraftMode.AltAug, CraftMode.AltAugRegal, CraftMode.Harvest, CraftMode.Map }
            .Select(mode => (int)mode).SequenceEqual([1, 2, 3, 4, 5]), "旧模式编号保持，新地图模式为5");
        Require(Currency.ModeCurrencies[CraftMode.Map].SequenceEqual(
            [Currency.Alchemy, Currency.Scouring, Currency.Chaos, Currency.Exalted]), "地图通货子集顺序固定");
        var rules = new CraftRules { Mode = CraftMode.Map, MapStrategy = MapStrategy.ChaosExalt };
        var group = new GoalGroup();
        group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40 });
        rules.GoalGroups.Add(group);
        var copy = rules.CreateSnapshot();
        rules.MapStrategy = MapStrategy.AlchScourExalt;
        group.Properties[0].Min = 100;
        Require(copy.MapStrategy == MapStrategy.ChaosExalt && copy.GoalGroups[0].Properties[0].Min == 40,
            "运行策略和目标必须独立快照");
        Require(copy.Validate().Ok && new CraftRules().MapStrategy == MapStrategy.AlchScourExalt,
            "地图纯属性目标合法，旧规则默认点金策略");
        copy.MapStrategy = (MapStrategy)99;
        Require(!copy.Validate().Ok, "未知地图策略不能启动");
    }

    public static void MapPresetRoundTripsStrategiesAndDefaultsLegacy()
    {
        foreach (var grouped in new[] { false, true })
        foreach (var strategy in Enum.GetValues<MapStrategy>())
        {
            var rules = new CraftRules { Mode = CraftMode.Map, MapStrategy = strategy };
            rules.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
            var json = CraftPreset.FromRules(rules).ToJson();
            if (!grouped) json.Remove("goal_groups");
            Require(json["map_strategy"]!.GetValue<string>() ==
                    (strategy == MapStrategy.ChaosExalt ? "chaos_exalt" : "alch_scour_exalt"), "策略使用稳定的存储名");
            var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            var target = new CraftRules();
            restored.ApplyTo(target);
            Require(target.MapStrategy == strategy && restored.MapStrategy == strategy &&
                    target.PrimaryAffixes.Single().Text == "无常", "新旧目标格式均保留策略并应用到规则");
            json.Remove("map_strategy");
            CraftPreset.FromJson(json).ApplyTo(target);
            Require(target.MapStrategy == MapStrategy.AlchScourExalt, "缺字段的旧预设必须重置点金策略，不能残留混沌");
        }
        foreach (var min in new[] { decimal.MinValue, 40.25m })
        {
            var rules = new CraftRules { Mode = CraftMode.Map };
            var group = new GoalGroup();
            group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = min, Max = 50.5m });
            rules.GoalGroups.Add(group);
            var json = CraftPreset.FromRules(rules).ToJson();
            var property = json["goal_groups"]![0]!["properties"]![0]!.AsObject();
            Require(property.ContainsKey("min") && (min == decimal.MinValue ? property["min"] is null :
                    property["min"]!.GetValueKind() == System.Text.Json.JsonValueKind.Number && property["min"]!.GetValue<decimal>() == min),
                "无下限写JSON null，有下限保留数字");
            var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            Require(restored.GoalGroups[0].Properties[0].Min == min && restored.GoalGroups[0].Properties[0].Max == 50.5m,
                "JSON往返不改变属性的有效上下限");
            property["min"] = decimal.MinValue;
            var legacy = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            Require(legacy.GoalGroups[0].Properties[0].Min == decimal.MinValue &&
                    legacy.ToJson()["goal_groups"]![0]!["properties"]![0]!["min"] is null, "旧最小decimal占位可读，重写为null");
            property.Remove("min");
            Require(CraftPreset.FromJson(json).GoalGroups[0].Properties[0].Min == decimal.MinValue, "缺失min也表示无下限");
        }
    }

    public static void MapPresetRejectsInvalidStrategyFields()
    {
        foreach (var value in new[] { "null", "0", "true", "[]", "{}", "\"unknown\"", "\"ChaosExalt\"", "\"\"" })
        {
            var json = JsonNode.Parse("{\"map_strategy\":" + value + "}")!.AsObject();
            try { CraftPreset.FromJson(json); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("非法 map_strategy 被接受：" + value);
        }
    }

    public static void MapGoalUsesAndWithinGroupsAndOrBetweenGroups()
    {
        var goal = GroupedGoal();
        Require(goal.Validate().Ok, "地图多组目标合法");
        foreach (var (quantity, rarity, affixes, expected) in new (decimal?, decimal?, bool, bool)[]
                 { (90, 140, false, true), (89, 140, false, false), (90, 139, false, false),
                   (null, 140, false, false), (90, null, false, false),
                   (0, 0, true, true), (null, null, true, true) })
        {
            var facts = AffixEngine.ParseItem(MapText("稀有", 4, quantity, rarity, affixes));
            Require(goal.Meets(facts).Matched == expected, "属性组内AND、缺失不成立，词缀组可独立通过OR");
        }
        var oneAffix = AffixEngine.ParseItem(MapText("稀有", 1, null, null, true));
        Require(!goal.Meets(oneAffix).Matched, "词缀组要求两条，不能只命中一条");
        var mixed = new GoalGroup { RequiredPrimaryHits = 1 };
        mixed.Properties.Add(new PropertyRequirement { Key = "more_currency", Min = 90 });
        mixed.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
        var and = new CraftGoal();
        and.Groups.Add(mixed);
        Require(and.Meets(AffixEngine.ParseItem(MapText("稀有", 4, affixGoal: true))).Matched &&
                !and.Meets(AffixEngine.ParseItem(MapText("稀有", 4))).Matched &&
                !and.Meets(AffixEngine.ParseItem(MapText("稀有", 4, quantity: null, affixGoal: true))).Matched,
            "同组的属性与词缀也必须AND");
    }

    public static void MapGoalGlobalExclusionsOverrideBothSuccessfulGroups()
    {
        var goal = GroupedGoal();
        goal.ExcludeAffixes.Add(new AffixRule { Text = "反射" });
        var facts = AffixEngine.ParseItem(MapText("稀有", 6, affixGoal: true, extra: "反射"));
        var match = goal.Meets(facts);
        Require(match.HasExclude && !match.Matched && match.Exclusions.MatchedExcludeRules.Single() == "反射",
            "即使两组都满足，全局排除也必须优先判失败");
    }

    internal static CraftGoal GroupedGoal()
    {
        var goal = new CraftGoal();
        var properties = new GoalGroup();
        properties.Properties.Add(new PropertyRequirement { Key = "more_currency", Min = 90 });
        properties.Properties.Add(new PropertyRequirement { Key = "rarity", Min = 140 });
        var affixes = new GoalGroup { RequiredPrimaryHits = 2 };
        affixes.PrimaryAffixes.AddRange(new[] { "无常", "吸流" }.Select(text => new AffixRule { Text = text }));
        goal.Groups.AddRange([properties, affixes]);
        return goal;
    }

    internal static string MapText(string rarity, int count, decimal? quantity = 90, decimal? rarityValue = 140,
        bool affixGoal = false, string extra = "", string itemClass = "地图")
        => $"物品类别: {itemClass}\n稀有度: {rarity}\n测试地图\n--------\n地图（16阶）\n" +
           (quantity is { } quantityNumber ? $"更多通货: +{quantityNumber}% (augmented)\n" : "") +
           (rarityValue is { } rarityNumber ? $"物品稀有度: +{rarityNumber}% (augmented)\n" : "") +
           "--------\n" + string.Join('\n', Enumerable.Range(0, count).Select(index =>
               $"{{ {(index % 2 == 0 ? "前缀" : "后缀")}属性 \"样本{index}\" }}\n" +
               (affixGoal && index < 2 ? index == 0 ? "无常" : "吸流" : $"无用词缀{index}"))) + "\n" + extra;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
