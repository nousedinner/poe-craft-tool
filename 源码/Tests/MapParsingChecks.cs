using ShiKe.Tools.Craft;

internal static partial class ItemParsingChecks
{
    public static void MapProfileParsesFactsAndKeepsPropertiesOutOfAffixes()
    {
        const string properties = """
            异界掉落: +87% (augmented)
            物品稀有度: +81% (augmented)
            怪物群大小: +33% (augmented)
            更多通货: +92% (augmented)
            更多地图: +70% (augmented)
            更多丝线: +35% (augmented)
            """;
        const string affixes = """
            { 前缀属性 "怪物" }
            怪物的伤害提高 20%
            { 前缀属性 "生命" }
            怪物的生命提高 30%
            { 后缀属性 "无常" }
            玩家被施加无常诅咒
            { 后缀属性 "吸流" }
            玩家无法吸取生命
            """;
        // 合成语料补充真实夹具中没有的未鉴定状态与完整属性组合。
        (string Name, string Rarity, string Properties, string Affixes, string Tail,
            bool Corrupted, bool Unidentified, bool Restricted)[] samples =
        {
            (Name: "腐化稀有一", Rarity: "稀有", Properties: properties, Affixes: affixes,
                Tail: "已腐化", Corrupted: true, Unidentified: false, Restricted: false),
            ("腐化稀有二", "稀有", properties, affixes, "已污染\n未鉴定", true, true, false),
            ("白图一", "普通", "", "", "", false, false, false),
            ("白图二", "普通", "", "", "未鉴定", false, true, false),
            ("四词缀可崇高", "稀有", properties, affixes, "", false, false, false),
            ("梦魇", "稀有", properties, affixes, "只能使用混沌石、瓦尔宝珠、雾魇宝珠和钉子修改", false, false, true),
        };
        foreach (var sample in samples)
        {
            var text = $"物品类别: 地图\n稀有度: {sample.Rarity}\n{sample.Name}\n地图（16阶）\n--------\n" +
                       "怪物等级: 83\n地图阶级: 16\n" + sample.Properties + "\n--------\n{ 基底属性 }\n基底专用匹配哨兵\n" +
                       "{ 腐化基底属性 }\n腐化专用匹配哨兵\n--------\n" + sample.Affixes + "\n--------\n" +
                       "在私人地图装置中使用该物品，前往地图。只能被使用一次。\n--------\n" + sample.Tail;
            var parsed = AffixEngine.ParseItem(text);
            Equal("地图", parsed.ItemClass, "地图档须明确物品类别");
            Require(parsed.Tier == 16, $"{sample.Name} 阶级应为16");
            Equal(sample.Corrupted, parsed.IsCorrupted, "腐化事实");
            Equal(sample.Unidentified, parsed.IsUnidentified, "未鉴定事实");
            Equal(sample.Properties.Length == 0 ? 0 : 6, parsed.Properties.Count, "白图无属性不补零");
            if (sample.Properties.Length > 0)
            {
                foreach (var (key, value) in new[] { ("quantity", 87m), ("rarity", 81m), ("pack_size", 33m),
                             ("more_currency", 92m), ("more_maps", 70m), ("more_silk", 35m) })
                    Equal(value, parsed.Properties[key], "属性数值");
                Equal(2, parsed.PrefixCount, "四词缀图前缀数");
                Equal(2, parsed.SuffixCount, "四词缀图后缀数");
                Equal(4, parsed.ExplicitAffixCount, "基底块不计显式词缀");
            }
            else Require(parsed.PrefixCount == 0 && parsed.SuffixCount == 0, "白图没有前后缀");
            var rules = Rules("通货");
            Equal(0, AffixEngine.CheckAffixes(parsed, rules).PrimaryHits, "属性中的更多通货不得命中词缀");
            Require(!parsed.MatchLines.Any(line => line.Contains("哨兵", StringComparison.Ordinal)) &&
                    !parsed.MatchCandidates.Any(candidate => candidate.SearchText.Contains("哨兵", StringComparison.Ordinal)),
                "两个基底块均不得进入匹配语料");
            RequireMapMetadataIsIsolated(parsed, sample.Name);
            if (sample.Tail.Contains("已污染", StringComparison.Ordinal))
                Require(new CraftItemSnapshot(text).IsCorrupted, "快照仍须扫描原文中的已污染标记");
            if (sample.Restricted)
                Require(parsed.AllowedCurrencies is not null && parsed.AllowedCurrencies.SetEquals(new[] { "chaos", "vaal", "deli", "chisel" }) &&
                        !parsed.AllowedCurrencies.Contains(Currency.Alchemy) && !parsed.AllowedCurrencies.Contains(Currency.Scouring) &&
                        !parsed.AllowedCurrencies.Contains(Currency.Exalted), "梦魇允许通货白名单");
            else Require(parsed.AllowedCurrencies is null, "普通地图不限制通货");
        }
    }

    public static void MapEnglishDecimalsAndProfileBoundary()
    {
        const string text = """
            物品类别: 地图
            Rarity: Rare
            Test Map
            --------
            Map Tier: 16
            Monster Level: 83
            Item Quantity: +87.5% (augmented)
            Item Rarity: -12.25% (augmented)
            Monster Pack Size: +33%
            More Currency: +92%
            More Maps: +70%
            More Silk: +35%
            --------
            { Prefix Modifier "Suffix" }
            Monsters deal more damage
            { Suffix Modifier "Prefix" }
            Players are cursed
            --------
            Corrupted
            Unidentified
            """;
        foreach (var classLine in new[] { "物品类别: 地图", "Item Class: Maps", "item class: maps", "ITEM CLASS: MAPS" })
        {
            var mapText = text.Replace("物品类别: 地图", classLine, StringComparison.Ordinal);
            var map = AffixEngine.ParseItem(mapText);
            Equal("地图", map.ItemClass, "中英文地图类别均启用地图档");
            Require(map.Tier == 16 && map.IsCorrupted && map.IsUnidentified && map.PrefixCount == 1 && map.SuffixCount == 1,
                "英文事实与前后缀");
            Equal(6, map.Properties.Count, "英文地图属性完整");
            Equal(87.5m, map.Properties["quantity"], "英文小数");
            Equal(-12.25m, map.Properties["rarity"], "负号小数");
            RequireMapMetadataIsIsolated(map, classLine);
            Require(!map.MatchLines.Contains(classLine) &&
                    !map.MatchCandidates.Any(candidate => candidate.SearchText.Contains(classLine, StringComparison.Ordinal)),
                "大小写不同的地图类别行均不得进入匹配语料");
            Require(new CraftItemSnapshot(mapText).IsCorrupted, "快照仍须扫描原文中的英文腐化标记");
        }
        foreach (var classLine in new[] { "物品类别: 手套", "Item Class: Gloves", "物品类别: 地图片段" })
        {
            var gear = AffixEngine.ParseItem(text.Replace("物品类别: 地图", classLine, StringComparison.Ordinal));
            Require(gear.ItemClass == "" && gear.Properties.Count == 0 && gear.Tier is null &&
                    !gear.IsCorrupted && !gear.IsUnidentified && gear.PrefixCount == 0 && gear.SuffixCount == 0 &&
                    gear.AllowedCurrencies is null && gear.MatchLines.Contains("More Currency: +92%"),
                "只允许明确的中英文地图类别启用地图档；装备语料保持");
        }
    }

    public static void MapRealSamplesParseExpectedFacts()
    {
        var samples = ReadCraftFixture("maps")["cases"]!.AsArray();
        Equal(6, samples.Count, "必须验收全部六份真实地图原文");
        foreach (var sample in samples)
        {
            var id = sample!["id"]!.GetValue<string>();
            var parsed = AffixEngine.ParseItem(sample["text"]!.GetValue<string>());
            var expected = sample["expect"]!.AsObject();
            var properties = expected.Where(entry => entry.Key is "quantity" or "rarity" or "pack_size" or
                    "more_currency" or "more_maps" or "more_silk")
                .ToDictionary(entry => entry.Key, entry => entry.Value!.GetValue<decimal>());
            Equal("地图", parsed.ItemClass, $"{id} 地图档");
            Equal(properties.Count, parsed.Properties.Count, $"{id} 属性不缺失、不补零");
            foreach (var (key, value) in properties)
                Require(parsed.Properties.TryGetValue(key, out var actual) && actual == value, $"{id} 属性 {key} 应为 {value}");
            var prefix = expected["prefix"]!.GetValue<int>();
            var suffix = expected["suffix"]!.GetValue<int>();
            Equal(prefix, parsed.PrefixCount, $"{id} 前缀数");
            Equal(suffix, parsed.SuffixCount, $"{id} 后缀数");
            Equal(prefix + suffix, parsed.ExplicitAffixCount, $"{id} 显式词缀总数");
            Equal(expected["corrupted"]!.GetValue<bool>(), parsed.IsCorrupted, $"{id} 腐化事实");
            Equal(expected["unidentified"]!.GetValue<bool>(), parsed.IsUnidentified, $"{id} 未鉴定事实");
            Require(parsed.Tier == expected["tier"]?.GetValue<int>(), $"{id} 阶级须与原文一致");
            if (expected["restricted"]!.GetValue<bool>())
                Require(parsed.AllowedCurrencies is not null &&
                        parsed.AllowedCurrencies.SetEquals(new[] { Currency.Chaos, "vaal", "deli", "chisel" }),
                    $"{id} 限制通货须恰为混沌石、瓦尔宝珠、雾魇宝珠和钉子");
            else Require(parsed.AllowedCurrencies is null, $"{id} 不应限制通货");
            Console.WriteLine($"INFO 地图真实样本 {id}：属性、前后缀、腐化、未鉴定、通货和阶级全部符合夹具");
        }
    }

    public static void MapRealSamplesExcludeMetadataFromBothMatchViews()
    {
        foreach (var sample in ReadCraftFixture("maps")["cases"]!.AsArray())
        {
            var id = sample!["id"]!.GetValue<string>();
            var parsed = AffixEngine.ParseItem(sample["text"]!.GetValue<string>());
            RequireMapMetadataIsIsolated(parsed, id);
            if (id.StartsWith("white-", StringComparison.Ordinal))
                Require(parsed.MatchLines.Count == 0 && parsed.MatchCandidates.Count == 0,
                    $"{id} 无词缀白图不得留下任何匹配语料");
        }
    }

    public static void MapRealSamplesDoNotMatchMetadataRules()
    {
        string[] phrases = ["地图", "怪物等级", "混沌石", "梦魇", "腐化", "未鉴定", "地图阶级", "只能使用", "使用该物品"];
        foreach (var sample in ReadCraftFixture("maps")["cases"]!.AsArray())
        {
            var id = sample!["id"]!.GetValue<string>();
            var parsed = AffixEngine.ParseItem(sample["text"]!.GetValue<string>());
            foreach (var phrase in phrases)
            {
                var rules = Rules(phrase);
                Equal(0, AffixEngine.CheckAffixes(parsed, rules).PrimaryHits, $"{id} 候选不得误命中元数据：{phrase}");
                Equal(0, AffixEngine.CheckAffixes(parsed.MatchLines, rules).PrimaryHits, $"{id} 行语料不得误命中元数据：{phrase}");
            }
            if (parsed.ExplicitAffixCount > 0)
                Equal(1, AffixEngine.CheckAffixes(parsed, Rules("怪物")).PrimaryHits, $"{id} 真实怪物词缀仍须参与匹配");
        }
    }

    private static void RequireMapMetadataIsIsolated(ItemParseResult parsed, string sample)
    {
        var views = parsed.MatchLines.Select(line => (View: "MatchLines", Text: line))
            .Concat(parsed.MatchCandidates.Select(candidate => (View: "MatchCandidates.SearchText", Text: candidate.SearchText)))
            .Concat(parsed.MatchCandidates.Select(candidate => (View: "MatchCandidates.DisplayText", Text: candidate.DisplayText)));
        foreach (var (view, text) in views)
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            Require(!line.StartsWith("怪物等级", StringComparison.Ordinal) &&
                    !line.StartsWith("Monster Level", StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("地图阶级", StringComparison.Ordinal) &&
                    !line.StartsWith("Map Tier", StringComparison.OrdinalIgnoreCase) &&
                    line is not ("地图（16阶）" or "已腐化" or "已污染" or "未鉴定" or "梦魇地图") &&
                    !line.Equals("Corrupted", StringComparison.OrdinalIgnoreCase) &&
                    !line.Equals("Unidentified", StringComparison.OrdinalIgnoreCase) &&
                    !(line.Contains("只能使用", StringComparison.Ordinal) && line.Contains("修改", StringComparison.Ordinal)) &&
                    !line.StartsWith("在私人地图装置中使用", StringComparison.Ordinal) &&
                    !line.Contains("基底专用", StringComparison.Ordinal) &&
                    !line.Contains("腐化专用", StringComparison.Ordinal) &&
                    !line.StartsWith("区域被起源者回忆影响", StringComparison.Ordinal) &&
                    !line.StartsWith("物品稀有度 +", StringComparison.Ordinal),
                $"{sample} 的 {view} 泄漏地图元数据或基底块：{line}");
        }
    }
}
