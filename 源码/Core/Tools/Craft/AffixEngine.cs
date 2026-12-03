using System.Text.RegularExpressions;

namespace ShiKe.Tools.Craft;

/// <summary>
/// 词缀解析与匹配引擎。
/// 行为按 DEV_GUIDE §60-98 + 方案 §6 铁律实现（用户 2026-08-04 拍板：装备名字参与匹配）：
/// - 按行处理，跳过空行与 -------- 分段符
/// - 按字段边界过滤简繁中文和英文元数据行（铁律 #3）
/// - ⚠️ 装备名字/基础类型必须保留参与匹配（铁律 #1：宽松匹配是设计意图，不过滤）
/// - 匹配语料与真实词缀数量分离：装备名可匹配，但不计入前/后缀数量
/// - 匹配：排除优先 → 主 → 次；同一实际候选在主/次词缀池之间也只能贡献一次；子串匹配，无数值范围（未实现功能）
/// </summary>
public static partial class AffixEngine
{
    /// <summary>
    /// 元数据字段（DEV_GUIDE §66-88 完整列表 + 品质）。只匹配字段名后的冒号，
    /// 不能因正文以“插槽”“物理伤害”等字样开头而吞掉整条词缀。
    /// </summary>
    private static readonly Regex[] SkipPatterns = new[]
    {
        // 简繁中文。只兼容元数据字段的字形，匹配正文保持原文，不自动转换用户规则。
        @"^稀\s*有\s*度",
        @"^物品等[级級]",
        @"^需求",
        @"^等[级級]",
        @"^敏捷", @"^力量", @"^智慧",
        @"^插槽",
        @"^物理[伤傷]害",
        @"^火焰，冰霜，[闪閃][电電][伤傷]害",
        @"^火焰[伤傷]害", @"^冰霜[伤傷]害", @"^[闪閃][电電][伤傷]害",
        @"^攻[击擊]暴[击擊]率",
        @"^每秒攻[击擊]次[数數]",
        @"^出售[获獲]得通[货貨]",
        @"^品[质質]",
        // 通货/可堆叠道具的堆叠数量是元数据，不是物品属性。
        @"^堆[叠疊][数數]量",
        // 英文
        @"^Rarity", @"^Item Level", @"^Requirements", @"^Level",
        @"^Sockets", @"^Quality", @"^Physical Damage", @"^Elemental Damage",
        @"^Fire Damage", @"^Cold Damage", @"^Lightning Damage",
        @"^Critical Strike Chance", @"^Attacks per Second",
        @"^Stack Size",
    }.Select(pattern => pattern + @"\s*[:：]")
     // 需求分节可以独占一行；英文旧格式的 Requires / Vendor 值可以直接跟在空格后。
     .Concat(new[] { @"^需求$", @"^Requires(?:\s|[:：]|$)", @"^Vendor(?:\s|[:：]|$)" })
     .Select(pattern => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
     .ToArray();

    // 首次解析时保存固定表达式，避免35条过滤规则反复挤出静态Regex缓存。
    private static readonly Regex ChineseRarity = new(@"^稀\s*有\s*度\s*[:：]\s*(\S+)");
    private static readonly Regex EnglishRarity = new(@"^Rarity\s*[:：]\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ItemClassField = new(
        @"^[^\S\r\n]*(?:物品(?:[类類][别別]|[种種][类類])|Item[^\S\r\n]+Class)[^\S\r\n]*[:：]([^\r\n]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const string AffixDecoration = @"[\s▲▽]*";
    private const string ChineseAffixEnding = @"(?:[属屬]性|[词詞][缀綴])?";
    // 「仅限稀有」是前后缀类型前的修饰标记，带此标记的词缀仍占正常词缀位。
    private static readonly Regex ExplicitAffixHeader = new(
        @"^[{｛]" + AffixDecoration +
        @"(?:(?:(?<fractured>破碎的|破裂的|Fractured)|[仅僅]限稀有)\s+" + AffixDecoration + @")?" +
        @"(?:(?<prefix>前[缀綴]" + ChineseAffixEnding + @"|Prefix\s+Modifier)|" +
        @"[后後][缀綴]" + ChineseAffixEnding + @"|Suffix\s+Modifier)" +
        @"(?=[\s""“＂「『}｝])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// 解析物品文本为双视图：MatchLines 用于宽松匹配；ExplicitAffixes 用于真实词缀计数。
    /// 高级描述中的显式词缀头形如 { 前缀属性 ... } / { 後綴 ... } / { Prefix Modifier ... }。
    /// 破碎词缀占用真实词缀位是解析层的固有事实，不提供调用方开关。
    /// </summary>
    public static ItemParseResult ParseItem(string clipboardText)
    {
        var text = TrimItemStart(clipboardText);
        var itemClass = ItemClassField.Match(text).Groups[1].Value.Trim();
        var result = new ItemParseResult
        {
            ItemClass = itemClass is "地图" or "地圖" || itemClass.Equals("Maps", StringComparison.OrdinalIgnoreCase)
                ? ItemParseResult.MapClass
                : itemClass,
        };
        var lines = text.Split('\n');
        if (result.IsMap) lines = ExtractMapFields(lines, result);
        return ParseAffixes(lines, result);
    }

    internal static bool HasItemClassHeader(string clipboardText) => ItemClassField.IsMatch(TrimItemStart(clipboardText));

    private static string TrimItemStart(string text) => text.TrimStart().TrimStart('\uFEFF').TrimStart();

    // 复制组合选择只检查属性头是否存在，完整解析留到比较物品文本之后。
    internal static bool HasAffixHeaderLine(string clipboardText)
    {
        var text = clipboardText.AsSpan();
        foreach (var line in text.Split('\n'))
        {
            if (StartsAffixHeader(text[line].TrimStart())) return true;
        }
        return false;
    }

    private static ItemParseResult ParseAffixes(string[] rawLines, ItemParseResult result)
    {
        var rarityLineIndex = -1;
        for (var i = 0; i < rawLines.Length; i++)
        {
            var rarity = ParseRarity(rawLines[i].Trim());
            if (rarity == ItemRarity.Unknown) continue;
            result.Rarity = rarity;
            rarityLineIndex = i;
            break;
        }

        result.ItemName = FindName(rawLines, rarityLineIndex);

        // 通货/可堆叠道具：稀有度一行为「通货」，正文是效果列表与使用说明而不是词缀。
        // 描述里会成段出现「最大生命」「生命偷取」「品质」等字样，参与匹配必然误命中，
        // 因此这里只保留名称一个候选（庄园工艺按名称前缀识别道具），装备路径不受影响。
        if (result.IsCurrencyItem)
        {
            if (result.ItemName.Length > 0)
            {
                result.MatchLines.Add(result.ItemName);
                result.MatchCandidates.Add(new ItemMatchCandidate
                {
                    DisplayText = result.ItemName,
                    SearchText = result.ItemName,
                });
            }
            return result;
        }

        var matchLinesByIndex = new Dictionary<int, string>();
        for (var i = 0; i < rawLines.Length; i++)
        {
            var line = rawLines[i].Trim();
            if (line.Length == 0 || IsSectionSeparator(line)) continue;

            if (!result.IsMap) ReadStatusMarker(line, result);
            if (IsSkipped(line) || IsParentheticalNote(line)) continue;

            result.MatchLines.Add(line);
            matchLinesByIndex[i] = line;
        }

        // 同一词缀头的分类同时供计数、匹配和通货判定使用。
        var explicitLineIndices = new HashSet<int>();
        var explicitCandidatesByStartIndex = new Dictionary<int, ItemMatchCandidate>();
        for (var i = 0; i < rawLines.Length; i++)
        {
            var header = rawLines[i].Trim();
            if (!StartsAffixHeader(header)) continue;
            var match = ExplicitAffixHeader.Match(header);
            result.RecordHeaderLine(match.Success);
            if (!match.Success) continue;
            if (match.Groups["prefix"].Success) result.PrefixCount++;
            else result.SuffixCount++;
            var affix = new ParsedItemAffix { Header = header, IsFractured = match.Groups["fractured"].Success };
            result.IsFractured |= affix.IsFractured;
            explicitLineIndices.Add(i);
            for (var j = i + 1; j < rawLines.Length; j++)
            {
                var description = rawLines[j].Trim();
                if (description.Length == 0 || IsSectionSeparator(description) || StartsAffixHeader(description))
                    break;
                if (!matchLinesByIndex.TryGetValue(j, out var matchedDescription)) continue;
                affix.DescriptionLines.Add(matchedDescription);
                explicitLineIndices.Add(j);
            }
            result.ExplicitAffixes.Add(affix);
            explicitCandidatesByStartIndex[i] = new ItemMatchCandidate
            {
                DisplayText = affix.SearchText,
                SearchText = affix.SearchText,
                IsExplicitAffix = true,
            };
        }

        // 匹配单元保持原始顺序。一个显式词缀的属性头+描述合并为一个候选，
        // 因此同一词缀不能被同一规则池里的多条规则重复消费。
        for (var i = 0; i < rawLines.Length; i++)
        {
            if (explicitCandidatesByStartIndex.TryGetValue(i, out var affixCandidate))
            {
                result.MatchCandidates.Add(affixCandidate);
                continue;
            }
            if (explicitLineIndices.Contains(i)) continue;
            if (!matchLinesByIndex.TryGetValue(i, out var line)) continue;
            result.MatchCandidates.Add(new ItemMatchCandidate { DisplayText = line, SearchText = line });
        }

        return result;
    }

    /// <summary>兼容现有调用：返回用于宽松匹配的文本行。</summary>
    public static List<string> ParseItemText(string clipboardText) => ParseItem(clipboardText).MatchLines;

    /// <summary>真实显式前/后缀总数。</summary>
    public static int GetAffixCount(string itemText) => ParseItem(itemText).ExplicitAffixCount;

    /// <summary>
    /// 名称行：稀有度之后的第一个非空行（遇到分段符即停止）。
    /// 装备的名称与基础类型同在首段，只取第一行；通货的首段就只有道具名。
    /// </summary>
    private static string FindName(string[] rawLines, int rarityLineIndex)
    {
        if (rarityLineIndex < 0) return "";
        for (var i = rarityLineIndex + 1; i < rawLines.Length; i++)
        {
            var line = rawLines[i].Trim();
            if (line.Length == 0) continue;
            if (IsSectionSeparator(line)) return "";
            return line;
        }
        return "";
    }

    private static ItemRarity ParseRarity(string line)
    {
        var chinese = ChineseRarity.Match(line);
        if (chinese.Success)
        {
            return chinese.Groups[1].Value switch
            {
                "普通" => ItemRarity.Normal,
                "魔法" => ItemRarity.Magic,
                "稀有" => ItemRarity.Rare,
                "传奇" or "傳奇" => ItemRarity.Unique,
                // 可堆叠通货/道具（化石、精华、催化剂、圣油等）。
                "通货" or "通貨" => ItemRarity.Currency,
                _ => ItemRarity.Unknown,
            };
        }

        var english = EnglishRarity.Match(line);
        if (!english.Success) return ItemRarity.Unknown;
        return english.Groups[1].Value.ToLowerInvariant() switch
        {
            "normal" => ItemRarity.Normal,
            "magic" => ItemRarity.Magic,
            "rare" => ItemRarity.Rare,
            "unique" => ItemRarity.Unique,
            "currency" => ItemRarity.Currency,
            _ => ItemRarity.Unknown,
        };
    }

    private static bool StartsAffixHeader(ReadOnlySpan<char> line) => !line.IsEmpty && line[0] is '{' or '｛';

    private static bool IsSectionSeparator(ReadOnlySpan<char> line) => line.Length >= 3 && !line.ContainsAnyExcept('-');

    private static bool ReadStatusMarker(string line, ItemParseResult result)
    {
        var corrupted = line is "已污染" or "已汙染" or "已腐化" || line.Equals("Corrupted", StringComparison.OrdinalIgnoreCase);
        var unidentified = line is "未鉴定" or "未鑑定" || line.Equals("Unidentified", StringComparison.OrdinalIgnoreCase);
        result.IsCorrupted |= corrupted;
        result.IsUnidentified |= unidentified;
        result.IsFractured |= line is "分裂之物" or "破裂物品" || line.Equals("Fractured Item", StringComparison.OrdinalIgnoreCase);
        return corrupted || unidentified;
    }

    private static bool IsParentheticalNote(string line)
        => (line.StartsWith('(') && line.EndsWith(')')) ||
           (line.StartsWith('（') && line.EndsWith('）'));

    private static bool IsSkipped(string line)
    {
        if (ItemClassField.IsMatch(line)) return true;
        foreach (var pattern in SkipPatterns)
        {
            if (pattern.IsMatch(line)) return true;
        }
        return false;
    }

    /// <summary>
    /// 检查词缀行是否满足规则（对齐 DEV_GUIDE §92-97 + Python check_affixes）：
    /// 排除优先 → 命中即 early return（终检/循环中均判失败，铁律 #7）；
    /// 每条规则和每个候选至多使用一次；先最大化主命中，再在保留主命中的前提下分配次池。
    /// </summary>
    public static AffixCheckResult CheckAffixes(List<string> affixLines, CraftRules rules)
        => CheckAffixes(
            affixLines.Select(line => new ItemMatchCandidate { DisplayText = line, SearchText = line }).ToList(),
            rules.PrimaryAffixes, rules.SecondaryAffixes, rules.ExcludeAffixes);

    /// <summary>使用结构化解析结果检查规则；显式词缀头和描述作为一个不可重复消费的候选。</summary>
    public static AffixCheckResult CheckAffixes(ItemParseResult parsed, CraftRules rules)
        => CheckAffixes(parsed, rules.PrimaryAffixes, rules.SecondaryAffixes, rules.ExcludeAffixes);

    /// <summary>每组独立调用原分配算法；主/次池仍共用一份不可重复消费的候选。</summary>
    public static AffixCheckResult CheckAffixes(ItemParseResult parsed, GoalGroup group,
        IReadOnlyList<AffixRule> excludeAffixes)
        => CheckAffixes(parsed, group.PrimaryAffixes, group.SecondaryAffixes, excludeAffixes);

    public static AffixCheckResult CheckAffixes(ItemParseResult parsed, IReadOnlyList<AffixRule> primaryAffixes,
        IReadOnlyList<AffixRule> secondaryAffixes, IReadOnlyList<AffixRule> excludeAffixes)
    {
        var result = CheckAffixes(parsed.MatchCandidates, primaryAffixes, secondaryAffixes, excludeAffixes);
        result.ParsedItem = parsed;
        return result;
    }

    private static AffixCheckResult CheckAffixes(List<ItemMatchCandidate> candidates,
        IReadOnlyList<AffixRule> primaryAffixes, IReadOnlyList<AffixRule> secondaryAffixes,
        IReadOnlyList<AffixRule> excludeAffixes)
    {
        var result = new AffixCheckResult();

        // 1. 排除优先
        foreach (var rule in excludeAffixes)
        {
            foreach (var candidate in candidates)
            {
                if (rule.Matches(candidate.SearchText))
                {
                    result.HasExclude = true;
                    result.MatchedExclude.Add(candidate.DisplayText);
                    result.MatchedExcludeRules.Add(rule.Text);
                    return result;
                }
            }
        }

        // 存在显式对应的规则只连接显式块，不允许再用魔法名称制造重复命中；
        // 没有显式对应才使用原来的装备名/基础类型后备。
        var allRules = primaryAffixes.Concat(secondaryAffixes).ToArray();
        var matches = new List<int>[allRules.Length];
        for (var ruleIndex = 0; ruleIndex < allRules.Length; ruleIndex++)
        {
            var eligible = matches[ruleIndex] = [];
            for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
            {
                var candidate = candidates[candidateIndex];
                if (candidate.IsExplicitAffix && allRules[ruleIndex].Matches(candidate.SearchText))
                    eligible.Add(candidateIndex);
            }
            if (eligible.Count > 0) continue;
            for (var candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
            {
                var candidate = candidates[candidateIndex];
                if (!candidate.IsExplicitAffix && allRules[ruleIndex].Matches(candidate.SearchText))
                    eligible.Add(candidateIndex);
            }
        }

        var candidateOwners = new int[candidates.Count];
        var ruleCandidates = new int[allRules.Length];
        Array.Fill(candidateOwners, -1);
        Array.Fill(ruleCandidates, -1);
        var visited = new bool[candidates.Count];

        // 先处理主池，再处理次池。增广路径可以移动已有配对，但不能丢弃主池命中。
        // 不按RequiredHits截断主池消费，保持既有主池优先和实际命中数量语义。
        for (var ruleIndex = 0; ruleIndex < allRules.Length; ruleIndex++)
        {
            Array.Clear(visited);
            TryAssign(ruleIndex);
        }

        // 明细沿用用户的规则顺序，数量来自最终的独立配对。
        for (var ruleIndex = 0; ruleIndex < allRules.Length; ruleIndex++)
        {
            var candidateIndex = ruleCandidates[ruleIndex];
            if (candidateIndex < 0) continue;
            if (ruleIndex < primaryAffixes.Count)
            {
                result.PrimaryHits++;
                result.MatchedPrimary.Add(candidates[candidateIndex].DisplayText);
                result.MatchedPrimaryRules.Add(allRules[ruleIndex].Text);
            }
            else
            {
                result.SecondaryHits++;
                result.MatchedSecondary.Add(candidates[candidateIndex].DisplayText);
                result.MatchedSecondaryRules.Add(allRules[ruleIndex].Text);
            }
        }

        return result;

        bool TryAssign(int ruleIndex)
        {
            foreach (var candidateIndex in matches[ruleIndex])
            {
                if (visited[candidateIndex]) continue;
                visited[candidateIndex] = true;
                var previousOwner = candidateOwners[candidateIndex];
                if (previousOwner >= 0 && !TryAssign(previousOwner)) continue;
                candidateOwners[candidateIndex] = ruleIndex;
                ruleCandidates[ruleIndex] = candidateIndex;
                return true;
            }
            return false;
        }
    }
}
