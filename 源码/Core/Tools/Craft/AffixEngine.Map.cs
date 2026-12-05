using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiKe.Tools.Craft;

public static partial class AffixEngine
{
    private static readonly FrozenDictionary<string, string> MapPropertyKeys =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["异界掉落"] = "quantity", ["異界掉落"] = "quantity", ["物品数量"] = "quantity",
            ["物品數量"] = "quantity", ["Item Quantity"] = "quantity",
            ["輿圖掉落物"] = "quantity", ["Atlas Drops"] = "quantity",
            ["[AtlasDropScaling|輿圖掉落物]"] = "quantity", ["[AtlasDropScaling|Atlas Drops]"] = "quantity",
            ["物品稀有度"] = "rarity", ["Item Rarity"] = "rarity",
            ["怪物群大小"] = "pack_size", ["Monster Pack Size"] = "pack_size",
            ["更多通货"] = "more_currency", ["更多通貨"] = "more_currency", ["More Currency"] = "more_currency",
            ["更多地图"] = "more_maps", ["更多地圖"] = "more_maps", ["More Maps"] = "more_maps",
            ["更多丝线"] = "more_silk", ["更多絲線"] = "more_silk", ["More Silk"] = "more_silk",
            ["更多綢帶"] = "more_silk", ["更多 綢帶"] = "more_silk", ["More Threads"] = "more_silk",
            ["更多 [Thread|綢帶]"] = "more_silk", ["More [Thread|Threads]"] = "more_silk",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex MapNumber = new(@"^[+\-−]?\d+(?:\.\d+)?(?=[%％\s]|$)");
    private const string MapTierLabel = @"(?:Map Tier|地[图圖](?:[阶階][级級]|等[级級]))";
    private static readonly Regex MapTier = new(
        @"^(?:地[图圖][（(]\s*(\d+)\s*[阶階][）)]|" + MapTierLabel + @"\s*[:：]\s*(\d+))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MapBaseHeader = new(
        @"^[{｛]\s*(?:(?:腐化)?(?:基底[属屬]性|固定[词詞][缀綴])|(?:Corrupted\s+)?Implicit Modifier)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MapMetadataLine = new(
        @"^(?:(?:怪物等[级級]|Monster Level|地[图圖][区區]域|Map Area|更多[圣聖]甲[虫蟲]|More Scarabs|" +
        MapTierLabel + @")\s*[:：]|在私人地[图圖][装裝]置中使用|Travel to (?:a|this) Map by using)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MapCurrencyRestriction = new(
        @"^(?:(?:只[能可]|[仅僅][能可])(?:使)?用.+(?:修改|改造)[.。]?$|(?:Modifiable only with|Can only be modified with)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MapGenericCurrencyRestriction = new(
        @"^(?:可使用特定通[货貨]修改|可透過(?:限定通貨|\[Tier17ValidCurrency\|限定通貨\])調整|" +
        @"Modifiable with (?:Limited Currency|\[Tier17ValidCurrency\|Limited Currency\]))[.。]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly FrozenSet<string> NightmareMapCurrencies =
        new[] { Currency.Chaos, "vaal", "deli", "chisel" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly (string Key, Regex Name)[] MapCurrencyNames =
    [
        (Currency.Chaos, new(@"混沌石|\bChaos Orbs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("vaal", new(@"瓦[尔爾](?:宝珠|寶珠|石)|\bVaal Orbs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("deli", new(@"[雾霧][魇魘](?:宝珠|寶珠)|譫妄玉|迷霧寶珠|\bDelirium Orbs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("chisel", new(@"[钉釘]子|製[图圖]釘|\bChisels?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
    ];

    private static string[] ExtractMapFields(string[] lines, ItemParseResult result)
    {
        var properties = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var filtered = new List<string>();
        HashSet<string>? allowed = null;
        var inItemHeader = true;
        var inBaseBlock = false;
        var hasNightmareMarker = false;
        var hasNightmareBase = false;
        var hasGenericRestriction = false;
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (ReadStatusMarker(line, result)) continue;
            var tierMatch = MapTier.Match(line);
            if (tierMatch.Success)
            {
                if (int.TryParse(tierMatch.Groups[1].Success
                        ? tierMatch.Groups[1].Value : tierMatch.Groups[2].Value, out var tier)) result.Tier = tier;
                continue;
            }
            var colon = line.AsSpan().IndexOfAny(':', '：');
            if (colon >= 0 && MapPropertyKeys.TryGetValue(line[..colon].TrimEnd(), out var key))
            {
                var number = MapNumber.Match(line[(colon + 1)..].TrimStart());
                if (number.Success && decimal.TryParse(number.Value.Replace('−', '-'),
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out var value)) properties[key] = value;
                else result.UnreadableMapProperty ??= line[..colon].TrimEnd();
                continue;
            }
            if (line is "梦魇地图" or "夢魘地圖" || line.Equals("Nightmare Map", StringComparison.OrdinalIgnoreCase))
            {
                hasNightmareMarker = true;
                hasNightmareBase |= inItemHeader;
                continue;
            }
            if (MapGenericCurrencyRestriction.IsMatch(line))
            {
                hasGenericRestriction = true;
                continue;
            }
            if (MapCurrencyRestriction.IsMatch(line))
            {
                var listed = MapCurrencyNames.Where(currency => currency.Name.IsMatch(line))
                    .Select(currency => currency.Key);
                if (allowed is null) allowed = new HashSet<string>(listed, StringComparer.Ordinal);
                else allowed.IntersectWith(listed);
                continue;
            }
            if (MapMetadataLine.IsMatch(line)) continue;
            if (IsSectionSeparator(line))
            {
                inItemHeader = false;
                inBaseBlock = false;
            }
            else if (StartsAffixHeader(line)) inBaseBlock = MapBaseHeader.IsMatch(line);
            if (!inBaseBlock) filtered.Add(rawLine);
        }

        result.Properties = new ReadOnlyDictionary<string, decimal>(properties);
        result.AllowedCurrencies = allowed?.ToFrozenSet(StringComparer.Ordinal);
        // 首段梦魇底材自带既有通货许可，只有泛化尾注或正文提及梦魇时仍无法确认。
        if (result.AllowedCurrencies is null && (hasNightmareMarker || hasGenericRestriction))
            result.AllowedCurrencies = hasNightmareBase ? NightmareMapCurrencies : FrozenSet<string>.Empty;
        return filtered.ToArray();
    }
}
