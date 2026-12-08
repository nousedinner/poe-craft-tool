namespace ShiKe.Tools.Craft;

/// <summary>一次通货点击后应观察到的物品状态转换。</summary>
public enum CraftCurrencyOperation
{
    AnyChange,
    Alteration,
    Augmentation,
    Scouring,
    Transmutation,
    Alchemy,
    Regal,
    Exalted,
}

/// <summary>用于通货转换校验的最小物品状态。</summary>
public readonly record struct CraftItemState(ItemRarity Rarity, int ExplicitAffixCount);

public enum CraftTransitionReason
{
    None,
    UnchangedText,
    RarityMismatch,
    MissingAdvancedAffixHeaders,
    NoRecognizedExplicitAffixHeaders,
    AffixCountMismatch,
    FracturedAffixMismatch,
}

/// <summary>通货转换校验结果与观测证据。改造和蜕变通过时也可带有词缀头证据。</summary>
public readonly record struct CraftTransitionCheck(bool Accepted, CraftTransitionReason Reason,
    ItemRarity ExpectedRarity, ItemRarity ActualRarity, int HeaderLineCount, int RecognizedExplicitHeaderCount);

/// <summary>
/// Craft 物品状态同步策略。仅包含纯函数和时序常量，便于在不发送真实输入的情况下回归验证。
/// </summary>
public static class CraftStateSync
{
    internal const int RequiredSameCopies = 2;
    internal const int ReselectAtWindow = 1;
    internal const int StallWindowLimit = 10;

    /// <summary>单次 Ctrl+Alt+C 后等待剪贴板写入的最长时间。</summary>
    public const int CopyAttemptTimeoutMs = 120;

    /// <summary>旧状态或空剪贴板后再次复制前的退避时间。</summary>
    public const int RetryBackoffMs = 20;

    /// <summary>
    /// 一次通货点击后等待服务器状态变化的总上限。
    /// 正常路径在首次变化时立即返回，此上限只影响异常/卡顿路径。
    /// </summary>
    public static int CalculateChangeTimeoutMs(int configuredDelayMs)
        => Math.Max(900, Math.Max(0, configuredDelayMs) + 500);

    /// <summary>
    /// 比较两次完整物品文本是否代表不同状态。
    /// 仅忽略剪贴板可能产生的换行和首尾空白差异，不忽略任何物品字段。
    /// </summary>
    public static bool HasItemStateChanged(string baseline, string candidate)
    {
        var right = candidate.AsSpan().Trim();
        if (right.IsEmpty) return false;
        ArgumentNullException.ThrowIfNull(baseline);
        var left = baseline.AsSpan().Trim();
        while (true)
        {
            var common = left.CommonPrefixLength(right);
            if (common == left.Length && common == right.Length) return false;
            // 若公共前缀停在 CR，两侧可能分别是 CR 和 CRLF，须从该 CR 开始消费一次换行。
            if (common > 0 && left[common - 1] == '\r') common--;
            left = left[common..];
            right = right[common..];
            if (!ConsumeLineBreak(ref left) || !ConsumeLineBreak(ref right)) return true;
        }
    }

    internal static bool CanApplyOperation(CraftCurrencyOperation operation, CraftItemState before)
        => MatchesBeforeRarity(operation, before.Rarity) &&
           (operation != CraftCurrencyOperation.Augmentation || before.ExplicitAffixCount == 1);

    private static bool MatchesBeforeRarity(CraftCurrencyOperation operation, ItemRarity before) => operation switch
    {
        CraftCurrencyOperation.AnyChange => true,
        CraftCurrencyOperation.Alteration or CraftCurrencyOperation.Augmentation or CraftCurrencyOperation.Regal => before == ItemRarity.Magic,
        CraftCurrencyOperation.Scouring => before is ItemRarity.Magic or ItemRarity.Rare,
        CraftCurrencyOperation.Transmutation or CraftCurrencyOperation.Alchemy => before == ItemRarity.Normal,
        CraftCurrencyOperation.Exalted => before == ItemRarity.Rare,
        _ => false,
    };

    /// <summary>符合条件的破碎蓝装使用改造石后，两次有效复制相同即可判定词缀。</summary>
    internal static bool CanAcceptUnchangedAlteration(CraftMode mode, CraftCurrencyOperation operation,
        CraftItemSnapshot item)
        => mode is CraftMode.Single or CraftMode.AltAug or CraftMode.AltAugRegal &&
           operation == CraftCurrencyOperation.Alteration &&
           item.State is { Rarity: ItemRarity.Magic, ExplicitAffixCount: 1 or 2 } &&
           item.Parsed.IsFractured && !item.IsCorrupted;

    /// <summary>
    /// 根据通货种类校验服务器返回的状态转换。
    /// 先要求完整文本发生变化，再检查稀有度与该通货要求的显式词缀数。
    /// </summary>
    public static CraftTransitionCheck CheckTransition(CraftCurrencyOperation operation,
        CraftItemState before, CraftItemState after, bool textChanged, ItemParseResult? observed = null)
        => CheckTransition(operation, before, after, textChanged, observed, fracturedBefore: null);

    internal static CraftTransitionCheck CheckTransition(CraftMode mode, CraftCurrencyOperation operation,
        CraftItemSnapshot before, CraftItemSnapshot after, bool textChanged)
        => CheckTransition(operation, before.State, after.State, textChanged, after.Parsed,
            mode == CraftMode.AltAugRegal && before.Parsed.IsFractured ? before.Parsed : null);

    private static CraftTransitionCheck CheckTransition(CraftCurrencyOperation operation,
        CraftItemState before, CraftItemState after, bool textChanged, ItemParseResult? observed,
        ItemParseResult? fracturedBefore)
    {
        var fracturedScouring = operation == CraftCurrencyOperation.Scouring && fracturedBefore is not null;
        var expectedRarity = operation switch
        {
            CraftCurrencyOperation.Alteration or CraftCurrencyOperation.Augmentation or CraftCurrencyOperation.Transmutation => ItemRarity.Magic,
            CraftCurrencyOperation.Scouring when fracturedScouring => ItemRarity.Magic,
            CraftCurrencyOperation.Scouring => ItemRarity.Normal,
            CraftCurrencyOperation.Alchemy or CraftCurrencyOperation.Regal or CraftCurrencyOperation.Exalted => ItemRarity.Rare,
            _ => ItemRarity.Unknown,
        };

        if (!textChanged)
            return Result(false, CraftTransitionReason.UnchangedText);

        var afterRarityMatches = operation == CraftCurrencyOperation.AnyChange || after.Rarity == expectedRarity;
        var headerIssue = CraftTransitionReason.None;
        if (observed is not null && afterRarityMatches &&
            operation is CraftCurrencyOperation.Alteration or CraftCurrencyOperation.Augmentation or CraftCurrencyOperation.Transmutation)
            headerIssue = CraftDecisions.GetAffixHeaderIssue(observed);

        var beforeRarityMatches = fracturedScouring ? before.Rarity == ItemRarity.Rare : MatchesBeforeRarity(operation, before.Rarity);
        if (!beforeRarityMatches || !afterRarityMatches)
            return Result(false, headerIssue != CraftTransitionReason.None ? headerIssue : CraftTransitionReason.RarityMismatch);

        if (fracturedBefore is not null && (observed is null || !HasSameFracturedAffixes(fracturedBefore, observed)))
            return Result(false, CraftTransitionReason.FracturedAffixMismatch);

        var countMatches = operation switch
        {
            CraftCurrencyOperation.Augmentation => before.ExplicitAffixCount == 1 && after.ExplicitAffixCount == 2,
            CraftCurrencyOperation.Scouring when fracturedScouring => observed!.ExplicitAffixes.All(affix => affix.IsFractured),
            CraftCurrencyOperation.Scouring => after.ExplicitAffixCount == 0,
            CraftCurrencyOperation.Alchemy => after.ExplicitAffixCount > 0,
            CraftCurrencyOperation.Regal or CraftCurrencyOperation.Exalted =>
                after.ExplicitAffixCount == before.ExplicitAffixCount + 1,
            _ => true,
        };

        if (headerIssue != CraftTransitionReason.None) return Result(countMatches, headerIssue);
        return Result(countMatches, countMatches ? CraftTransitionReason.None : CraftTransitionReason.AffixCountMismatch);

        CraftTransitionCheck Result(bool accepted, CraftTransitionReason reason)
            => new(accepted, reason, expectedRarity, after.Rarity,
                observed?.HeaderLineCount ?? 0, observed?.RecognizedExplicitHeaderCount ?? 0);
    }

    private static bool HasSameFracturedAffixes(ItemParseResult before, ItemParseResult after)
    {
        var expected = FracturedTexts(before).ToArray();
        return expected.Length > 0 && expected.SequenceEqual(FracturedTexts(after), StringComparer.Ordinal);

        static IEnumerable<string> FracturedTexts(ItemParseResult item)
            => item.ExplicitAffixes.Where(affix => affix.IsFractured).Select(affix => affix.SearchText).Order(StringComparer.Ordinal);
    }

    private static bool ConsumeLineBreak(ref ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] is not ('\r' or '\n')) return false;
        text = text[(text.StartsWith("\r\n") ? 2 : 1)..];
        return true;
    }
}
