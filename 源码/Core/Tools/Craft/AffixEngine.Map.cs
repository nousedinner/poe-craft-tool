using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiKe.Tools.Craft;

public static partial class AffixEngine
{
    private static readonly Regex MapClassLine = new(@"^(?:物品类别\s*[:：]\s*地图|Item Class\s*[:：]\s*Maps)$",
        RegexOptions.IgnoreCase);
    private static readonly Regex MapPropertyLine = new(
        @"^(异界掉落|Item Quantity|物品稀有度|Item Rarity|怪物群大小|Monster Pack Size|更多通货|More Currency|更多地图|More Maps|更多丝线|More Silk)\s*[:：]\s*(.*)$",
        RegexOptions.IgnoreCase);
    private static readonly Regex MapNumber = new(@"[+\-−]?\d+(?:\.\d+)?");
    private static readonly Regex MapTier = new(@"(?:地图[（(]\s*(\d+)\s*阶[）)]|(?:Map Tier|地图阶级)\s*[:：]\s*(\d+))",
        RegexOptions.IgnoreCase);
    private static readonly Regex MapBaseHeader = new(@"^\{\s*(?:(?:腐化)?基底[属屬]性|(?:Corrupted\s+)?Implicit Modifier)\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex MapMetadataLine = new(
        @"^(?:(?:怪物等级|Monster Level|地图阶级|Map Tier)\s*[:：]|地图[（(]\s*\d+\s*阶[）)]$|梦魇地图$|在私人地图装置中使用)",
        RegexOptions.IgnoreCase);

    private static ItemParseResult ParseMap(string text, bool includeFracturedAffixes)
    {
        var properties = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var filtered = new List<string>();
        int? tier = null;
        var corrupted = false;
        var unidentified = false;
        HashSet<string>? allowed = null;
        var inBaseBlock = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            var isCorruptedLine = line is "已腐化" or "已污染" || line.Equals("Corrupted", StringComparison.OrdinalIgnoreCase);
            var isUnidentifiedLine = line == "未鉴定" || line.Equals("Unidentified", StringComparison.OrdinalIgnoreCase);
            corrupted |= isCorruptedLine;
            unidentified |= isUnidentifiedLine;
            var tierMatch = MapTier.Match(line);
            if (tierMatch.Success && int.TryParse(tierMatch.Groups[1].Success
                    ? tierMatch.Groups[1].Value : tierMatch.Groups[2].Value, out var parsedTier)) tier = parsedTier;
            var property = MapPropertyLine.Match(line);
            if (property.Success)
            {
                var key = property.Groups[1].Value.ToLowerInvariant() switch
                {
                    "异界掉落" or "item quantity" => "quantity",
                    "物品稀有度" or "item rarity" => "rarity",
                    "怪物群大小" or "monster pack size" => "pack_size",
                    "更多通货" or "more currency" => "more_currency",
                    "更多地图" or "more maps" => "more_maps",
                    _ => "more_silk",
                };
                var number = MapNumber.Match(property.Groups[2].Value);
                if (number.Success && decimal.TryParse(number.Value.Replace('−', '-'),
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out var value)) properties[key] = value;
                // 即使数值损坏，属性行也不进入词缀语料。
                continue;
            }
            if (line.StartsWith("只能使用", StringComparison.Ordinal) && line.EndsWith("修改", StringComparison.Ordinal))
            {
                allowed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (name, key) in new[] { ("混沌石", Currency.Chaos), ("瓦尔宝珠", "vaal"),
                             ("雾魇宝珠", "deli"), ("钉子", "chisel") })
                    if (line.Contains(name, StringComparison.Ordinal)) allowed.Add(key);
                continue;
            }
            // 先提取地图事实，再移除地图专用元数据；装备档的过滤与匹配保持原样。
            if (isCorruptedLine || isUnidentifiedLine || MapClassLine.IsMatch(line) || MapMetadataLine.IsMatch(line))
                continue;
            if (line.Length == 0 || line.StartsWith("--------", StringComparison.Ordinal) || line.StartsWith('{'))
                inBaseBlock = MapBaseHeader.IsMatch(line);
            if (!inBaseBlock) filtered.Add(rawLine);
        }

        var result = ParseEquipment(string.Join('\n', filtered), includeFracturedAffixes);
        result.ItemClass = "地图";
        result.Properties = new ReadOnlyDictionary<string, decimal>(properties);
        result.Tier = tier;
        result.IsCorrupted = corrupted;
        result.IsUnidentified = unidentified;
        result.AllowedCurrencies = allowed?.ToFrozenSet(StringComparer.Ordinal);
        foreach (var affix in result.ExplicitAffixes)
        {
            if (Regex.IsMatch(affix.Header, @"^\{\s*(?:破碎的\s+|Fractured\s+)?(?:前[缀綴]|Prefix\b)", RegexOptions.IgnoreCase)) result.PrefixCount++;
            else if (Regex.IsMatch(affix.Header, @"^\{\s*(?:破碎的\s+|Fractured\s+)?(?:[后後][缀綴]|Suffix\b)", RegexOptions.IgnoreCase)) result.SuffixCount++;
        }
        return result;
    }
}
