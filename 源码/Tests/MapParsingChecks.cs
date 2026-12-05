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
            Require(new CraftItemSnapshot(mapText).IsCorrupted, "快照使用同一份英文腐化事实");
        }
        foreach (var classLine in new[] { "物品类别: 手套", "Item Class: Gloves", "物品类别: 地图片段" })
        {
            var gear = AffixEngine.ParseItem(text.Replace("物品类别: 地图", classLine, StringComparison.Ordinal));
            Require(gear.ItemClass == classLine[(classLine.IndexOf(':') + 1)..].Trim() && !gear.IsMap &&
                    gear.Properties.Count == 0 && gear.Tier is null &&
                    gear.IsCorrupted && gear.IsUnidentified && gear.PrefixCount == 1 && gear.SuffixCount == 1 &&
                    gear.AllowedCurrencies is null && gear.MatchLines.Contains("More Currency: +92%"),
                "装备和地图共享类别、状态及前后缀识别，地图专用属性仍按类别提取");
        }
    }

    public static void LocalizedMapFieldsAndRestrictionsShareFacts()
    {
        // 繁体字段来自 Awakened PoE Trade-zh-TW 的 cmn-Hant/map-rare-01 样本。
        (string ClassLine, string RarityLine, string Tier, string Quantity, string Rarity, string Pack,
            string Currency, string Maps, string Silk, string Unidentified, string Corrupted, string Restriction)[] formats =
        {
            ("物品类别: 地图", "稀有度: 稀有", "地图阶级: 16",
                "物品数量", "物品稀有度", "怪物群大小", "更多通货", "更多地图", "更多丝线",
                "未鉴定", "已污染", "只能使用混沌石、瓦尔宝珠、雾魇宝珠和钉子修改"),
            ("物品種類：地圖", "稀有度: 稀有", "地圖階級：16",
                "物品數量", "物品稀有度", "怪物群大小", "更多通貨", "更多地圖", "更多絲線", "未鑑定", "已汙染",
                "只能使用混沌石、瓦爾寶珠、迷霧寶珠和釘子修改"),
            ("Item Class: Maps", "Rarity: Rare", "Map Tier: 16",
                "Item Quantity", "Item Rarity", "Monster Pack Size", "More Currency", "More Maps", "More Silk",
                "Unidentified", "Corrupted", "Modifiable only with Chaos Orbs, Vaal Orbs, Delirium Orbs and Chisels"),
        };
        foreach (var language in formats)
        {
            var text = $"{language.ClassLine}\r\n{language.RarityLine}\r\n区域名\r\n---\r\n\r\n{language.Tier}\r\n" +
                       $"{language.Quantity}：+84% (augmented)\r\n{language.Rarity}: −2.5%\r\n{language.Pack}: +62%\r\n" +
                       $"{language.Currency}: +47%\r\n{language.Maps}: +35%\r\n{language.Silk}: +20%\r\n-----\r\n" +
                       $"{{ 固定詞綴 }}\r\n\r\n固定词缀哨兵\r\n{language.Corrupted}\r\n----------\r\n" +
                       "{▲ 前綴詞綴 \"地图词缀\" }\r\n狼\r\n{ ▽ Suffix Modifier \"Test\" }\r\n熊\r\n---\r\n" +
                       $"{language.Restriction}\r\n{language.Unidentified}";
            var parsed = AffixEngine.ParseItem(text);
            Require(parsed.IsMap && parsed.IsCorrupted && parsed.IsUnidentified && parsed.Tier == 16,
                $"{language.ClassLine} 类别、阶级、腐化和鉴定");
            Require(parsed.UnreadableMapProperty is null && parsed.Properties.Count == 6,
                $"{language.ClassLine} 应完整读取六种已有地图属性");
            Equal(84m, parsed.Properties["quantity"], "掉落数量");
            Equal(-2.5m, parsed.Properties["rarity"], "稀有度负数");
            Equal(62m, parsed.Properties["pack_size"], "怪物群大小");
            Equal(47m, parsed.Properties["more_currency"], "额外通货");
            Equal(35m, parsed.Properties["more_maps"], "额外地图");
            Equal(20m, parsed.Properties["more_silk"], "额外丝线");
            Require(parsed.AllowedCurrencies is { } allowed &&
                    allowed.SetEquals(new[] { Currency.Chaos, "vaal", "deli", "chisel" }), "梦魇通货许可");
            Require(parsed.PrefixCount == 1 && parsed.SuffixCount == 1 && parsed.ExplicitAffixCount == 2,
                "地图使用共同的显式词缀分类");
            Require(!parsed.MatchLines.Contains("固定词缀哨兵") && !parsed.MatchLines.Contains(language.Restriction) &&
                    !parsed.MatchLines.Any(line => line.StartsWith(language.Quantity, StringComparison.Ordinal)),
                "固定词缀、通货权限及地图属性不得进入地图匹配语料");
        }

        var gear = AffixEngine.ParseItem("物品種類：手套\n稀有度: 稀有\n測試手套\n---\n物品種類: 地圖\n物品數量: +10%");
        Require(!gear.IsMap && gear.Properties.Count == 0, "正文中的地图类别形状不会改变物品类别");
    }

    public static void MapRealSamplesParseExpectedFacts()
    {
        var samples = ReadCraftFixture("maps")["cases"]!.AsArray();
        Equal(11, samples.Count, "必须验收全部十一份真实地图原文");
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

    internal static string ReadMapFixtureText(string id)
        => ReadCraftFixture("maps")["cases"]!.AsArray()
            .Single(sample => sample!["id"]!.GetValue<string>() == id)!["text"]!.GetValue<string>();

    // 3.30.0.6 客户端 ClientStrings 的 ItemPopupUnmodifiableExceptChaosOrbs。
    // 这里把核实的底材和字段放入既有夹具，未使用玩家的整张繁中复制文本。
    internal const string TraditionalNightmareFooter = "可透過限定通貨調整";
    private const string EnglishNightmareFooter = "Modifiable with Limited Currency";

    internal static string UseTraditionalNightmareFields(string text) => text
        .Replace("物品类别: 地图", "物品種類: 地圖", StringComparison.Ordinal)
        .Replace("梦魇地图", "夢魘地圖", StringComparison.Ordinal)
        .Replace("异界掉落:", "輿圖掉落物:", StringComparison.Ordinal)
        .Replace("更多丝线:", "更多 綢帶:", StringComparison.Ordinal)
        .Replace("前缀属性", "前綴屬性", StringComparison.Ordinal)
        .Replace("后缀属性", "後綴屬性", StringComparison.Ordinal)
        .Replace("可使用特定通货修改", TraditionalNightmareFooter, StringComparison.Ordinal);

    public static void MapNightmareHeaderWorksAcrossClientLanguages()
    {
        var sample = ReadMapFixtureText("nightmare-generic-restriction");
        var traditional = UseTraditionalNightmareFields(sample);
        var english = sample
            .Replace("物品类别: 地图", "Item Class: Maps", StringComparison.Ordinal)
            .Replace("稀 有 度: 稀有", "Rarity: Rare", StringComparison.Ordinal)
            .Replace("梦魇地图", "Nightmare Map", StringComparison.Ordinal)
            .Replace("异界掉落:", "Atlas Drops:", StringComparison.Ordinal)
            .Replace("物品稀有度:", "Item Rarity:", StringComparison.Ordinal)
            .Replace("怪物群大小:", "Monster Pack Size:", StringComparison.Ordinal)
            .Replace("更多丝线:", "More Threads:", StringComparison.Ordinal)
            .Replace("前缀属性", "Prefix Modifier", StringComparison.Ordinal)
            .Replace("后缀属性", "Suffix Modifier", StringComparison.Ordinal)
            .Replace("可使用特定通货修改", EnglishNightmareFooter, StringComparison.Ordinal);
        string[] currencies = [Currency.Chaos, "vaal", "deli", "chisel"];
        foreach (var (language, text, footer, keyword, baseName) in new[]
                 {
                     ("繁中", traditional, TraditionalNightmareFooter, "限定通貨", "夢魘地圖"),
                     ("英文", english, EnglishNightmareFooter, "Limited Currency", "Nightmare Map"),
                     ("简中", sample, "可使用特定通货修改", "特定通货", "梦魇地图"),
                 })
        {
            var parsed = AffixEngine.ParseItem(text);
            Require(parsed.AllowedCurrencies is { } allowed && allowed.SetEquals(currencies),
                $"{language} 当前客户端尾注应识别梦魇地图的既有通货");
            Require(parsed.IsMap && parsed.PrefixCount == 3 && parsed.SuffixCount == 3 &&
                    parsed.Properties.GetValueOrDefault("quantity") == 102 &&
                    parsed.Properties.GetValueOrDefault("more_silk") == 89,
                $"{language} 地图类别、前后缀、掉落和丝线应按实际字段读取");
            Require(!parsed.MatchLines.Any(line => line.Contains(footer, StringComparison.Ordinal)) &&
                    !parsed.MatchCandidates.Any(candidate => candidate.SearchText.Contains(footer, StringComparison.Ordinal)),
                $"{language} 尾注不能进入词缀匹配");

            var noFooter = AffixEngine.ParseItem(text.Replace(footer, "", StringComparison.Ordinal));
            Require(noFooter.AllowedCurrencies is { } without && without.SetEquals(currencies),
                $"{language} 梦魇底材应在缺少尾注时继续使用既有通货");
            var noNightmareBase = AffixEngine.ParseItem(text.Replace("\n" + baseName + "\n", "\n", StringComparison.Ordinal));
            Require(noNightmareBase.AllowedCurrencies is { Count: 0 },
                $"{language} 泛化尾注不能单独确认地图的可用通货");
            if (language == "简中") continue;
            var rawFooter = footer.Replace(keyword, $"[Tier17ValidCurrency|{keyword}]", StringComparison.Ordinal);
            var raw = AffixEngine.ParseItem(text.Replace(footer, rawFooter, StringComparison.Ordinal));
            Require(raw.AllowedCurrencies is { } rawAllowed && rawAllowed.SetEquals(currencies) &&
                    !raw.MatchLines.Contains(rawFooter) &&
                    !raw.MatchCandidates.Any(candidate => candidate.SearchText.Contains(rawFooter, StringComparison.Ordinal)),
                $"{language} 原始关键词标记同样是地图元数据");
        }

        foreach (var (text, dropLabel, threadLabel, thread) in new[]
                 {
                     (traditional, "輿圖掉落物", "更多 綢帶", "綢帶"),
                     (english, "Atlas Drops", "More Threads", "Threads"),
                 })
        {
            var raw = AffixEngine.ParseItem(text
                .Replace(dropLabel, $"[AtlasDropScaling|{dropLabel}]", StringComparison.Ordinal)
                .Replace(threadLabel, threadLabel.Replace(thread, $"[Thread|{thread}]", StringComparison.Ordinal), StringComparison.Ordinal));
            Require(raw.Properties.GetValueOrDefault("quantity") == 102 && raw.Properties.GetValueOrDefault("more_silk") == 89,
                "含原始关键词标记的地图字段应保留实际属性值");
        }
    }

    public static void MapGenericCurrencyRestrictionUsesNightmareBaseAndRespectsExplicitList()
    {
        const string footer = "可使用特定通货修改";
        var sample = ReadMapFixtureText("nightmare-generic-restriction");
        var traditional = sample.Replace("物品类别: 地图", "物品種類：地圖", StringComparison.Ordinal)
            .Replace("梦魇地图", "夢魘地圖", StringComparison.Ordinal)
            .Replace(footer, "可使用特定通貨修改。", StringComparison.Ordinal);
        var parsed = AffixEngine.ParseItem(traditional);
        Require(parsed.AllowedCurrencies is { } currencies &&
                currencies.SetEquals(new[] { Currency.Chaos, "vaal", "deli", "chisel" }), "繁体尾注应还原梦魇通货白名单");
        RequireMapMetadataIsIsolated(parsed, "合成繁体梦魇");

        var explicitList = sample.Replace(footer, footer + "\n只能使用瓦尔宝珠修改", StringComparison.Ordinal);
        Require(AffixEngine.ParseItem(explicitList).AllowedCurrencies is { } listed && listed.SetEquals(new[] { "vaal" }),
            "明确列出的通货优先于梦魇默认白名单");
        var unknownList = explicitList.Replace("瓦尔宝珠", "未知通货", StringComparison.Ordinal);
        Require(AffixEngine.ParseItem(unknownList).AllowedCurrencies is { Count: 0 },
            "无法识别的显式说明不能回退为梦魇默认白名单");
    }

    public static void RareOnlyMapSuffixMatchesAsOneAffix()
    {
        var simple = ReadMapFixtureText("rare-only-t16-ghorr");
        var traditionalHeader = simple.Replace("{ 仅限稀有 后缀属性", "{ ▽ 僅限稀有 後綴屬性", StringComparison.Ordinal);
        foreach (var text in new[] { simple, traditionalHeader })
        {
            var parsed = AffixEngine.ParseItem(text);
            var rules = Rules("咕尔之");
            rules.PrimaryAffixes.Add(new AffixRule { Text = "咕尔唤魂者" });
            Equal(1, AffixEngine.CheckAffixes(parsed, rules).PrimaryHits, "特殊后缀的名称和正文应共享同一个命中");
            Equal(3, parsed.SuffixCount, "简繁体特殊后缀均应占用后缀位");
            Require(!parsed.IsFractured, "仅限稀有标记不能算作破碎");
            rules.ExcludeAffixes.Add(new AffixRule { Text = "咕尔唤魂者" });
            Require(AffixEngine.CheckAffixes(parsed, rules).HasExclude, "特殊后缀仍参与排除词缀");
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
        string[] phrases = ["地图", "怪物等级", "混沌石", "梦魇", "腐化", "未鉴定", "地图阶级", "只能使用", "使用该物品", "特定通货修改"];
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
                    !line.StartsWith("可使用特定通货修改", StringComparison.Ordinal) &&
                    !line.StartsWith("可使用特定通貨修改", StringComparison.Ordinal) &&
                    !line.StartsWith("在私人地图装置中使用", StringComparison.Ordinal) &&
                    !line.Contains("基底专用", StringComparison.Ordinal) &&
                    !line.Contains("腐化专用", StringComparison.Ordinal) &&
                    !line.StartsWith("区域被起源者回忆影响", StringComparison.Ordinal) &&
                    !line.StartsWith("物品稀有度 +", StringComparison.Ordinal),
                $"{sample} 的 {view} 泄漏地图元数据或基底块：{line}");
        }
    }
}
