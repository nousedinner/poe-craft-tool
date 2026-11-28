namespace ShiKe.Tools.Craft;

/// <summary>洗装模式（对齐 Python models.py Mode，IntEnum 值保留兼容旧版 rules.json）。</summary>
public enum CraftMode
{
    Single = 1,        // 单通货
    AltAug = 2,        // 改造+增幅
    AltAugRegal = 3,   // 改造+增幅+富豪
    Harvest = 4,       // 庄园工艺台：点工艺按钮随机转换，再复制物品判定
}

/// <summary>
/// 坐标槽位 ID。装备位置供三个通货模式使用；庄园工艺的物品在工艺台界面内，
/// 与背包里的装备位置不是同一处，因此另用 harvest_area，不能共用。
/// </summary>
public static class CraftSlot
{
    public const string Item = "item";
    public const string HarvestArea = "harvest_area";
    public const string HarvestBench = "harvest_bench";
}

/// <summary>通货类型与布局（对齐 Python models.py CurrencyType + config_tab.py all_currencies）。</summary>
public static class Currency
{
    public const string Alteration = "alteration";
    public const string Augmentation = "augmentation";
    public const string Alchemy = "alchemy";
    public const string Chaos = "chaos";
    public const string Exalted = "exalted";
    public const string Divine = "divine";
    public const string Regal = "regal";
    public const string Scouring = "scouring";
    public const string Transmutation = "transmutation";
    public const string Custom = "custom";

    public static readonly Dictionary<string, string> Labels = new()
    {
        [Alteration] = "改造石",
        [Augmentation] = "增幅石",
        [Alchemy] = "点金石",
        [Chaos] = "混沌石",
        [Exalted] = "崇高石",
        [Divine] = "神圣石",
        [Regal] = "富豪石",
        [Scouring] = "重铸石",
        [Transmutation] = "蜕变石",
        [Custom] = "自定义通货",
    };

    /// <summary>网格顺序（4 列，对齐 config_tab.py all_currencies；神圣石占位永不显示）。</summary>
    public static readonly string[] All =
    [
        Alteration, Augmentation, Alchemy, Scouring,
        Chaos, Custom,
        Regal, Transmutation, Exalted,
        Divine,
    ];

    /// <summary>每模式显示子集（对齐 models.py MODE_CURRENCIES；点金不在 Mode2 子集但属全局网格，方案 §6）。
    /// 庄园工艺不使用通货，故为空集合。</summary>
    public static readonly Dictionary<CraftMode, string[]> ModeCurrencies = new()
    {
        [CraftMode.Single] = [Alteration, Chaos, Custom],
        [CraftMode.AltAug] = [Alteration, Augmentation, Alchemy, Scouring],
        [CraftMode.AltAugRegal] = [Alteration, Augmentation, Regal, Scouring, Transmutation, Exalted],
        [CraftMode.Harvest] = [],
    };

    public static string Label(string key) => Labels.TryGetValue(key, out var l) ? l : key;
}

/// <summary>
/// 单条词缀规则——文本子串匹配（对齐 Python AffixRule.matches；DEV_GUIDE §45-52 的数值范围未实现）。
/// 国服界面常把“闪电”简称为“电”，因此候选文本额外提供“基础闪电”→“基础电”的匹配别名。
/// </summary>
public sealed class AffixRule
{
    public string Text { get; init; } = "";

    public bool Matches(string affixLine)
    {
        var text = Text.Trim();
        if (text.Length == 0) return false;
        if (affixLine.Contains(text, StringComparison.Ordinal)) return true;

        var normalized = affixLine.Replace("基础闪电", "基础电", StringComparison.Ordinal);
        return normalized.Contains(text, StringComparison.Ordinal);
    }
}

/// <summary>
/// 一条由 Ctrl+Alt+C 高级描述标记出的真实显式词缀。
/// Header/DescriptionLines 可用于诊断；词缀数量只按本集合元素数计算，
/// 不把装备名、基础类型、元数据或说明行误算为词缀。
/// </summary>
public sealed class ParsedItemAffix
{
    public required string Header { get; init; }
    public List<string> DescriptionLines { get; } = [];

    public string SearchText => DescriptionLines.Count == 0
        ? Header
        : $"{Header} {string.Join(' ', DescriptionLines)}";
}

/// <summary>一个不可重复消费的逻辑匹配单元；显式词缀的属性头和描述属于同一个单元。</summary>
public sealed class ItemMatchCandidate
{
    public required string DisplayText { get; init; }
    public required string SearchText { get; init; }
    /// <summary>
    /// 是否来自高级描述中的真实前/后缀块。
    /// 匹配时显式词缀优先；装备名等宽松语料只在规则没有显式对应时作为后备，
    /// 避免魔法物品名称与其显式词缀正文把同一实际词缀重复计数。
    /// </summary>
    public bool IsExplicitAffix { get; init; }
}

/// <summary>从物品剪贴板头解析出的稀有度；用于 Mode 3 启动前安全归一化。</summary>
public enum ItemRarity
{
    Unknown,
    Normal,
    Magic,
    Rare,
    Unique,
    /// <summary>可堆叠通货/道具（化石、精华、催化剂、圣油等）；复制文本里稀有度一行就是「通货」。</summary>
    Currency,
}

/// <summary>
/// 物品文本的双视图解析结果：
/// MatchLines 保留装备名/基础类型供宽松匹配；ExplicitAffixes 仅表示真实前后缀。
/// 通货物品的 MatchLines/MatchCandidates 只有名称一项。
/// </summary>
public sealed class ItemParseResult
{
    private int _headerLineCount;
    private int _recognizedExplicitHeaderCount;

    public ItemRarity Rarity { get; set; }
    /// <summary>名称行（稀有度之后第一段的第一行）；通货即道具名，装备即装备名。</summary>
    public string ItemName { get; set; } = "";
    public string ItemClass { get; set; } = "";
    public IReadOnlyDictionary<string, decimal> Properties { get; set; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, decimal>(new Dictionary<string, decimal>());
    public int? Tier { get; set; }
    public bool IsCorrupted { get; set; }
    public bool IsUnidentified { get; set; }
    /// <summary>null 表示不限制；空集合表示没有识别出可用通货。</summary>
    public IReadOnlySet<string>? AllowedCurrencies { get; set; }
    public int PrefixCount { get; set; }
    public int SuffixCount { get; set; }
    public List<string> MatchLines { get; } = [];
    public List<ItemMatchCandidate> MatchCandidates { get; } = [];
    public List<ParsedItemAffix> ExplicitAffixes { get; } = [];
    public int ExplicitAffixCount => ExplicitAffixes.Count;
    public int HeaderLineCount => _headerLineCount;
    public int RecognizedExplicitHeaderCount => _recognizedExplicitHeaderCount;
    internal bool IsFractured { get; set; }

    internal void RecordHeaderLine(bool recognized)
    {
        _headerLineCount++;
        if (recognized) _recognizedExplicitHeaderCount++;
    }

    /// <summary>可堆叠通货/道具的正文是效果列表与使用说明，不是词缀，只能按名称匹配。</summary>
    public bool IsCurrencyItem => Rarity == ItemRarity.Currency;
}

/// <summary>Mode2改造阶段下一步；两词缀失败继续当前改造阶段。</summary>
public enum Mode2AlterationDecision
{
    ContinueAlteration,
    UseAugmentation,
    Complete,
    StopUnsupported,
}

/// <summary>Mode 3 魔法阶段下一步；纯判定便于在不发送键鼠输入时验证状态机。</summary>
public enum Mode3MagicDecision
{
    ContinueAlteration,
    UseAugmentation,
    ProceedToRegal,
}

public enum Mode3StartDecision
{
    ContinueFromNormal,
    ScourFirst,
    StopUnsupported,
}

public static class CraftDecisions
{
    internal static CraftTransitionReason GetAffixHeaderIssue(ItemParseResult item)
    {
        if (item.RecognizedExplicitHeaderCount > 0) return CraftTransitionReason.None;
        if (item.HeaderLineCount > 0) return CraftTransitionReason.NoRecognizedExplicitAffixHeaders;
        return item.Rarity == ItemRarity.Normal ? CraftTransitionReason.None : CraftTransitionReason.MissingAdvancedAffixHeaders;
    }

    /// <summary>
    /// 保持原改造命中门槛：没有命中或排除命中继续；一词缀有命中去增幅，
    /// 零词缀继续改造，两词缀直接终检。
    /// </summary>
    public static Mode2AlterationDecision AfterMode2Alteration(
        int explicitAffixCount, AffixCheckResult result, CraftRules rules)
    {
        if (explicitAffixCount == 0) return Mode2AlterationDecision.ContinueAlteration;
        if (explicitAffixCount is not (1 or 2)) return Mode2AlterationDecision.StopUnsupported;
        if (result.HasExclude || !result.HasAnyHit) return Mode2AlterationDecision.ContinueAlteration;
        if (explicitAffixCount == 1) return Mode2AlterationDecision.UseAugmentation;
        return result.MeetsFinalRules(rules)
            ? Mode2AlterationDecision.Complete
            : Mode2AlterationDecision.ContinueAlteration;
    }

    /// <summary>
    /// Mode 3 改造得到两条显式词缀但未达到魔法阶段阈值时，记录完整样本用于排查漏识别。
    /// 该策略只影响诊断文件，不改变下一步通货判定。
    /// </summary>
    public static bool ShouldCaptureMode3Miss(int explicitAffixCount, int hits, int threshold, bool hasExclude)
        => !hasExclude && explicitAffixCount >= 2 && hits < threshold;

    /// <summary>Mode 3 每次启动都先确认底材状态；蓝/黄装先重铸，其他未知状态拒绝盲点。</summary>
    public static Mode3StartDecision BeforeMode3(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Normal => Mode3StartDecision.ContinueFromNormal,
        ItemRarity.Magic or ItemRarity.Rare => Mode3StartDecision.ScourFirst,
        _ => Mode3StartDecision.StopUnsupported,
    };

    /// <summary>
    /// 蜕变后必须先检查新生成的魔法词缀，再决定直接富豪、增幅或进入改造循环。
    /// 排除词缀在魔法阶段仍使用“跳过并继续改造”的既定语义。
    /// </summary>
    public static Mode3MagicDecision AfterTransmutation(
        int explicitAffixCount, int hits, int threshold, bool hasExclude)
        => hasExclude
            ? Mode3MagicDecision.ContinueAlteration
            : AfterAlteration(explicitAffixCount, hits, threshold);

    /// <summary>改造后：两词缀达到阈值去富豪；一词缀至少一命中才允许增幅。</summary>
    public static Mode3MagicDecision AfterAlteration(int explicitAffixCount, int hits, int threshold)
    {
        if (explicitAffixCount >= 2)
            return hits >= threshold ? Mode3MagicDecision.ProceedToRegal : Mode3MagicDecision.ContinueAlteration;
        if (explicitAffixCount == 1 && hits >= 1)
            return Mode3MagicDecision.UseAugmentation;
        return Mode3MagicDecision.ContinueAlteration;
    }

    /// <summary>增幅后先排除再判断魔法阶段阈值；即使已满足最终规则也必须先经过富豪。</summary>
    public static Mode3MagicDecision AfterAugmentation(int hits, int threshold, bool hasExclude = false)
        => !hasExclude && hits >= threshold
            ? Mode3MagicDecision.ProceedToRegal : Mode3MagicDecision.ContinueAlteration;
}

/// <summary>完整洗装规则（对齐 Python CraftRules + validate）。</summary>
public sealed class CraftRules
{
    private readonly List<AffixRule> _primaryAffixes = [];
    private readonly List<AffixRule> _secondaryAffixes = [];
    private int _primaryHitCount = 1;
    private int _secondaryHitCount;
    public CraftMode Mode { get; set; } = CraftMode.Single;
    public string SingleCurrency { get; set; } = Currency.Alteration;

    // 旧编辑字段直接代理第一组；UI 清空/添加列表或改命中数不会留下失效的目标副本。
    public List<GoalGroup> GoalGroups { get; } = [];
    public List<AffixRule> PrimaryAffixes => GoalGroups.Count > 0 ? GoalGroups[0].PrimaryAffixes : _primaryAffixes;
    public int PrimaryHitCount
    {
        get => GoalGroups.Count > 0 ? GoalGroups[0].RequiredPrimaryHits : _primaryHitCount;
        set { if (GoalGroups.Count > 0) GoalGroups[0].RequiredPrimaryHits = value; else _primaryHitCount = value; }
    }

    public List<AffixRule> SecondaryAffixes => GoalGroups.Count > 0 ? GoalGroups[0].SecondaryAffixes : _secondaryAffixes;
    public int SecondaryHitCount
    {
        get => GoalGroups.Count > 0 ? GoalGroups[0].RequiredSecondaryHits : _secondaryHitCount;
        set { if (GoalGroups.Count > 0) GoalGroups[0].RequiredSecondaryHits = value; else _secondaryHitCount = value; }
    }

    public List<AffixRule> ExcludeAffixes { get; } = [];

    // 旧规则/预设的数量仍可读取；单通货的校验、执行和保存使用同一固定需求。
    // 庄园工艺兼做道具转换与洗装备，因此沿用可配置命中数；通货物品只有名称一个候选，主、次池合计最多命中 1 次。
    public int RequiredPrimaryHits => Mode == CraftMode.Single ? 1 : PrimaryHitCount;
    public int RequiredSecondaryHits => Mode == CraftMode.Single ? 0 : SecondaryHitCount;

    public CraftGoal CreateGoal()
    {
        var goal = new CraftGoal();
        if (GoalGroups.Count > 0) goal.Groups.AddRange(GoalGroups.Select(group => group.CreateSnapshot()));
        else
        {
            var group = new GoalGroup { RequiredPrimaryHits = RequiredPrimaryHits, RequiredSecondaryHits = RequiredSecondaryHits };
            group.PrimaryAffixes.AddRange(PrimaryAffixes);
            group.SecondaryAffixes.AddRange(SecondaryAffixes);
            goal.Groups.Add(group);
        }
        if (Mode == CraftMode.Single)
            foreach (var group in goal.Groups) { group.RequiredPrimaryHits = 1; group.RequiredSecondaryHits = 0; }
        goal.ExcludeAffixes.AddRange(ExcludeAffixes);
        return goal;
    }

    /// <summary>创建一次洗装运行使用的深拷贝，避免 UI 修改正在执行的规则。</summary>
    public CraftRules CreateSnapshot()
    {
        var snapshot = new CraftRules
        {
            Mode = Mode,
            SingleCurrency = SingleCurrency,
            PrimaryHitCount = RequiredPrimaryHits,
            SecondaryHitCount = RequiredSecondaryHits,
        };
        snapshot.PrimaryAffixes.AddRange(PrimaryAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        snapshot.SecondaryAffixes.AddRange(SecondaryAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        snapshot.ExcludeAffixes.AddRange(ExcludeAffixes.Select(rule => new AffixRule { Text = rule.Text }));
        snapshot.GoalGroups.AddRange(CreateGoal().Groups.Select(group => group.CreateSnapshot()));
        return snapshot;
    }

    /// <summary>启动校验；单通货固定主1次0，Mode2/3/4 保留单池零命中与原总数上限，但主次都为 0 会被拒绝。</summary>
    public (bool Ok, string Message) Validate()
    {
        if (!Enum.IsDefined(Mode))
            return (false, "洗词缀模式无法识别。请重新选择工作模式。");
        if (GoalGroups.Count > 1 || GoalGroups.Any(group => group.Properties.Count > 0))
        {
            if (GoalGroups.Any(group => group.RequiredPrimaryHits < 0 || group.RequiredSecondaryHits < 0))
                return (false, "主、次词缀的命中数须为 0 或正整数。请重新设置。");
            var validation = CreateGoal().Validate();
            if (!validation.Ok) return validation;
            foreach (var group in CreateGoal().Groups)
            {
                var hits = group.RequiredPrimaryHits + group.RequiredSecondaryHits;
                if (Mode == CraftMode.AltAug && hits > 2) return (false, "主、次词缀合计命中数不能超过 2。请降低命中要求。");
                if (Mode == CraftMode.AltAugRegal && hits > 3) return (false, "主、次词缀合计命中数不能超过 3。请降低命中要求。");
            }
            return (true, "");
        }
        if (PrimaryHitCount < 0 || SecondaryHitCount < 0)
            return (false, "主、次词缀的命中数须为 0 或正整数。请重新设置。");
        // 主0且次0 时 MeetsFinalRules 对任何物品都为真，第一次转换就会报「匹配成功」——必须启动前拦下。
        // 单池为0仍然合法（例如只用次池），所以只拒绝两个都为0 的组合。
        if (RequiredPrimaryHits == 0 && RequiredSecondaryHits == 0)
            return (false, "请将主词缀或次级词缀的命中数设为至少 1。");
        var seenRules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (poolName, rules) in new[]
                 {
                     ("主词缀池", PrimaryAffixes),
                     ("次级词缀池", SecondaryAffixes),
                     ("排除词缀池", ExcludeAffixes),
                 })
        {
            foreach (var rule in rules)
            {
                var text = rule.Text.Trim();
                if (text.Length == 0) continue;
                if (seenRules.TryGetValue(text, out var existingPool))
                {
                    var pools = existingPool == poolName ? poolName : $"{existingPool}和{poolName}";
                    return (false, $"词缀「{text}」在{pools}重复出现。请只保留一处。");
                }
                seenRules[text] = poolName;
            }
        }

        if (RequiredPrimaryHits > 0 && PrimaryAffixes.Count == 0)
            return (false, $"主词缀池为空。请添加至少 {RequiredPrimaryHits} 条词缀。");
        if (RequiredPrimaryHits > PrimaryAffixes.Count)
            return (false, $"主词缀池已有 {PrimaryAffixes.Count} 条，要求命中 {RequiredPrimaryHits} 条。请添加词缀或降低命中要求。");
        if (RequiredSecondaryHits > 0 && SecondaryAffixes.Count == 0)
            return (false, $"次级词缀池为空。请添加至少 {RequiredSecondaryHits} 条词缀。");
        if (RequiredSecondaryHits > SecondaryAffixes.Count)
            return (false, $"次级词缀池已有 {SecondaryAffixes.Count} 条，要求命中 {RequiredSecondaryHits} 条。请添加词缀或降低命中要求。");

        var total = PrimaryHitCount + SecondaryHitCount;
        if (Mode == CraftMode.AltAug && total > 2)
            return (false, "主、次词缀合计命中数不能超过 2。请降低命中要求。");
        if (Mode == CraftMode.AltAugRegal && total > 3)
            return (false, "主、次词缀合计命中数不能超过 3。请降低命中要求。");
        return (true, "");
    }
}

/// <summary>词缀检查结果（对齐 Python AffixCheckResult）。</summary>
public sealed class AffixCheckResult
{
    internal ItemParseResult? ParsedItem { get; set; }
    public int PrimaryHits { get; set; }
    public int SecondaryHits { get; set; }
    public bool HasExclude { get; set; }
    public List<string> MatchedPrimary { get; } = [];
    public List<string> MatchedSecondary { get; } = [];
    public List<string> MatchedExclude { get; } = [];
    public List<string> MatchedPrimaryRules { get; } = [];
    public List<string> MatchedSecondaryRules { get; } = [];
    public List<string> MatchedExcludeRules { get; } = [];

    public int TotalHits => PrimaryHits + SecondaryHits;

    /// <summary>终检（对齐 Python meets_final_rules；排除=失败，铁律 #7 终检语义）。</summary>
    public bool MeetsFinalRules(CraftRules rules)
        => rules.CreateGoal().Meets(this).Matched;

    public bool HasAnyHit => PrimaryHits > 0 || SecondaryHits > 0;
}
