namespace ShiKe.Tools.Craft;

/// <summary>一个明确去向；不保存阶段状态，也不执行通货。</summary>
public readonly record struct FlowRoute
{
    public string Kind { get; }
    public string? Currency { get; }
    private FlowRoute(string kind, string? currency = null) { Kind = kind; Currency = currency; }
    public static FlowRoute Repeat => new("Repeat");
    public static FlowRoute Complete => new("Complete");
    public static FlowRoute Rollback => new("Rollback");
    public static FlowRoute Stop => new("Stop");
    public static FlowRoute Next(string currency) => new("Next", currency);
    public override string ToString() => Currency is null ? Kind : $"{Kind}({Currency})";
}

/// <summary>四个纯分支策略；模式保留步骤编排，执行和恢复仍由原调用方完成。</summary>
public static class FlowPolicies
{
    public static FlowRoute GoalStep(bool goal, FlowRoute onGoal, FlowRoute onFail) => goal ? onGoal : onFail;

    /// <param name="goalMin">进入终检/阈值闸所需的最少显式词缀数。</param>
    /// <param name="gate">null 使用终检并要求至少一个命中；非 null 使用指定命中阈值（允许阈值为零）。</param>
    public static FlowRoute AffixProgression(int count, int hits, bool exclude, bool goal,
        Func<int, bool> allowedCounts, int goalMin, Func<int, bool>? gate,
        FlowRoute singleHit, FlowRoute overflow, FlowRoute onGoal)
    {
        if (!allowedCounts(count)) return overflow;
        if (count == 0 || exclude) return FlowRoute.Repeat;
        if (count >= goalMin)
            return GoalStep(gate?.Invoke(hits) ?? (hits > 0 && goal), onGoal, FlowRoute.Repeat);
        return hits > 0 ? singleHit : FlowRoute.Repeat;
    }

    public static FlowRoute RarityPrep(ItemRarity actual, ItemRarity target, bool canUsePrep, FlowRoute next,
        string prepCurrency = Currency.Scouring)
    {
        if (actual is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare)) return FlowRoute.Stop;
        if (actual == target) return next;
        return canUsePrep ? FlowRoute.Next(prepCurrency) : FlowRoute.Stop;
    }

    public static FlowRoute FillSlots(bool goal, bool hasOpenSlot, bool canUseFill, FlowRoute onBroken)
        => !goal ? onBroken : hasOpenSlot && canUseFill ? FlowRoute.Next(Currency.Exalted) : FlowRoute.Complete;
}
