using ShiKe.Tools.Craft;

internal static class CraftLoopChecks
{
    public static void SnapshotComparisonPreservesOriginalTextEquivalence()
    {
        string[] breaks = ["", " ", "\t", "\n", "\r", "\r\n", "\n\r", "\r\r\n", "\n\n", "\u0085", "\u2028"];
        var texts = breaks.SelectMany(first => breaks.Select(second => $" A{first}B{second}C\u3000"))
            .Concat(["", "\r\n\t", "内 部", "内部", "a\vb", "a\nb", "\uFEFF 测", "测"]).ToArray();
        string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        foreach (var previous in texts)
        {
            var snapshot = new CraftItemSnapshot(previous);
            var baseline = Normalize(previous);
            foreach (var candidate in texts)
            {
                var expected = !string.IsNullOrWhiteSpace(candidate) && baseline != Normalize(candidate);
                Equal(expected, snapshot.HasChangedTo(candidate), "同文判定须逐字等价于原换行规范化");
            }
        }
    }

    public static void Mode2DecisionMatrixKeepsContracts()
    {
        var rules = Rules();
        var snapshot = rules.CreateSnapshot();
        foreach (var count in new[] { 0, 1, 2 })
        foreach (var primary in new[] { 0, 1 })
        foreach (var secondary in new[] { 0, 1 })
        foreach (var exclude in new[] { false, true })
        {
            var result = new AffixCheckResult { PrimaryHits = primary, SecondaryHits = secondary, HasExclude = exclude };
            var expected = count == 0 || exclude || primary + secondary == 0
                ? FlowRoute.Repeat
                : count == 1 ? FlowRoute.Next(Currency.Augmentation)
                : primary == 1 && secondary == 1 ? FlowRoute.Complete
                : FlowRoute.Repeat;
            Equal(expected, CraftDecisions.AfterMode2Alteration(count, result, rules), "Mode2阶段判定错误");
            Equal(snapshot.CreateGoal().Meets(result).Matched, result.MeetsFinalRules(snapshot),
                "Mode2矩阵的快照终检须与完整目标判定一致");
            Equal(expected, CraftDecisions.AfterMode2Alteration(count, result, snapshot), "Mode2缓存目标不能改变阶段判定");
        }
        var oneRequired = Rules();
        oneRequired.SecondaryHitCount = 0;
        Equal(FlowRoute.Next(Currency.Augmentation),
            CraftDecisions.AfterMode2Alteration(1, new AffixCheckResult { PrimaryHits = 1 }, oneRequired),
            "Mode2一条命中仍按既有流程增幅，不新增提前成功规则");
        var zeroRequired = new CraftRules { Mode = CraftMode.AltAug, PrimaryHitCount = 0, SecondaryHitCount = 0 };
        Equal(FlowRoute.Repeat,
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
        Equal(FlowRoute.Complete, outcome.Decision, "两个独立目标才完成");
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
        Equal(FlowRoute.Next(Currency.Augmentation), outcome.Decision, "应去增幅");
        Require(ReferenceEquals(first.Item, outcome.Step.Item), "增幅应使用最后已确认的物品快照");
    }

    public static void Mode2UnsupportedCountStopsWithoutNextRoll()
    {
        var rules = Rules();
        var step = Step(rules, "目标甲", "目标乙", "第三条词缀");
        var reads = 0;
        var continuations = 0;
        Throws<InvalidOperationException>(() => Mode2AlterationLoop.RunAsync(rules, _ =>
        {
            if (++reads > 1) throw new InvalidOperationException("重复改造");
            return Task.FromResult(step);
        }, _ => continuations++, CancellationToken.None)
            .GetAwaiter().GetResult());
        Equal(1, reads, "三条显式词缀应在本次结果后停止");
        Equal(0, continuations, "三条显式词缀不能进入下一次改造或增幅");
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

    public static void FracturedMarkersIdentifyTheItem()
    {
        foreach (var text in new[]
        {
            FracturedAmulet,
            FracturedAmulet.Replace("分裂之物", "", StringComparison.Ordinal),
            FracturedAmulet.Replace("破碎的 ", "", StringComparison.Ordinal),
        })
            Require(new CraftItemSnapshot(text).Parsed.IsFractured,
                "分裂标记和破碎词缀头均能识别破碎物品");

        var ordinary = FracturedAmulet.Replace("分裂之物", "分裂", StringComparison.Ordinal)
            .Replace("破碎的 ", "", StringComparison.Ordinal);
        Require(!new CraftItemSnapshot(ordinary).Parsed.IsFractured,
            "普通词语不会误报为破碎标记");
    }

    // 英文破碎头（Fractured Prefix/Suffix Modifier）专项样本：无真实国服样本，按游戏英文格式合成。
    private const string EnglishFracturedRing = """
        Item Class: Rings
        Rarity: Magic
        Doom Loop
        --------
        Requirements:
        Level: 68
        --------
        Item Level: 84
        --------
        { Fractured Prefix Modifier "Dictator's" (Tier: 1) }
        +45 to maximum Life
        { Suffix Modifier "of the Cheetah" (Tier: 2) }
        +18% increased Movement Speed
        """;

    public static void EnglishFracturedAffixesCountAsExplicit()
    {
        var parsed = AffixEngine.ParseItem(EnglishFracturedRing);
        Equal(ItemRarity.Magic, parsed.Rarity, "英文样本必须按魔法装备解析");
        Require(parsed.IsFractured, "Fractured Prefix Modifier 必须标记破碎物品");
        Equal(2, parsed.ExplicitAffixCount, "英文破碎前缀与普通后缀各占一个真实词缀位");
        Equal(2, AffixEngine.GetAffixCount(EnglishFracturedRing), "兼容计数入口同样计入英文破碎前缀");

        var lifeRules = new CraftRules { Mode = CraftMode.AltAug, PrimaryHitCount = 1 };
        lifeRules.PrimaryAffixes.Add(new AffixRule { Text = "maximum Life" });
        Equal(1, AffixEngine.CheckAffixes(parsed, lifeRules).PrimaryHits, "破碎前缀的正文必须参与匹配");

        // 破碎后缀单独成条，避免只验证前缀分支。
        var suffixOnly = AffixEngine.ParseItem(string.Join('\n', new[]
        {
            "Item Class: Boots", "Rarity: Rare", "Gale Pace", "--------", "Item Level: 82", "--------",
            "{ Prefix Modifier \"Test\" (Tier: 1) }", "+30 to maximum Life",
            "{ Fractured Suffix Modifier \"of the Cheetah\" (Tier: 2) }", "+18% increased Movement Speed",
        }));
        Require(suffixOnly.IsFractured, "Fractured Suffix Modifier 必须标记破碎物品");
        Equal(2, suffixOnly.ExplicitAffixCount, "破碎后缀同样占用真实词缀位");

        // 没有 Fractured 字样的英文头不能被误标；ParseItemText 仍是宽松语料，口径不变。
        var plain = AffixEngine.ParseItem(string.Join('\n', new[]
        {
            "Item Class: Boots", "Rarity: Rare", "Gale Pace", "--------",
            "{ Prefix Modifier \"Test\" (Tier: 1) }", "+30 to maximum Life",
        }));
        Require(!plain.IsFractured, "普通英文头不能被当成破碎物品");
        Require(AffixEngine.ParseItemText(EnglishFracturedRing)
                .Any(line => line.Contains("Fractured Prefix Modifier", StringComparison.Ordinal)),
            "宽松匹配语料保留破碎头原文（ParseItemText 不按词缀计数）");
    }

    public static void CanAcceptUnchangedAlterationGuards()
    {
        var fractured = new CraftItemSnapshot(FracturedAmulet);
        Require(CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.Alteration, fractured),
            "Mode1 破碎蓝装改造允许两次同文快速判定");
        Require(CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.AltAug, CraftCurrencyOperation.Alteration, fractured),
            "Mode2 破碎蓝装改造同样快速判定");
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.AnyChange, fractured),
            "其他通货不能走同文快速判定");
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.AltAug, CraftCurrencyOperation.Augmentation, fractured),
            "增幅必须看到新词缀");
        Require(CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.AltAugRegal, CraftCurrencyOperation.Alteration, fractured),
            "Mode3 的破碎蓝装改造同文也应进入复查");

        var ordinary = new CraftItemSnapshot(FracturedAmulet.Replace("破碎的 ", "", StringComparison.Ordinal)
            .Replace("分裂之物", "", StringComparison.Ordinal));
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.Alteration, ordinary),
            "非破碎装备不能走同文快速判定");
        var rare = new CraftItemSnapshot(FracturedAmulet.Replace("稀 有 度: 魔法", "稀 有 度: 稀有", StringComparison.Ordinal));
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.Alteration, rare),
            "非魔法稀有度不能走同文快速判定");
        var corrupted = new CraftItemSnapshot(FracturedAmulet + "\n--------\n已污染");
        Require(!CraftStateSync.CanAcceptUnchangedAlteration(CraftMode.Single, CraftCurrencyOperation.Alteration, corrupted),
            "已污染物品不能走同文快速判定");
    }

    public static void Mode2FracturedAffixesControlAugmentation()
    {
        var lockedOnly = new CraftItemSnapshot(FracturedAmulet);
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
            $"+62(60-64) 最大魔力\n{{ 后缀属性 \"测试之\" (等阶：1) }}\n{description}", StringComparison.Ordinal));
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

    public static void GoalPropertiesAndGroupsRespectAndOrAndMissingValues()
    {
        var group = new GoalGroup { RequiredPrimaryHits = 1 };
        group.PrimaryAffixes.Add(new AffixRule { Text = "目标甲" });
        group.Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m, Max = 50m });
        group.Properties.Add(new PropertyRequirement { Key = "rarity", Min = 90m });
        var goal = new CraftGoal();
        goal.Groups.Add(group);
        var facts = AffixEngine.ParseItem(Text("目标甲"));
        facts.Properties = new Dictionary<string, decimal> { ["quantity"] = 40m, ["rarity"] = 90m };
        Require(goal.Meets(facts).Matched, "属性 AND 词缀，包含下限");
        facts.Properties = new Dictionary<string, decimal> { ["quantity"] = 50m, ["rarity"] = 90m };
        Require(goal.Meets(facts).Matched, "包含上限");
        facts.Properties = new Dictionary<string, decimal> { ["quantity"] = 51m, ["rarity"] = 90m };
        var failed = goal.Meets(facts);
        Require(!failed.Matched && failed.Groups[0].MissingProperties.SequenceEqual(["quantity"]), "超过上限须报告缺口");
        facts.Properties = new Dictionary<string, decimal> { ["quantity"] = 40m };
        Require(!goal.Meets(facts).Matched, "属性缺失不能当作零，也不能忽略");
        var fallback = new GoalGroup { RequiredPrimaryHits = 1 };
        fallback.PrimaryAffixes.Add(new AffixRule { Text = "目标甲" });
        goal.Groups.Add(fallback);
        Require(goal.Meets(facts).MatchedGroupIndices.SequenceEqual([1]), "第二组满足即可，组外 OR");
        Require(!goal.Meets(AffixEngine.ParseItem(Text("其他"))).Matched, "所有组失败则失败");
    }

    public static void GoalExclusionsOverrideEveryGroup()
    {
        var goal = new CraftGoal();
        foreach (var key in new[] { "quantity", "rarity" })
        {
            var group = new GoalGroup();
            group.Properties.Add(new PropertyRequirement { Key = key, Min = 0m });
            goal.Groups.Add(group);
        }
        var facts = AffixEngine.ParseItem(Text("排除目标"));
        facts.Properties = new Dictionary<string, decimal> { ["quantity"] = 1m, ["rarity"] = 1m };
        Require(goal.Meets(facts).MatchedGroupIndices.SequenceEqual([0, 1]), "排除前两个属性组均满足");
        goal.ExcludeAffixes.Add(new AffixRule { Text = "排除目标" });
        var match = goal.Meets(facts);
        Require(!match.Matched && match.HasExclude && !match.MatchedGroupIndices.Any() &&
                match.Exclusions.MatchedExcludeRules.SequenceEqual(["排除目标"]), "全局排除优先，保留命中项");
    }

    public static void GoalCandidatesAreConsumedOncePerGroupAndReusableAcrossGroups()
    {
        var goal = new CraftGoal();
        var group = new GoalGroup { RequiredPrimaryHits = 1, RequiredSecondaryHits = 1 };
        group.PrimaryAffixes.Add(new AffixRule { Text = "目标甲" });
        group.SecondaryAffixes.Add(new AffixRule { Text = "甲" });
        goal.Groups.Add(group);
        var facts = AffixEngine.ParseItem(Text("目标甲"));
        var match = goal.Meets(facts);
        Require(!match.Matched && match.Groups[0].Affixes.PrimaryHits == 1 && match.Groups[0].MissingSecondaryHits == 1,
            "组内主次池不能重复消费同一候选");
        group.RequiredSecondaryHits = 0;
        var other = new GoalGroup { RequiredPrimaryHits = 1 };
        other.PrimaryAffixes.Add(new AffixRule { Text = "目标甲" });
        goal.Groups.Add(other);
        Require(goal.Meets(facts).MatchedGroupIndices.SequenceEqual([0, 1]), "跨组独立匹配，可复用同一个候选");
    }

    public static void GoalValidationAcceptsPropertiesAndRejectsInvalidGroups()
    {
        var goal = new CraftGoal();
        Require(!goal.Validate().Ok, "无组非法");
        var group = new GoalGroup();
        goal.Groups.Add(group);
        Require(!goal.Validate().Ok, "空组非法");
        var property = new PropertyRequirement { Key = "quantity", Min = -1m, Max = 0m };
        group.Properties.Add(property);
        Require(goal.Validate().Ok, "属性-only 主0次0合法，允许负属性");
        var propertyOnlyRules = new CraftRules { Mode = CraftMode.Map };
        propertyOnlyRules.Map.Groups.Clear();
        propertyOnlyRules.Map.Groups.Add(group.CreateSnapshot());
        Require(propertyOnlyRules.Validate().Ok, "CraftRules 也必须允许纯属性组");
        property.Key = "tier";
        Require(!goal.Validate().Ok, "不支持的 key 非法");
        property.Key = "quantity";
        property.Min = 1m;
        Require(!goal.Validate().Ok, "min 大于 max 非法");
        property.Min = 0m;
        group.PrimaryAffixes.Add(new AffixRule { Text = " 重复 " });
        group.SecondaryAffixes.Add(new AffixRule { Text = "重复" });
        Require(!goal.Validate().Ok, "同组主次重复非法");
        group.SecondaryAffixes.Clear();
        goal.ExcludeAffixes.Add(new AffixRule { Text = "重复" });
        Require(!goal.Validate().Ok, "同组主池和全局排除重复非法");
        goal.ExcludeAffixes.Clear();
        goal.Groups.Add(group.CreateSnapshot());
        Require(goal.Validate().Ok, "跨组重复合法");
        group.RequiredPrimaryHits = 2;
        Require(!goal.Validate().Ok, "命中数不能超过池大小");
    }

    public static void GoalSnapshotAndLegacyEditorKeepAnIndependentFirstGroup()
    {
        var rules = Rules();
        rules.Map.Groups.Clear();
        rules.Map.Groups.Add(rules.CreateGoal().Groups[0]);
        rules.Map.Groups[0].Properties.Add(new PropertyRequirement { Key = "rarity", Min = 90m });
        var second = new GoalGroup();
        second.Properties.Add(new PropertyRequirement { Key = "quantity", Min = 40m });
        rules.Map.Groups.Add(second);
        var snapshot = rules.CreateSnapshot();
        rules.PrimaryAffixes.Clear();
        rules.PrimaryAffixes.Add(new AffixRule { Text = "编辑后的主池" });
        rules.PrimaryHitCount = 0;
        rules.Map.Groups[0].Properties[0].Min = 1m;
        second.Properties[0].Min = 2m;
        Require(rules.Map.Groups[0].PrimaryAffixes.Single().Text == "目标甲" &&
                rules.Map.Groups[0].RequiredPrimaryHits == 1, "装备字段不再代理地图第一组");
        Require(snapshot.PrimaryAffixes.Single().Text == "目标甲" && snapshot.PrimaryHitCount == 1 &&
                snapshot.Map.Groups[0].Properties[0].Min == 90m && snapshot.Map.Groups[1].Properties[0].Min == 40m,
            "所有组、属性、池、计数深拷贝，不能污染本轮快照");
        snapshot.Mode = CraftMode.Single;
        Require(snapshot.CreateGoal().Groups.All(group => group.RequiredPrimaryHits == 1 && group.RequiredSecondaryHits == 0),
            "单通货保持主1次0");
    }

    public static void RunSnapshotsCacheGoalsWhileLiveRulesFollowEdits()
    {
        var rules = Rules();
        var parsed = AffixEngine.ParseItem(Text("目标甲", "目标乙"));
        var snapshot = rules.CreateSnapshot();
        var cached = snapshot.ActiveGoal;
        Require(cached is not null && rules.ActiveGoal is null, "只对运行快照缓存目标");
        Require(AffixEngine.CheckAffixes(parsed, rules).MeetsFinalRules(rules), "编辑前满足主1次1");

        rules.PrimaryAffixes[0] = new AffixRule { Text = "编辑后的主池" };
        Require(!AffixEngine.CheckAffixes(parsed, rules).MeetsFinalRules(rules), "live规则应立即使用编辑后的主池");
        for (var repeat = 0; repeat < 5; repeat++)
        {
            var result = AffixEngine.CheckAffixes(parsed, snapshot);
            Require(result.MeetsFinalRules(snapshot), "源池编辑不能改变本轮快照终检");
            Equal(snapshot.CreateGoal().Meets(result).Matched, result.MeetsFinalRules(snapshot),
                "同一快照反复终检须与完整目标判定一致");
            Require(ReferenceEquals(cached, snapshot.ActiveGoal), "反复终检应保留同一缓存目标");
        }

        rules.PrimaryHitCount = 0;
        Require(AffixEngine.CheckAffixes(parsed, rules).MeetsFinalRules(rules), "live规则应立即使用编辑后的命中数");
        rules.ExcludeAffixes.Add(new AffixRule { Text = "目标乙" });
        Require(!AffixEngine.CheckAffixes(parsed, rules).MeetsFinalRules(rules), "live规则新增排除仍应优先失败");
        Require(rules.ActiveGoal is null && AffixEngine.CheckAffixes(parsed, snapshot).MeetsFinalRules(snapshot),
            "编辑规则不缓存，源计数和排除修改不影响快照");
        Require(!ReferenceEquals(cached, snapshot.CreateSnapshot().ActiveGoal), "新的运行快照不能共享缓存目标");
    }

    public static void GoalFinalRulesAgreeWithLegacyCountOracle()
    {
        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug, CraftMode.AltAugRegal, CraftMode.Harvest })
        foreach (var requiredPrimary in Enumerable.Range(0, 4))
        foreach (var requiredSecondary in Enumerable.Range(0, 4))
        foreach (var primary in Enumerable.Range(0, 4))
        foreach (var secondary in Enumerable.Range(0, 4))
        foreach (var excluded in new[] { false, true })
        {
            var rules = new CraftRules { Mode = mode, PrimaryHitCount = requiredPrimary, SecondaryHitCount = requiredSecondary };
            var snapshot = rules.CreateSnapshot();
            var result = new AffixCheckResult { PrimaryHits = primary, SecondaryHits = secondary, HasExclude = excluded };
            // 2f363e2 的旧终检参考，仅存于测试；生产只保留 CraftGoal 一份终检。
            var expected = !excluded && primary >= (mode == CraftMode.Single ? 1 : requiredPrimary) &&
                           secondary >= (mode == CraftMode.Single ? 0 : requiredSecondary);
            Equal(expected, result.MeetsFinalRules(rules), "兼容代理的终检口径不能变化");
            Equal(expected, result.MeetsFinalRules(snapshot), "四种装备模式的快照终检须保留主次计数和排除优先");
            Equal(snapshot.CreateGoal().Meets(result).Matched, result.MeetsFinalRules(snapshot),
                "Mode2/3及单通货/庄园计数矩阵的快速终检须与完整目标判定一致");
        }
    }

    public static void FlowAffixProgressionMatchesMode2AndMode3ParameterMatrices()
    {
        foreach (var count in Enumerable.Range(0, 5))
        foreach (var hits in Enumerable.Range(0, 4))
        foreach (var excluded in new[] { false, true })
        foreach (var finalGoal in new[] { false, true })
        {
            var mode2 = FlowPolicies.AffixProgression(count, hits, excluded, finalGoal,
                value => value is >= 0 and <= 2, 2, null,
                FlowRoute.Next(Currency.Augmentation), FlowRoute.Stop, FlowRoute.Complete);
            var expected2 = count > 2 ? FlowRoute.Stop : count == 0 || excluded || hits == 0 ? FlowRoute.Repeat :
                count == 1 ? FlowRoute.Next(Currency.Augmentation) : finalGoal ? FlowRoute.Complete : FlowRoute.Repeat;
            Equal(expected2, mode2, "Mode2 0/1/2/>2 与排除/命中/终检矩阵");
            foreach (var threshold in Enumerable.Range(0, 4))
            {
                var mode3 = FlowPolicies.AffixProgression(count, hits, excluded, finalGoal,
                    value => value >= 0, 2, value => value >= threshold,
                    FlowRoute.Next(Currency.Augmentation), FlowRoute.Repeat, FlowRoute.Next(Currency.Regal));
                var expected3 = excluded || count == 0 ? FlowRoute.Repeat :
                    count >= 2 && hits >= threshold ? FlowRoute.Next(Currency.Regal) :
                    count == 1 && hits >= 1 ? FlowRoute.Next(Currency.Augmentation) : FlowRoute.Repeat;
                Equal(expected3, mode3, "Mode3 0/1/≥2 与阈值矩阵，阈值0不能引入新门槛");
            }
        }
    }

    public static void FlowRarityPrepRespectsPermissions()
    {
        foreach (var actual in Enum.GetValues<ItemRarity>())
        foreach (var allowed in new[] { false, true })
        {
            var expected = actual == ItemRarity.Normal ? FlowRoute.Next(Currency.Transmutation) :
                actual is ItemRarity.Magic or ItemRarity.Rare && allowed ? FlowRoute.Next(Currency.Scouring) : FlowRoute.Stop;
            Equal(expected, FlowPolicies.RarityPrep(actual, ItemRarity.Normal, allowed, FlowRoute.Next(Currency.Transmutation)),
                "稀有度准备须检查事实与通货许可");
        }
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

    public static void AffixEvidenceCountsAllHeadersIncludingFractured()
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

        // 破碎词缀占真实词缀位，解析层只剩一个口径：头证据与计数同时包含破碎头。
        AssertCounts(AffixEngine.ParseItem(item), 4, 3, 3);
        AssertCounts(AffixEngine.ParseItem(item.Replace("魔法", "通货", StringComparison.Ordinal)), 0, 0, 0);

        static void AssertCounts(ItemParseResult parsed, int headers, int recognized, int counted)
        {
            Equal(headers, parsed.HeaderLineCount, "所有 Trim 后以 { 开头的行都应计入证据");
            Equal(recognized, parsed.RecognizedExplicitHeaderCount, "破碎头和英文头同样属于已识别的显式头");
            Equal(counted, parsed.ExplicitAffixCount, "破碎词缀占用真实词缀位");
        }
    }

    public static void TransitionReasonsDistinguishMissingHeadersAndCountMismatch()
    {
        const string normal = "物品类别: 项链\n稀有度: 普通\n测试样本\n--------\n";
        const string missing = "物品类别: 项链\n稀有度: 魔法\n测试样本\n--------\n+10 敏捷";
        var unrecognized = missing.Replace("+10 敏捷", "{ 基底属性 }\n+10 敏捷", StringComparison.Ordinal);
        var recognized = missing.Replace("+10 敏捷", "{ 前缀属性 \"样本\" }\n+10 敏捷", StringComparison.Ordinal);
        var magic = recognized.Replace("+10 敏捷", "+9 敏捷", StringComparison.Ordinal);

        AssertCheck(CraftCurrencyOperation.Transmutation, normal, missing, true,
            CraftTransitionReason.MissingAdvancedAffixHeaders, ItemRarity.Magic, ItemRarity.Magic, 0, 0);
        AssertCheck(CraftCurrencyOperation.Transmutation, normal, unrecognized, true,
            CraftTransitionReason.NoRecognizedExplicitAffixHeaders, ItemRarity.Magic, ItemRarity.Magic, 1, 0);
        AssertCheck(CraftCurrencyOperation.Augmentation, magic, recognized, false,
            CraftTransitionReason.AffixCountMismatch, ItemRarity.Magic, ItemRarity.Magic, 1, 1);
        AssertCheck(CraftCurrencyOperation.Augmentation, missing, recognized, false,
            CraftTransitionReason.AffixCountMismatch, ItemRarity.Magic, ItemRarity.Magic, 1, 1);
        AssertCheck(CraftCurrencyOperation.Transmutation, normal, normal.Replace("测试样本", "另一件", StringComparison.Ordinal), false,
            CraftTransitionReason.RarityMismatch, ItemRarity.Magic, ItemRarity.Normal, 0, 0);
        AssertCheck(CraftCurrencyOperation.Transmutation, magic, recognized, false,
            CraftTransitionReason.RarityMismatch, ItemRarity.Magic, ItemRarity.Magic, 1, 1);
        AssertCheck(CraftCurrencyOperation.Augmentation, recognized, recognized, false,
            CraftTransitionReason.UnchangedText, ItemRarity.Magic, ItemRarity.Magic, 1, 1);
        AssertCheck(CraftCurrencyOperation.Alteration, magic, unrecognized, true,
            CraftTransitionReason.NoRecognizedExplicitAffixHeaders, ItemRarity.Magic, ItemRarity.Magic, 1, 0);
        AssertCheck(CraftCurrencyOperation.Scouring, missing, normal, true,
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
