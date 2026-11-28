namespace ShiKe.Tools.Craft;

/// <summary>
/// Mode2 的持续 Shift 会话：只在开始时选定常驻通货，配对操作由 Alt 临时切换。
/// 各通货回调负责确认物品结果，失败时结束会话并释放 Shift。
/// </summary>
internal static class Mode2PairedCurrencyLoop
{
    internal const string UnsupportedScourAlchemyRarity = "重铸＋点金仅适用于普通、魔法及稀有物品。";

    public static Task<Mode2AlterationStep> RunAlterationAugmentationAsync(CraftRules rules,
        Func<CancellationToken, Task> beginSession, Func<CancellationToken, Task> releaseShift,
        Func<CancellationToken, Task<Mode2AlterationStep>> alteration,
        Func<CancellationToken, Task<Mode2AlterationStep>> augmentation,
        Action<Mode2AlterationStep> continueAlteration, Action continueAfterAugmentation,
        CancellationToken token)
        => RunSessionAsync(beginSession, releaseShift, async workToken =>
        {
            while (true)
            {
                var outcome = await Mode2AlterationLoop.RunAsync(rules, alteration, continueAlteration, workToken);
                if (outcome.Decision == FlowRoute.Complete) return outcome.Step;

                workToken.ThrowIfCancellationRequested();
                var augmented = await augmentation(workToken);
                workToken.ThrowIfCancellationRequested();
                if (FlowPolicies.GoalStep(augmented.Result.MeetsFinalRules(rules), FlowRoute.Complete,
                        FlowRoute.Next(Currency.Alteration)) == FlowRoute.Complete) return augmented;
                continueAfterAugmentation();
            }
        }, token);

    public static Task<Mode2AlterationStep> RunScouringAlchemyAsync(CraftRules rules, ItemRarity initialRarity,
        Func<CancellationToken, Task> beginSession, Func<CancellationToken, Task> releaseShift,
        Func<CancellationToken, Task> scouring,
        Func<CancellationToken, Task<Mode2AlterationStep>> alchemy,
        Action continueAfterAlchemy, CancellationToken token)
    {
        var initialRoute = FlowPolicies.RarityPrep(initialRarity, ItemRarity.Normal, canUsePrep: true,
            next: FlowRoute.Next(Currency.Alchemy));
        if (initialRoute == FlowRoute.Stop)
            throw new CraftRunException(UnsupportedScourAlchemyRarity);

        return RunSessionAsync(beginSession, releaseShift, async workToken =>
        {
            var route = initialRoute;
            while (true)
            {
                workToken.ThrowIfCancellationRequested();
                if (route == FlowRoute.Next(Currency.Scouring))
                {
                    await scouring(workToken);
                    workToken.ThrowIfCancellationRequested();
                }

                var rolled = await alchemy(workToken);
                workToken.ThrowIfCancellationRequested();
                route = FlowPolicies.GoalStep(rolled.Result.MeetsFinalRules(rules), FlowRoute.Complete,
                    FlowRoute.Next(Currency.Scouring));
                if (route == FlowRoute.Complete) return rolled;
                continueAfterAlchemy();
            }
        }, token);
    }

    private static async Task<Mode2AlterationStep> RunSessionAsync(
        Func<CancellationToken, Task> beginSession, Func<CancellationToken, Task> releaseShift,
        Func<CancellationToken, Task<Mode2AlterationStep>> body, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await beginSession(token);
            token.ThrowIfCancellationRequested();
            return await body(token);
        }
        finally
        {
            await releaseShift(CancellationToken.None);
        }
    }
}
