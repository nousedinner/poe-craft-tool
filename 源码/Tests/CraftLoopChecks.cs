using ShiKe.Tools.Craft;

internal static class CraftLoopChecks
{
    public static void Mode2DecisionMatrixKeepsContracts()
    {
        var rules = Rules();
        foreach (var count in new[] { 1, 2 })
        foreach (var primary in new[] { 0, 1 })
        foreach (var secondary in new[] { 0, 1 })
        foreach (var exclude in new[] { false, true })
        {
            var result = new AffixCheckResult { PrimaryHits = primary, SecondaryHits = secondary, HasExclude = exclude };
            var expected = exclude || primary + secondary == 0
                ? Mode2AlterationDecision.ContinueAlteration
                : count == 1 ? Mode2AlterationDecision.UseAugmentation
                : primary == 1 && secondary == 1 ? Mode2AlterationDecision.Complete
                : Mode2AlterationDecision.ContinueAlteration;
            Equal(expected, CraftDecisions.AfterMode2Alteration(count, result, rules), "Mode2阶段判定错误");
        }
        var oneRequired = Rules();
        oneRequired.SecondaryHitCount = 0;
        Equal(Mode2AlterationDecision.UseAugmentation,
            CraftDecisions.AfterMode2Alteration(1, new AffixCheckResult { PrimaryHits = 1 }, oneRequired),
            "Mode2一条命中仍按既有流程增幅，不新增提前成功规则");
        var zeroRequired = new CraftRules { Mode = CraftMode.AltAug, PrimaryHitCount = 0, SecondaryHitCount = 0 };
        Equal(Mode2AlterationDecision.ContinueAlteration,
            CraftDecisions.AfterMode2Alteration(2, new AffixCheckResult(), zeroRequired),
            "本次不改变无命中时继续改造的产品规则");
    }

    public static void Mode2PartialAndExcludedResultsStayInSamePhase()
    {
        var rules = Rules();
        rules.ExcludeAffixes.Add(new AffixRule { Text = "排除目标" });
        var queue = new Queue<Mode2AlterationStep>(new[]
        {
            Step(rules, "目标甲", "其他词缀"),
            Step(rules, "目标甲", "排除目标"),
            Step(rules, "其他甲", "其他乙"),
            Step(rules, "目标甲", "目标乙"),
        });
        var reads = 0;
        var continued = new List<Mode2AlterationStep>();
        var outcome = Mode2AlterationLoop.RunAsync(rules, _ =>
        {
            reads++;
            return Task.FromResult(queue.Dequeue());
        }, continued.Add, CancellationToken.None).GetAwaiter().GetResult();
        Equal(4, reads, "部分命中、排除和无命中应继续同一改造阶段");
        Equal(3, continued.Count, "每个未达标结果都应进入继续分支");
        Equal(Mode2AlterationDecision.Complete, outcome.Decision, "两个独立目标才完成");
        Require(queue.Count == 0, "命中后不应多取下一轮结果");
    }

    public static void Mode2OneModifierMovesToAugmentation()
    {
        var rules = Rules();
        var first = Step(rules, "目标甲");
        var calls = 0;
        var outcome = Mode2AlterationLoop.RunAsync(rules, _ =>
        {
            calls++;
            return Task.FromResult(first);
        }, _ => throw new InvalidOperationException("一条命中不得继续改造"), CancellationToken.None)
            .GetAwaiter().GetResult();
        Equal(1, calls, "一条命中后只离开本阶段一次");
        Equal(Mode2AlterationDecision.UseAugmentation, outcome.Decision, "应去增幅");
        Require(ReferenceEquals(first.Item, outcome.Step.Item), "增幅应使用最后已确认的物品快照");
    }

    public static void Mode2UnrecognizedCountStopsWithoutNextRoll()
    {
        var rules = Rules();
        var item = new CraftItemSnapshot("物品类别: 头盔\n稀有度: 魔法\n测试物品\n铁帽\n--------\n目标甲\n目标乙");
        var reads = 0;
        Throws<InvalidOperationException>(() => Mode2AlterationLoop.RunAsync(rules, _ =>
        {
            reads++;
            return Task.FromResult(new Mode2AlterationStep(item, AffixEngine.CheckAffixes(item.Parsed, rules)));
        }, _ => throw new InvalidOperationException("未知数量不能继续"), CancellationToken.None)
            .GetAwaiter().GetResult());
        Equal(1, reads, "不能把没有高级词缀头的文本当作一词缀去增幅或追加改造");
    }

    public static void Mode2CancelledBeforeReadDoesNotRoll()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var calls = 0;
        Throws<OperationCanceledException>(() => Mode2AlterationLoop.RunAsync(Rules(), _ =>
        {
            calls++;
            return Task.FromResult(Step(Rules(), "目标甲", "目标乙"));
        }, _ => { }, cts.Token).GetAwaiter().GetResult());
        Equal(0, calls, "停止后不能发送下一次改造");
    }

    public static void Mode2CancelledAfterReadDoesNotReportSuccess()
    {
        using var cts = new CancellationTokenSource();
        var rules = Rules();
        var calls = 0;
        Throws<OperationCanceledException>(() => Mode2AlterationLoop.RunAsync(rules, _ =>
        {
            calls++;
            cts.Cancel();
            return Task.FromResult(Step(rules, "目标甲", "目标乙"));
        }, _ => throw new InvalidOperationException("取消后不能继续"), cts.Token).GetAwaiter().GetResult());
        Equal(1, calls, "取消后不应追加动作或返回完成");
    }

    public static void Mode2CopyFailureDoesNotRetryCurrency()
    {
        var failure = new IOException("模拟复制失败");
        var calls = 0;
        try
        {
            Mode2AlterationLoop.RunAsync(Rules(), _ =>
            {
                calls++;
                return Task.FromException<Mode2AlterationStep>(failure);
            }, _ => throw new InvalidOperationException("复制失败不能继续"), CancellationToken.None).GetAwaiter().GetResult();
            throw new InvalidOperationException("复制失败没有传播");
        }
        catch (IOException actual) { Require(ReferenceEquals(failure, actual), "原异常应保留"); }
        Equal(1, calls, "复制异常不得触发额外通货操作");
    }

    internal const string FracturedAmulet = """
        物品类别: 项链
        稀 有 度: 魔法
        深蓝的海灵护身符
        --------
        需求:
        等级: 55
        --------
        物品等级: 85
        --------
        { 基底属性 — 魔力 }
        魔力再生速度提高 27(20-30)%
        --------
        { 破碎的 前缀属性 "深蓝的" (等阶：4) — 魔力 }
        +62(60-64) 最大魔力
        --------
        分裂之物
        --------
        出售获得通货:非绑定
        """;

    public static void UnchangedAlterationRequiresFracturedMagicInMode1Or2()
    {
        foreach (var text in new[]
        {
            FracturedAmulet,
            FracturedAmulet.Replace("分裂之物", "", StringComparison.Ordinal),
            FracturedAmulet.Replace("破碎的 ", "", StringComparison.Ordinal),
        })
        {
            var item = new CraftItemSnapshot(text, includeFracturedAffixes: true);
            Require(CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.Alteration, item),
                "Mode1 改造应能识别独立的分裂标记或破碎词缀头");
            Require(CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.AltAug, CraftCurrencyOperation.Alteration, item),
                "Mode2 破碎蓝装应能接受新复制的相同改造结果");
        }

        foreach (var text in new[]
        {
            FracturedAmulet.Replace("分裂之物", "分裂", StringComparison.Ordinal)
                .Replace("破碎的 ", "", StringComparison.Ordinal),
            FracturedAmulet.Replace("魔法", "稀有", StringComparison.Ordinal),
            FracturedAmulet + "\n--------\n已污染",
            FracturedAmulet.Replace("{ 破碎的 前缀属性 \"深蓝的\" (等阶：4) — 魔力 }", "", StringComparison.Ordinal),
        })
        {
            Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.Alteration,
                new CraftItemSnapshot(text, includeFracturedAffixes: true)), "普通分裂、非蓝装、已污染或缺少高级词缀头时仍须等待变化");
        }

        var fractured = new CraftItemSnapshot(FracturedAmulet, includeFracturedAffixes: true);
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.AnyChange, fractured),
            "Mode1 其他通货不能接受相同结果");
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.AltAug, CraftCurrencyOperation.Augmentation, fractured),
            "增幅必须观察到新词缀");
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.AltAugRegal, CraftCurrencyOperation.Alteration, fractured),
            "Mode3 不使用 Mode1/2 的放行条件");
    }

    public static void Mode2FracturedAffixesControlAugmentation()
    {
        var lockedOnly = new CraftItemSnapshot(FracturedAmulet, includeFracturedAffixes: true);
        var otherSuffix = WithSuffix("+31 力量");
        var desiredSuffix = WithSuffix("目标乙");
        Equal(1, lockedOnly.State.ExplicitAffixCount, "只有破碎词缀时已占一个词缀位");
        Equal(2, otherSuffix.State.ExplicitAffixCount, "破碎前缀加普通后缀已占满两个词缀位");
        Require(CraftStateSync.CheckTransition(CraftCurrencyOperation.Augmentation,
            lockedOnly.State, desiredSuffix.State, lockedOnly.HasChangedTo(desiredSuffix.Text)).Accepted,
            "增幅从一条锁词增加到真实的两条词缀");

        var rules = Rules();
        rules.PrimaryAffixes[0] = new AffixRule { Text = "最大魔力" };
        var rolls = new Queue<CraftItemSnapshot>([otherSuffix, otherSuffix, lockedOnly]);
        var operations = new List<string>();
        var result = Mode2PairedCurrencyLoop.RunAlterationAugmentationAsync(rules,
            _ => Task.CompletedTask, _ => Task.CompletedTask,
            _ =>
            {
                operations.Add("改造");
                return Task.FromResult(Match(rolls.Dequeue()));
            },
            _ =>
            {
                operations.Add("增幅");
                return Task.FromResult(Match(desiredSuffix));
            },
            _ => { }, () => { }, CancellationToken.None).GetAwaiter().GetResult();
        Require(operations.SequenceEqual(new[] { "改造", "改造", "改造", "增幅" }),
            "重复读到已占两词缀位的破碎装备应继续改造，只有一条命中的锁词时才增幅");
        Require(result.Result.MeetsFinalRules(rules), "增幅后两个不同的实际词缀可以分别命中");

        Mode2AlterationStep Match(CraftItemSnapshot item) => new(item, AffixEngine.CheckAffixes(item.Parsed, rules));
        static CraftItemSnapshot WithSuffix(string description) => new(FracturedAmulet.Replace("+62(60-64) 最大魔力",
            $"+62(60-64) 最大魔力\n{{ 后缀属性 \"测试之\" (等阶：1) }}\n{description}", StringComparison.Ordinal),
            includeFracturedAffixes: true);
    }

    public static void SnapshotKeepsOriginalTextAndReusesParsedObject()
    {
        var original = "\r\n " + Text("目标甲", "目标乙").Replace("\n", "\r\n") + " \r\n";
        var snapshot = new CraftItemSnapshot(original);
        Equal(original, snapshot.Text, "快照必须保留原文，不将同步规范化应用于关键词");
        Equal(new CraftItemState(ItemRarity.Magic, 2), snapshot.State, "真实状态应来自同一解析");
        Require(ReferenceEquals(snapshot.Parsed, snapshot.Parsed), "后续检查不能重新解析同一快照");
        var result = AffixEngine.CheckAffixes(snapshot.Parsed, Rules());
        Equal(2, result.TotalHits, "快照应能直接供匹配使用");
    }

    public static void SnapshotChangeComparisonPreservesCompleteFields()
    {
        var text = Text("目标甲", "目标乙");
        var snapshot = new CraftItemSnapshot(text);
        foreach (var candidate in new[] { text, "\r\n " + text + " \r\n", text.Replace("\n", "\r"), "", " ", text.Replace("80", "81"), text.Replace("目标甲", "目标丙") })
            Equal(CraftStateSync.HasItemStateChanged(text, candidate), snapshot.HasChangedTo(candidate),
                "快照只忽略既有换行/首尾空白差异，不能忽略任何物品字段变化");
    }

    public static void SnapshotsAreIndependentAcrossCopies()
    {
        var first = new CraftItemSnapshot(Text("目标甲"));
        var next = new CraftItemSnapshot(Text("目标甲", "目标乙"));
        var anotherRun = new CraftItemSnapshot(first.Text);
        Require(!ReferenceEquals(first.Parsed, anotherRun.Parsed), "不能跨运行共享可变解析集合");
        Equal(1, first.State.ExplicitAffixCount, "新复制不能污染原快照状态");
        Equal(2, next.State.ExplicitAffixCount, "新复制必须取得新状态");
        Require(CraftStateSync.CheckTransition(CraftCurrencyOperation.Augmentation,
            first.State, next.State, first.HasChangedTo(next.Text)).Accepted, "快照仍须通过真实增幅转换核对");
        Require(!CraftStateSync.CheckTransition(CraftCurrencyOperation.Regal,
            first.State, next.State, first.HasChangedTo(next.Text)).Accepted, "数量增加不等于富豪成功");
    }

    private static CraftRules Rules()
    {
        var rules = new CraftRules { Mode = CraftMode.AltAug, PrimaryHitCount = 1, SecondaryHitCount = 1 };
        rules.PrimaryAffixes.Add(new AffixRule { Text = "目标甲" });
        rules.SecondaryAffixes.Add(new AffixRule { Text = "目标乙" });
        return rules;
    }

    private static Mode2AlterationStep Step(CraftRules rules, params string[] descriptions)
    {
        var item = new CraftItemSnapshot(Text(descriptions));
        return new(item, AffixEngine.CheckAffixes(item.Parsed, rules));
    }

    private static string Text(params string[] descriptions)
        => "物品类别: 头盔\n稀有度: 魔法\n测试物品\n铁帽\n--------\n物品等级: 80\n--------\n" +
           string.Join("\n", descriptions.Select((description, index) =>
               $"{{ {(index == 0 ? "前缀" : "后缀")}属性 \"测试{index}\" (等阶: 1) }}\n{description}"));

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"预期{typeof(T).Name}异常");
    }

    public static void AffixEvidenceCountsAllHeadersBeforeFracturedFiltering()
    {
        const string item = """
            物品类别: 项链
            稀有度: 魔法
            测试样本
            --------
              { 基底属性 }
            +10 敏捷
            { 破碎的 前缀属性 "样本" }
            +50 最大生命
            { 後綴屬性 "樣本" }
            +20% 冰霜抗性
            { Suffix Modifier "Sample" }
            +12 Strength
            """;

        var excluded = AffixEngine.ParseItem(item);
        var included = AffixEngine.ParseItem(item, includeFracturedAffixes: true);
        AssertCounts(excluded, 4, 3, 2);
        AssertCounts(included, 4, 3, 3);
        AssertCounts(AffixEngine.ParseItem(item.Replace("魔法", "通货", StringComparison.Ordinal)), 0, 0, 0);

        static void AssertCounts(ItemParseResult parsed, int headers, int recognized, int counted)
        {
            Equal(headers, parsed.HeaderLineCount, "所有 Trim 后以 { 开头的行都应计入证据");
            Equal(recognized, parsed.RecognizedExplicitHeaderCount, "破碎开关不能改变已识别的头数");
            Equal(counted, parsed.ExplicitAffixCount, "保留原有显式词缀计数含义");
        }
    }

    public static void TransitionReasonsDistinguishMissingHeadersAndCountMismatch()
    {
        const string normal = "物品类别: 项链\n稀有度: 普通\n测试样本\n--------\n";
        const string missing = "物品类别: 项链\n稀有度: 魔法\n测试样本\n--------\n+10 敏捷";
        var unrecognized = missing.Replace("+10 敏捷", "{ 基底属性 }\n+10 敏捷", StringComparison.Ordinal);
        var recognized = missing.Replace("+10 敏捷", "{ 前缀属性 \"样本\" }\n+10 敏捷", StringComparison.Ordinal);
        var magic = recognized.Replace("+10 敏捷", "+9 敏捷", StringComparison.Ordinal);

        AssertCheck(CraftCurrencyOperation.Transmutation, normal, missing, false,
            CraftTransitionReason.MissingAdvancedAffixHeaders, ItemRarity.Magic, ItemRarity.Magic, 0, 0);
        AssertCheck(CraftCurrencyOperation.Transmutation, normal, unrecognized, false,
            CraftTransitionReason.NoRecognizedExplicitAffixHeaders, ItemRarity.Magic, ItemRarity.Magic, 1, 0);
        AssertCheck(CraftCurrencyOperation.Augmentation, magic, recognized, false,
            CraftTransitionReason.AffixCountMismatch, ItemRarity.Magic, ItemRarity.Magic, 1, 1);
        AssertCheck(CraftCurrencyOperation.Transmutation, normal, normal.Replace("测试样本", "另一件", StringComparison.Ordinal), false,
            CraftTransitionReason.RarityMismatch, ItemRarity.Magic, ItemRarity.Normal, 0, 0);
        AssertCheck(CraftCurrencyOperation.Augmentation, recognized, recognized, false,
            CraftTransitionReason.UnchangedText, ItemRarity.Magic, ItemRarity.Magic, 1, 1);
        AssertCheck(CraftCurrencyOperation.Alteration, magic, unrecognized, true,
            CraftTransitionReason.NoRecognizedExplicitAffixHeaders, ItemRarity.Magic, ItemRarity.Magic, 1, 0);
        AssertCheck(CraftCurrencyOperation.Scouring, magic, normal, true,
            CraftTransitionReason.None, ItemRarity.Normal, ItemRarity.Normal, 0, 0);
        Equal(CraftTransitionReason.None, CraftDecisions.GetAffixHeaderIssue(AffixEngine.ParseItem(normal)),
            "普通物品无头时，证据门禁允许继续");
        Equal(CraftTransitionReason.NoRecognizedExplicitAffixHeaders,
            CraftDecisions.GetAffixHeaderIssue(AffixEngine.ParseItem(normal + "{ 基底属性 }\n+10 敏捷")),
            "已有属性头但未识别时仍按证据分类");

        static void AssertCheck(CraftCurrencyOperation operation, string beforeText, string afterText, bool accepted,
            CraftTransitionReason reason, ItemRarity expectedRarity, ItemRarity actualRarity, int headers, int recognizedHeaders)
        {
            var before = new CraftItemSnapshot(beforeText);
            var after = new CraftItemSnapshot(afterText);
            var check = CraftStateSync.CheckTransition(operation, before.State, after.State, before.HasChangedTo(afterText), after.Parsed);
            Equal(accepted, check.Accepted, $"{operation} 的转换条件保持");
            Equal(reason, check.Reason, $"{operation} 应返回结构化原因");
            Equal(expectedRarity, check.ExpectedRarity, $"{operation} 应记录期望稀有度");
            Equal(actualRarity, check.ActualRarity, $"{operation} 应记录实际稀有度");
            Equal(headers, check.HeaderLineCount, $"{operation} 应保留头计数");
            Equal(recognizedHeaders, check.RecognizedExplicitHeaderCount, $"{operation} 应保留识别计数");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message}；预期{expected}，实际{actual}");
    }
}
