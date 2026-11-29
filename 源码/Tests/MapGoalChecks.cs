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
        var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = MapStrategy.ChaosExalt } };
        var group = new GoalGroup();
        group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40 });
        rules.Map.Groups.Clear();
        rules.Map.Groups.Add(group);
        var copy = rules.CreateSnapshot();
        rules.Map.Strategy = MapStrategy.AlchScourExalt;
        group.Properties[0].Min = 100;
        Require(copy.Map.Strategy == MapStrategy.ChaosExalt && copy.Map.Groups[0].Properties[0].Min == 40,
            "运行策略和目标必须独立快照");
        Require(copy.Validate().Ok && new CraftRules().Map.Strategy == MapStrategy.AlchScourExalt,
            "地图纯属性目标合法，旧规则默认点金策略");
        copy.Map.Strategy = (MapStrategy)99;
        Require(!copy.Validate().Ok, "未知地图策略不能启动");
    }

    public static void MapPresetRoundTripsStrategiesAndDefaultsLegacy()
    {
        foreach (var strategy in Enum.GetValues<MapStrategy>())
        {
            var rules = new CraftRules { Mode = CraftMode.Map, Map = { Strategy = strategy } };
            rules.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
            rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40 });
            rules.Map.UseExalt = true;
            var json = CraftPreset.FromRules(rules).ToJson();
            Require(!json.ContainsKey("goal_groups") && !json.ContainsKey("map_strategy") && json["map"]!["strategy"]!.GetValue<string>() ==
                    (strategy == MapStrategy.ChaosExalt ? "chaos_exalt" : "alch_scour_exalt"), "策略使用稳定的存储名");
            var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject(), isRulesFile: true);
            var target = new CraftRules();
            restored.ApplyGearTo(target);
            restored.ApplyMapTo(target);
            Require(target.Map.Strategy == strategy && restored.Map.Strategy == strategy &&
                    target.Map.UseExalt && target.PrimaryAffixes.Single().Text == "无常", "两段完整往返且分别应用");
            var before = CraftPreset.FromRules(target).ToJson();
            json.Remove("map");
            var legacy = CraftPreset.FromJson(json);
            Require(legacy.Map.Groups.Count == 1 && legacy.Map.Groups[0].PrimaryAffixes.Count == 0 &&
                    legacy.Map.Strategy == MapStrategy.AlchScourExalt && !legacy.Map.UseExalt, "旧装备预设得到独立地图默认值");
            legacy.ApplyTo(target, CraftMode.Map);
            Require(JsonNode.DeepEquals(before, CraftPreset.FromRules(target).ToJson()), "无地图段的预设不覆盖当前地图");
        }
        foreach (var min in new[] { decimal.MinValue, 40.25m })
        {
            var rules = new CraftRules { Mode = CraftMode.Map };
            var group = new GoalGroup();
            group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = min, Max = 50.5m });
            rules.Map.Groups.Clear();
            rules.Map.Groups.Add(group);
            var json = CraftPreset.FromRules(rules).ToJson();
            var property = json["map"]!["goal_groups"]![0]!["properties"]![0]!.AsObject();
            Require(property.ContainsKey("min") && (min == decimal.MinValue ? property["min"] is null :
                    property["min"]!.GetValueKind() == System.Text.Json.JsonValueKind.Number && property["min"]!.GetValue<decimal>() == min),
                "无下限写JSON null，有下限保留数字");
            var restored = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            Require(restored.Map.Groups[0].Properties[0].Min == min && restored.Map.Groups[0].Properties[0].Max == 50.5m,
                "JSON往返不改变属性的有效上下限");
            property["min"] = decimal.MinValue;
            var legacy = CraftPreset.FromJson(JsonNode.Parse(json.ToJsonString())!.AsObject());
            Require(legacy.Map.Groups[0].Properties[0].Min == decimal.MinValue &&
                    legacy.ToJson()["map"]!["goal_groups"]![0]!["properties"]![0]!["min"] is null, "旧最小decimal占位可读，重写为null");
            property.Remove("min");
            Require(CraftPreset.FromJson(json).Map.Groups[0].Properties[0].Min == decimal.MinValue, "缺失min也表示无下限");
        }
    }

    public static void MapPresetRejectsInvalidStrategyFields()
    {
        foreach (var value in new[] { "null", "0", "true", "[]", "{}", "\"unknown\"", "\"ChaosExalt\"", "\"\"" })
        foreach (var nested in new[] { false, true })
        {
            var json = JsonNode.Parse(nested ? "{\"map\":{\"strategy\":" + value + "}}" : "{\"map_strategy\":" + value + "}")!.AsObject();
            try { CraftPreset.FromJson(json); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("非法 map_strategy 被接受：" + value);
        }
    }

    public static void MapConfigurationKeepsGearAndMapSnapshotsIndependent()
    {
        var rules = new CraftRules { Mode = CraftMode.AltAugRegal, PrimaryHitCount = 2, SecondaryHitCount = 1 };
        rules.PrimaryAffixes.Add(new AffixRule { Text = "装备主" });
        rules.SecondaryAffixes.Add(new AffixRule { Text = "装备次" });
        rules.ExcludeAffixes.Add(new AffixRule { Text = "装备排除" });
        rules.Map.Groups.Clear();
        rules.Map.Groups.AddRange(GroupedGoal().Groups);
        rules.Map.Groups[1].SecondaryAffixes.Add(new AffixRule { Text = "地图次" });
        rules.Map.Groups[1].RequiredSecondaryHits = 1;
        rules.Map.ExcludeAffixes.Add(new AffixRule { Text = "地图排除" });
        rules.Map.Strategy = MapStrategy.ChaosExalt;
        rules.Map.UseExalt = true;
        var snapshot = rules.CreateSnapshot();
        var preset = CraftPreset.FromRules(rules);
        var before = preset.ToJson();
        rules.PrimaryAffixes[0] = new AffixRule { Text = "装备改" };
        rules.SecondaryAffixes[0] = new AffixRule { Text = "装备次改" };
        rules.ExcludeAffixes[0] = new AffixRule { Text = "装备排除改" };
        rules.PrimaryHitCount = 0;
        rules.Map.Groups[0].Properties[0].Min = 1;
        rules.Map.Groups[1].PrimaryAffixes[0] = new AffixRule { Text = "地图改" };
        rules.Map.Groups[1].SecondaryAffixes[0] = new AffixRule { Text = "地图次改" };
        rules.Map.Groups[1].RequiredPrimaryHits = 0;
        rules.Map.ExcludeAffixes[0] = new AffixRule { Text = "地图排除改" };
        rules.Map.Strategy = MapStrategy.AlchScourExalt;
        rules.Map.UseExalt = false;
        Require(JsonNode.DeepEquals(before, CraftPreset.FromRules(snapshot).ToJson()) &&
                JsonNode.DeepEquals(before, preset.ToJson()), "运行与预设分别深拷贝装备及地图的全部可变字段");
        snapshot.Mode = CraftMode.Single;
        Require(snapshot.CreateGoal().Groups.Single().RequiredPrimaryHits == 1 &&
                snapshot.CreateGoal().Groups[0].RequiredSecondaryHits == 0 && snapshot.PrimaryHitCount == 2,
            "Single 固定运行1/0而保留装备共享数量");
        snapshot.Mode = CraftMode.Map;
        var goal = snapshot.CreateGoal();
        goal.Groups[0].Properties[0].Min = 5;
        goal.ExcludeAffixes[0] = new AffixRule { Text = "目标排除改" };
        Require(snapshot.Map.Groups[0].Properties[0].Min == 90 && snapshot.Map.ExcludeAffixes[0].Text == "地图排除",
            "地图目标也与编辑配置分离");
    }

    public static void MapValidationRejectsIncompleteGroupsWithoutBlockingGear()
    {
        var rules = new CraftRules();
        rules.PrimaryAffixes.Add(new AffixRule { Text = "装备" });
        Require(rules.Validate().Ok, "默认地图草稿不阻塞装备");
        rules.Mode = CraftMode.Map;
        Require(!rules.Validate().Ok && rules.Validate().Message.Contains("请先配置目标组", StringComparison.Ordinal), "空组启动给出明确提示");
        rules.Map.Groups.Clear();
        Require(!rules.Validate().Ok, "零组不能启动");
        rules.Map.Groups.AddRange(GroupedGoal().Groups);
        Require(rules.Validate().Ok, "属性和词缀组合法");
        var group = rules.Map.Groups[0];
        foreach (var property in new[]
        {
            new PropertyRequirement { Key = "tier", Min = 1 },
            new PropertyRequirement { Key = "quantity", Min = 2, Max = 1 },
            new PropertyRequirement { Key = "quantity", Min = decimal.MinValue },
        })
        {
            group.Properties.Add(property);
            Require(!rules.Validate().Ok, "未知属性、倒置范围、缺上下限均不能启动");
            group.Properties.Remove(property);
        }
        var affixes = rules.Map.Groups[1];
        affixes.RequiredPrimaryHits = 3;
        Require(!rules.Validate().Ok, "命中数不超过池大小");
        affixes.RequiredPrimaryHits = 2;
        affixes.SecondaryAffixes.Add(new AffixRule { Text = " 无常 " });
        Require(!rules.Validate().Ok, "组内主次重复拒绝");
        affixes.SecondaryAffixes.Clear();
        rules.Map.Groups.Add(affixes.CreateSnapshot());
        Require(rules.Validate().Ok, "跨组重复允许");
        rules.Map.ExcludeAffixes.Add(new AffixRule { Text = "无常" });
        Require(!rules.Validate().Ok, "地图排除与任意组重复拒绝");
        rules.Map.ExcludeAffixes.Clear();
        rules.Map.ExcludeAffixes.AddRange([new() { Text = "排除" }, new() { Text = " 排除 " }]);
        Require(!rules.Validate().Ok, "地图排除本身重复拒绝");
        rules.Mode = CraftMode.Single;
        Require(rules.Validate().Ok, "所有地图语义错误都不阻塞装备启动");
    }

    public static void MapPresetMigratesLegacyB2AndLogsDiscardedGearGroups()
    {
        var source = JsonNode.Parse("""
            {"mode":5,"map_strategy":"chaos_exalt","primary_affixes":["装备根字段"],"primary_hit_count":1,
             "exclude_affixes":["旧排除"],"goal_groups":[
               {"properties":[{"key":"more_currency","min":90}],"primary_affixes":["地图"],"primary_hit_count":1},
               {"properties":[{"key":"rarity","min":140}]}]}
            """)!.AsObject();
        foreach (var mode in new JsonNode[] { JsonValue.Create(5)!, JsonValue.Create("map")! })
        {
            source["mode"] = mode.DeepClone();
            var migrated = CraftPreset.FromJson(source, isRulesFile: true);
            Require(migrated.Map.Groups.Count == 2 && migrated.Map.Strategy == MapStrategy.ChaosExalt &&
                    migrated.Map.Groups[0].Properties[0].Min == 90 && migrated.Map.ExcludeAffixes[0].Text == "旧排除" &&
                    migrated.PrimaryAffixes[0] == "装备根字段", "地图规则迁移时同时保留装备根字段");
        }
        foreach (var strategy in new[] { "alch_scour_exalt", "chaos_exalt", null })
        {
            if (strategy is null) source.Remove("map_strategy"); else source["map_strategy"] = strategy;
            source["mode"] = 5;
            Require(CraftPreset.FromJson(source).Map.Groups.Count == 2, "mode5 即使没有旧策略也迁移地图组");
            foreach (var mode in new JsonNode[] { JsonValue.Create(1)!, JsonValue.Create(2)!, JsonValue.Create(3)!, JsonValue.Create(4)!,
                         JsonValue.Create("single")!, JsonValue.Create("alt_aug")!, JsonValue.Create("alt_aug_regal")!, JsonValue.Create("harvest")! })
            {
                source["mode"] = mode.DeepClone();
                var logs = new List<string>();
                var gear = CraftPreset.FromJson(source, logs.Add);
                Require(gear.PrimaryAffixes.SequenceEqual(["地图"]) && gear.PrimaryHitCount == 1 &&
                        gear.Map.Groups.Count == 1 && gear.Map.Groups[0].Properties.Count == 0 && logs.Count == 1 &&
                        logs[0].Contains("丢弃其余 1 组", StringComparison.Ordinal), "显式装备mode优先于策略和组内容，仅回填第一组并记录丢弃组数");
                var saved = gear.ToJson();
                Require(!saved.ContainsKey("map") && !saved.ContainsKey("goal_groups") && !saved.ContainsKey("map_strategy"),
                    "旧装备预设重写只存装备段");
            }
        }
        source.Remove("goal_groups");
        var old = CraftPreset.FromJson(source);
        Require(old.Map.Groups.Count == 1 && old.Map.Groups[0].PrimaryAffixes.Count == 0 && !old.Map.UseExalt &&
                old.Map.Strategy == MapStrategy.AlchScourExalt, "旧装备文件不继承词缀到地图");
    }

    public static void LegacyB2PresetsWithoutModeChooseTheirOwnSection()
    {
        foreach (var (groups, alchIsMap) in new (string? Groups, bool AlchIsMap)[]
        {
            (null, true), ("[]", true),
            ("""[{"primary_affixes":["第一组"],"primary_hit_count":1,"secondary_affixes":["组次"],"secondary_hit_count":1}]""", false),
            ("""[{"properties":[],"primary_affixes":["第一组"],"primary_hit_count":1}]""", false),
            ("[{},{}]", true), ("""[{"properties":[{"key":"quantity","min":40}]}]""", true),
        })
        foreach (var strategy in new[] { "alch_scour_exalt", "chaos_exalt" })
        {
            var data = JsonNode.Parse("""
                {"primary_affixes":["根装备"],"primary_hit_count":2,"exclude_affixes":["旧排除"]}
                """)!.AsObject();
            data["map_strategy"] = strategy;
            if (groups is not null) data["goal_groups"] = JsonNode.Parse(groups);
            var preset = CraftPreset.FromJson(data);
            var isMap = alchIsMap || strategy == "chaos_exalt";
            var saved = preset.ToJson();
            Require(saved.ContainsKey("map") == isMap && saved.ContainsKey("primary_affixes") != isMap,
                $"无mode的B2预设必须只保留自己的段：{strategy} / {groups}");
            var target = new CraftRules { Mode = CraftMode.Harvest, PrimaryHitCount = 3, SecondaryHitCount = 2 };
            target.PrimaryAffixes.Add(new AffixRule { Text = "现有装备" });
            target.SecondaryAffixes.Add(new AffixRule { Text = "现有装备次" });
            target.ExcludeAffixes.Add(new AffixRule { Text = "现有装备排除" });
            target.Map.Strategy = MapStrategy.ChaosExalt;
            target.Map.UseExalt = true;
            target.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "rarity", Min = 100, Max = 140 });
            target.Map.Groups.Add(new GoalGroup { RequiredPrimaryHits = 1, PrimaryAffixes = { new() { Text = "现有地图" } } });
            target.Map.ExcludeAffixes.Add(new AffixRule { Text = "现有地图排除" });
            var before = CraftPreset.FromRules(target).ToJson();
            preset.ApplyTo(target, isMap ? CraftMode.Harvest : CraftMode.Map);
            Require(JsonNode.DeepEquals(before, CraftPreset.FromRules(target).ToJson()), "旧B2预设加载到另一模式时逐字段不变");
            if (!isMap)
            {
                preset.ApplyGearTo(target);
                Require(target.PrimaryAffixes.Single().Text == "第一组" && target.PrimaryHitCount == 1 &&
                        target.ExcludeAffixes.Single().Text == "旧排除" && preset.Map.Groups.Count == 1 &&
                        preset.Map.Groups[0].PrimaryAffixes.Count == 0, "B2装备第一组回填装备，地图保留默认空组");
            }
            else
                Require(preset.Map.Groups.Count == (groups is null ? 1 : JsonNode.Parse(groups)!.AsArray().Count) &&
                        preset.Map.ExcludeAffixes.Single().Text == "旧排除", "地图草稿和根级排除迁入地图，空组数不变");
        }
    }

    public static void MapRulesKeepRootGearWhilePresetsApplyOnlyMap()
    {
        foreach (var nested in new[] { false, true })
        foreach (var mode in new JsonNode[] { JsonValue.Create(5)!, JsonValue.Create("map")! })
        {
            var data = JsonNode.Parse("""
                {"primary_affixes":["根装备"],"primary_hit_count":2,"secondary_affixes":["根装备次"],
                 "secondary_hit_count":1,"exclude_affixes":["根装备排除"]}
                """)!.AsObject();
            data["mode"] = mode.DeepClone();
            var groups = JsonNode.Parse("""[{"properties":[{"key":"quantity","min":40}]}]""");
            if (nested) data["map"] = new JsonObject { ["strategy"] = "chaos_exalt", ["use_exalt"] = true,
                ["goal_groups"] = groups, ["exclude_affixes"] = new JsonArray("地图排除") };
            else { data["goal_groups"] = groups; data["map_strategy"] = "chaos_exalt"; }
            var rules = new CraftRules { Mode = CraftMode.Harvest };
            var rulesData = CraftPreset.FromJson(data, isRulesFile: true);
            rulesData.ApplyGearTo(rules);
            rulesData.ApplyMapTo(rules);
            Require(rules.PrimaryAffixes.Single().Text == "根装备" && rules.PrimaryHitCount == 2 &&
                    rules.SecondaryAffixes.Single().Text == "根装备次" && rules.SecondaryHitCount == 1 &&
                    rules.ExcludeAffixes.Single().Text == "根装备排除" && rules.Map.Groups[0].Properties[0].Min == 40 &&
                    rules.Map.Strategy == MapStrategy.ChaosExalt && rules.Map.UseExalt == nested,
                "新map段和B2 mode5规则都必须读回完整两段");
            var before = CraftPreset.FromRules(rules).ToJson();
            var preset = CraftPreset.FromJson(data);
            Require(preset.ToJson().Count == 1 && preset.ToJson().ContainsKey("map"), "同一地图JSON用作预设时只读地图段");
            preset.ApplyTo(rules, CraftMode.Harvest);
            Require(JsonNode.DeepEquals(before, CraftPreset.FromRules(rules).ToJson()), "含根级装备字段的旧地图预设不覆盖装备");
            Require(JsonNode.DeepEquals(rulesData.ToJson(), CraftPreset.FromJson(rulesData.ToJson(), isRulesFile: true).ToJson()),
                "迁移后的完整rules两段稳定往返");
        }
    }

    public static void SingleSnapshotsAndPresetsUseEffectiveHitCounts()
    {
        foreach (var mode in Enum.GetValues<CraftMode>())
        {
            var rules = new CraftRules { Mode = mode, PrimaryHitCount = 3, SecondaryHitCount = 2 };
            rules.PrimaryAffixes.Add(new AffixRule { Text = "装备主" });
            rules.SecondaryAffixes.Add(new AffixRule { Text = "装备次" });
            var snapshot = rules.CreateSnapshot();
            var preset = CraftPreset.FromRules(rules);
            var primary = mode == CraftMode.Single ? 1 : 3;
            var secondary = mode == CraftMode.Single ? 0 : 2;
            Require(snapshot.PrimaryHitCount == primary && snapshot.SecondaryHitCount == secondary &&
                    preset.PrimaryHitCount == primary && preset.SecondaryHitCount == secondary,
                "单通货运行及保存固定1/0，其他模式保留编辑数量");
            Require(rules.PrimaryHitCount == 3 && rules.SecondaryHitCount == 2, "创建快照不回写源编辑计数");
        }
    }

    public static void MapPresetAppliesOnlyPresentCurrentSection()
    {
        var rules = new CraftRules();
        rules.PrimaryAffixes.Add(new AffixRule { Text = "装备" });
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "rarity", Min = 140 });
        rules.Map.UseExalt = true;
        var preset = CraftPreset.FromRules(rules);
        rules.PrimaryAffixes[0] = new AffixRule { Text = "装备改" };
        rules.Map.Strategy = MapStrategy.ChaosExalt;
        preset.ApplyTo(rules, CraftMode.Map);
        Require(rules.PrimaryAffixes[0].Text == "装备改" && rules.Map.Strategy == MapStrategy.AlchScourExalt,
            "地图预设只应用地图");
        rules.Map.UseExalt = false;
        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug, CraftMode.AltAugRegal, CraftMode.Harvest })
        {
            preset.ApplyTo(rules, mode);
            Require(rules.PrimaryAffixes[0].Text == "装备" && !rules.Map.UseExalt, "四种装备模式预设仅应用同一装备段");
        }
        var before = CraftPreset.FromRules(rules).ToJson();
        CraftPreset.FromJson(new JsonObject { ["primary_affixes"] = new JsonArray("旧装备") }).ApplyTo(rules, CraftMode.Map);
        CraftPreset.FromJson(new JsonObject { ["map"] = new JsonObject() }).ApplyTo(rules, CraftMode.Harvest);
        Require(JsonNode.DeepEquals(before, CraftPreset.FromRules(rules).ToJson()), "缺少当前模式段时当前配置不变");
        rules.Map.Groups[0].Properties[0].Min = 1;
        Require(preset.Map.Groups[0].Properties[0].Min == 140, "应用后的地图与预设不共享对象");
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

    public static void MapFinalRulesMatchFullGoalsAcrossCachedAndLiveTargets()
    {
        var grouped = GroupedGoal();
        grouped.Groups[0].Properties[0].Max = 100m;
        var mixed = grouped.Groups[0].CreateSnapshot();
        mixed.RequiredPrimaryHits = 1;
        mixed.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
        mixed.RequiredSecondaryHits = 1;
        mixed.SecondaryAffixes.Add(new AffixRule { Text = "吸流" });
        var alternative = new GoalGroup { RequiredPrimaryHits = 1 };
        alternative.PrimaryAffixes.Add(new AffixRule { Text = "无常" });
        foreach (var groups in new[]
                 {
                     new[] { grouped.Groups[1] }, new[] { grouped.Groups[0] }, new[] { mixed },
                     grouped.Groups.ToArray(), new[] { grouped.Groups[1], alternative },
                 })
        {
            var rules = new CraftRules { Mode = CraftMode.Map };
            rules.Map.Groups.Clear();
            rules.Map.Groups.AddRange(groups.Select(group => group.CreateSnapshot()));
            rules.Map.ExcludeAffixes.Add(new AffixRule { Text = "反射" });
            var snapshot = rules.CreateSnapshot();
            var cached = snapshot.ActiveGoal;
            Require(cached is not null && rules.ActiveGoal is null, "地图目标也只在运行快照上缓存");
            foreach (var quantity in new decimal?[] { null, 89m, 90m, 100m, 101m })
            foreach (var rarity in new decimal?[] { null, 139m, 140m })
            foreach (var count in new[] { 1, 4 })
            foreach (var affixGoal in new[] { false, true })
            foreach (var excluded in new[] { false, true })
            {
                var facts = AffixEngine.ParseItem(MapText("稀有", count, quantity, rarity, affixGoal,
                    extra: excluded ? "反射" : ""));
                var result = AffixEngine.CheckAffixes(facts, snapshot.Map.Groups[0], snapshot.Map.ExcludeAffixes);
                var expected = snapshot.CreateGoal().Meets(result).Matched;
                Require(result.MeetsFinalRules(snapshot) == expected && result.MeetsFinalRules(rules) == expected,
                    "地图单组/多组、纯属性/词缀/混合组、缺失/上下界及排除须与完整目标判定一致");
                Require(ReferenceEquals(cached, snapshot.ActiveGoal) && ReferenceEquals(facts, result.ParsedItem),
                    "反复终检复用快照目标，分组匹配保留结构化事实");
            }
        }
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
