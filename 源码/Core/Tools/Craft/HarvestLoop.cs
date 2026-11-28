namespace ShiKe.Tools.Craft;

/// <summary>
/// 庄园工艺的循环骨架。首份结果建立基线，之后由调用方确认新结果，Core 负责判定。
/// </summary>
internal static class HarvestLoop
{
    public sealed record Step(CraftItemSnapshot Item, AffixCheckResult Result);

    /// <param name="convertAndCopy">接收上一份快照并获取新结果，第一次无基线。</param>
    /// <param name="evaluate">按当前规则判定该物品；由调用方决定是否顺带记录日志与测量。</param>
    /// <param name="onStep">每轮判定后的上报口，用来更新计数、状态栏和日志。</param>
    public static async Task<Step> RunAsync(CraftRules rules,
        Func<CraftItemSnapshot?, CancellationToken, Task<CraftItemSnapshot>> convertAndCopy,
        Func<CraftItemSnapshot, AffixCheckResult> evaluate,
        Action<Step> onStep,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(convertAndCopy);
        ArgumentNullException.ThrowIfNull(evaluate);
        ArgumentNullException.ThrowIfNull(onStep);

        CraftItemSnapshot? previous = null;

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var item = await convertAndCopy(previous, token);
            token.ThrowIfCancellationRequested();
            previous = item;
            var step = new Step(item, evaluate(item));
            onStep(step);

            token.ThrowIfCancellationRequested();
            if (FlowPolicies.GoalStep(step.Result.MeetsFinalRules(rules),
                    FlowRoute.Complete, FlowRoute.Repeat) == FlowRoute.Complete) return step;

            // 通货只有名称一个候选，主池和次池规则共用它（同一候选至多被一条规则消费），主+次合计最多 1 次命中。
            // 需要的命中数超过候选数时，第一次判定就可以停止。
            var candidates = item.Parsed.MatchCandidates.Count;
            if (item.Parsed.IsCurrencyItem &&
                rules.RequiredPrimaryHits + rules.RequiredSecondaryHits > candidates)
            {
                var name = item.Parsed.ItemName;
                var required = rules.RequiredPrimaryHits + rules.RequiredSecondaryHits;
                throw new CraftRunException(name.Length == 0
                    ? "无法识别工艺区域的通货名称。请悬停该通货，按 Ctrl+C 复制并反馈完整文本。"
                    : $"工艺区域的通货「{name}」最多可按名称命中 {candidates} 条规则，当前要求 {required} 条。请降低主、次词缀的合计命中数。");
            }
        }
    }
}
