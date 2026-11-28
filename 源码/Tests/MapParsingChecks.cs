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
        // 仓库尚无四张原始地图文件；这些是明确标记的内联覆盖语料，不冒充实机剪贴板。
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
                       sample.Properties + "\n--------\n{ 基底属性 }\n基底专用匹配哨兵\n" +
                       "{ 腐化基底属性 }\n腐化专用匹配哨兵\n--------\n" + sample.Affixes + "\n--------\n" + sample.Tail;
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
            Item Quantity: +87.5% (augmented)
            Item Rarity: -12.25% (augmented)
            Monster Pack Size: +33%
            More Currency: +92%
            More Maps: +70%
            More Silk: +35%
            --------
            { Prefix Modifier "Monster" }
            Monsters deal more damage
            { Suffix Modifier "Curse" }
            Players are cursed
            --------
            Corrupted
            Unidentified
            """;
        var map = AffixEngine.ParseItem(text);
        Require(map.Tier == 16 && map.IsCorrupted && map.IsUnidentified && map.PrefixCount == 1 && map.SuffixCount == 1,
            "英文事实与前后缀");
        Equal(87.5m, map.Properties["quantity"], "英文小数");
        Equal(-12.25m, map.Properties["rarity"], "负号小数");
        foreach (var classLine in new[] { "物品类别: 手套", "Item Class: Maps", "物品类别: 地图片段" })
        {
            var gear = AffixEngine.ParseItem(text.Replace("物品类别: 地图", classLine, StringComparison.Ordinal));
            Require(gear.ItemClass == "" && gear.Properties.Count == 0 && gear.Tier is null &&
                    !gear.IsCorrupted && !gear.IsUnidentified && gear.PrefixCount == 0 && gear.SuffixCount == 0 &&
                    gear.AllowedCurrencies is null && gear.MatchLines.Contains("More Currency: +92%"),
                "只允许明确的中文地图类别启用地图档；装备语料保持");
        }
    }
}
