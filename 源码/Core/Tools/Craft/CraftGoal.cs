using System.Collections.Frozen;

namespace ShiKe.Tools.Craft;

public sealed class PropertyRequirement
{
    public static IReadOnlySet<string> KnownKeys { get; } = new[]
        { "quantity", "rarity", "pack_size", "more_currency", "more_maps", "more_silk" }.ToFrozenSet(StringComparer.Ordinal);
    public string Key { get; set; } = "";
    public decimal Min { get; set; }
    public decimal? Max { get; set; }
}

public sealed class GoalGroup
{
    public List<PropertyRequirement> Properties { get; } = [];
    public List<AffixRule> PrimaryAffixes { get; } = [];
    public int RequiredPrimaryHits { get; set; }
    public List<AffixRule> SecondaryAffixes { get; } = [];
    public int RequiredSecondaryHits { get; set; }

    public GoalGroup CreateSnapshot()
    {
        var copy = new GoalGroup { RequiredPrimaryHits = RequiredPrimaryHits, RequiredSecondaryHits = RequiredSecondaryHits };
        copy.Properties.AddRange(Properties.Select(property => new PropertyRequirement
            { Key = property.Key, Min = property.Min, Max = property.Max }));
        copy.PrimaryAffixes.AddRange(PrimaryAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        copy.SecondaryAffixes.AddRange(SecondaryAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        return copy;
    }
}

public sealed class GroupMatch
{
    public int GroupIndex { get; init; }
    public AffixCheckResult Affixes { get; init; } = new();
    public IReadOnlyList<string> MissingProperties { get; init; } = [];
    public int MissingPrimaryHits { get; init; }
    public int MissingSecondaryHits { get; init; }
    public bool Matched => !Affixes.HasExclude && MissingProperties.Count == 0 &&
                           MissingPrimaryHits == 0 && MissingSecondaryHits == 0;
}

public sealed class GoalMatch
{
    public IReadOnlyList<GroupMatch> Groups { get; init; } = [];
    public AffixCheckResult Exclusions { get; init; } = new();
    public bool HasExclude => Exclusions.HasExclude;
    public IEnumerable<int> MatchedGroupIndices => Groups.Where(group => group.Matched).Select(group => group.GroupIndex);
    public bool Matched => !HasExclude && Groups.Any(group => group.Matched);
}

/// <summary>组内属性与词缀 AND、组外 OR，排除对所有组生效。</summary>
public sealed class CraftGoal
{
    public List<GoalGroup> Groups { get; } = [];
    public List<AffixRule> ExcludeAffixes { get; } = [];

    public GoalMatch Meets(ItemParseResult facts) => Evaluate(facts, null);

    // 兼容已有命中结果（包括仅给计数的旧用例）；结构化结果可为后续组重新分配候选。
    internal GoalMatch Meets(AffixCheckResult first) => Evaluate(first.ParsedItem, first);

    internal bool MeetsQuick(AffixCheckResult match)
    {
        if (match.HasExclude) return false;
        if (Groups.Count == 1 && Groups[0].Properties.Count == 0)
        {
            var group = Groups[0];
            return match.PrimaryHits >= group.RequiredPrimaryHits &&
                   match.SecondaryHits >= group.RequiredSecondaryHits;
        }
        return Meets(match).Matched;
    }

    private GoalMatch Evaluate(ItemParseResult? facts, AffixCheckResult? first)
    {
        if (Groups.Count == 0) return new();
        if (first is null && facts is null || Groups.Count > 1 && facts is null)
            throw new ArgumentException("多组目标需要结构化物品事实。");
        first ??= AffixEngine.CheckAffixes(facts!, Groups[0], ExcludeAffixes);
        var matches = new List<GroupMatch>();
        for (var index = 0; index < Groups.Count; index++)
        {
            var group = Groups[index];
            var affixes = index == 0 || first.HasExclude
                ? first : AffixEngine.CheckAffixes(facts!, group, ExcludeAffixes);
            var missingProperties = group.Properties.Where(property =>
                facts is null || !facts.Properties.TryGetValue(property.Key, out var actual) ||
                actual < property.Min || property.Max is { } max && actual > max).Select(property => property.Key).ToArray();
            matches.Add(new GroupMatch
            {
                GroupIndex = index, Affixes = affixes, MissingProperties = missingProperties,
                MissingPrimaryHits = Math.Max(0, group.RequiredPrimaryHits - affixes.PrimaryHits),
                MissingSecondaryHits = Math.Max(0, group.RequiredSecondaryHits - affixes.SecondaryHits),
            });
        }
        return new GoalMatch { Groups = matches, Exclusions = first };
    }

    public (bool Ok, string Message) Validate()
    {
        if (Groups.Count == 0) return (false, "目标至少需要一个条件组。");
        var exclusions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in ExcludeAffixes)
        {
            var text = rule.Text.Trim();
            if (text.Length > 0 && !exclusions.Add(text)) return (false, $"排除词缀「{text}」重复出现。");
        }
        foreach (var group in Groups)
        {
            if (group.RequiredPrimaryHits < 0 || group.RequiredSecondaryHits < 0)
                return (false, "命中数须为 0 或正整数。");
            if (group.Properties.Count == 0 && group.RequiredPrimaryHits == 0 && group.RequiredSecondaryHits == 0)
                return (false, "每组至少需要一个属性或词缀条件，空组非法。");
            if (group.RequiredPrimaryHits > group.PrimaryAffixes.Count || group.RequiredSecondaryHits > group.SecondaryAffixes.Count)
                return (false, "要求命中数不能超过词缀池大小。");
            var seen = new HashSet<string>(exclusions, StringComparer.Ordinal);
            foreach (var rule in group.PrimaryAffixes.Concat(group.SecondaryAffixes))
            {
                var text = rule.Text.Trim();
                if (text.Length > 0 && !seen.Add(text)) return (false, $"词缀「{text}」在组内主、次、排除池重复出现。");
            }
            foreach (var property in group.Properties)
            {
                if (!PropertyRequirement.KnownKeys.Contains(property.Key)) return (false, $"未知地图属性：{property.Key}。");
                if (property.Min == decimal.MinValue && property.Max is null)
                    return (false, "地图属性条件至少要填写下限或上限。");
                if (property.Max is { } max && property.Min > max) return (false, "属性下限不能超过上限。");
            }
        }
        return (true, "");
    }
}
