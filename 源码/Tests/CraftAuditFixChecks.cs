using System.Windows;
using ShiKe.Host;
using ShiKe.Tools.Craft;

internal static class CraftAuditFixChecks
{
    public static void StopAfterClaimDoesNotBeginInput() => OnSta(() =>
    {
        var claimed = Signal();
        var resume = Signal();
        var stopped = Signal();
        var workCalls = 0;
        var inputCalls = 0;
        var cleanupCalls = 0;
        var engine = new CraftEngine(new ToolHost(new ToolRegistry()),
            (_, _) => { workCalls++; return Task.CompletedTask; },
            token =>
            {
                if (token.CanBeCanceled) inputCalls++;
                else cleanupCalls++;
                return Task.CompletedTask;
            }, WaitForCancellation, () => { claimed.TrySetResult(); Await(resume.Task); });
        engine.Stopped += _ => stopped.TrySetResult();
        try
        {
            Start(engine, Rules("第一轮"), Coordinates(100));
            Await(claimed.Task);
            engine.Stop();
            Require(!engine.IsRunning, "停止必须立即改变请求状态");
            resume.TrySetResult();
            Await(stopped.Task);
            Equal(0, inputCalls, "已经认领但尚未执行的运行被停止后，不能发送准备输入");
            Equal(0, workCalls, "停止不能在创建工作令牌前丢失");
            Equal(1, cleanupCalls, "停止路径仍须执行一次兜底释放");
        }
        finally { resume.TrySetResult(); Shutdown(engine); }
    });

    public static void RapidRestartKeepsActiveAndPendingSnapshotsSeparate() => OnSta(() =>
    {
        var firstStarted = Signal();
        var finishFirst = Signal();
        var firstCleanup = Signal();
        var finishCleanup = Signal();
        var secondStarted = Signal();
        var secondStopped = Signal();
        var runCalls = 0;
        var cleanups = 0;
        CraftRun? firstRun = null;
        CraftRules? secondRules = null;
        IReadOnlyDictionary<string, Point>? secondCoordinates = null;
        var engine = new CraftEngine(new ToolHost(new ToolRegistry()),
            async (run, token) =>
            {
                if (Interlocked.Increment(ref runCalls) == 1)
                {
                    firstRun = run;
                    firstStarted.TrySetResult();
                    await finishFirst.Task;
                    token.ThrowIfCancellationRequested();
                }
                else
                {
                    secondRules = run.Request.Rules;
                    secondCoordinates = run.Request.Coordinates;
                    secondStarted.TrySetResult();
                }
            }, async token =>
            {
                if (!token.CanBeCanceled && Interlocked.Increment(ref cleanups) == 1)
                {
                    firstCleanup.TrySetResult();
                    await finishCleanup.Task;
                }
            }, WaitForCancellation);
        engine.Stopped += _ => secondStopped.TrySetResult();
        try
        {
            Start(engine, Rules("第一轮"), Coordinates(100));
            Await(firstStarted.Task);
            engine.Stop();
            var nextRules = Rules("第二轮");
            var nextCoordinates = Coordinates(200);
            Start(engine, nextRules, nextCoordinates);
            nextRules.PrimaryAffixes.Clear();
            nextCoordinates["item"] = new Point(999, 999);
            Equal("第一轮", firstRun!.Request.Rules.PrimaryAffixes.Single().Text,
                "待运行请求不能覆盖旧任务仍在访问的规则字段");
            Equal(new Point(100, 100), firstRun.Request.Coordinates["item"],
                "待运行请求不能覆盖旧任务仍在访问的坐标字段");
            finishFirst.TrySetResult();
            Await(firstCleanup.Task);
            Require(engine.IsRunning, "旧任务清理不能取消新请求的运行状态");
            Require(!secondStarted.Task.IsCompleted, "旧任务释放按键完成前不能开始新任务");
            finishCleanup.TrySetResult();
            Await(secondStopped.Task);
            Equal(2, runCalls, "快速停止再启动应恰好执行两个独立任务");
            Equal("第二轮", secondRules!.PrimaryAffixes.Single().Text, "待运行请求必须持有规则深拷贝");
            Equal(new Point(200, 200), secondCoordinates!["item"], "待运行请求必须持有坐标拷贝");
        }
        finally
        {
            finishFirst.TrySetResult();
            finishCleanup.TrySetResult();
            Shutdown(engine);
        }
    });

    public static void StopCancelsRestartQueuedBehindCleanup() => OnSta(() =>
    {
        var host = new ToolHost(new ToolRegistry());
        var firstStarted = Signal();
        var firstCleanup = Signal();
        var finishCleanup = Signal();
        var runCalls = 0;
        var stoppedEvents = 0;
        var engine = new CraftEngine(host,
            async (run, token) =>
            {
                Interlocked.Increment(ref runCalls);
                run.ReportStatus("第一轮运行中", force: true);
                firstStarted.TrySetResult();
                await WaitForCancellation(token);
            }, async token =>
            {
                if (!token.CanBeCanceled)
                {
                    firstCleanup.TrySetResult();
                    await finishCleanup.Task;
                }
            }, WaitForCancellation);
        engine.StatusUpdated += status => host.Statuses.Report("craft", status.Text, status.Running, status.UseCount);
        engine.Stopped += reason =>
        {
            Interlocked.Increment(ref stoppedEvents);
            host.Statuses.Report("craft", reason, false, engine.UseCount);
        };
        try
        {
            Start(engine, Rules("第一轮"), Coordinates(100));
            Await(firstStarted.Task);
            engine.Stop();
            Await(firstCleanup.Task);
            Start(engine, Rules("第二轮"), Coordinates(200));
            engine.Stop();
            Require(!engine.IsRunning, "再次停止必须同时撤销待运行请求");
            Equal(1, stoppedEvents, "待运行请求没有finally，停止方必须发布且只发布一次停止事件");
            Require(host.Statuses.Read("craft").Item1 is { Running: false }, "宿主可见状态必须同步停止");
            finishCleanup.TrySetResult();
            Shutdown(engine);
            Equal(1, runCalls, "被撤销的待运行请求不得在旧任务清理后执行");
            Equal(1, stoppedEvents, "旧任务收尾不能再次发布停止或覆盖新状态");
        }
        finally { finishCleanup.TrySetResult(); Shutdown(engine); }
    });

    public static void PollingEndsOnSuccessExceptionAndCancellation() => OnSta(() =>
    {
        foreach (var ending in new[] { "success", "exception", "cancel" })
        {
            var pollStarted = Signal();
            var workStarted = Signal();
            var stopped = Signal();
            var pollExited = 0;
            var errors = new List<string>();
            var engine = new CraftEngine(new ToolHost(new ToolRegistry()),
                async (_, token) =>
                {
                    await pollStarted.Task;
                    workStarted.TrySetResult();
                    if (ending == "exception") throw new IOException("受控洗装失败");
                    if (ending == "cancel") await WaitForCancellation(token);
                }, _ => Task.CompletedTask,
                async token =>
                {
                    pollStarted.TrySetResult();
                    try { await WaitForCancellation(token); }
                    finally { Interlocked.Increment(ref pollExited); }
                });
            engine.ErrorOccurred += errors.Add;
            engine.Stopped += _ => stopped.TrySetResult();
            try
            {
                Start(engine, Rules("轮询验证"), Coordinates(100));
                Await(workStarted.Task);
                if (ending == "cancel") engine.Stop();
                Await(stopped.Task);
                Equal(1, pollExited, $"{ending}路径必须在停止事件前结束停止键轮询");
                Equal(ending == "exception" ? 1 : 0, errors.Count, "原运行错误应保留，取消不应伪报错误");
                if (ending == "exception") Require(errors[0].Contains("受控洗装失败"), "原异常不能被清理覆盖");
            }
            finally { Shutdown(engine); }
        }
    });

    public static void RestartFromSuccessStatusSuppressesOldSuccessEvent() => OnSta(() =>
    {
        var stopped = Signal();
        var runCalls = 0;
        var successEvents = 0;
        var engine = new CraftEngine(new ToolHost(new ToolRegistry()),
            (run, token) =>
            {
                if (Interlocked.Increment(ref runCalls) == 1)
                    run.OnSuccess(token);
                return Task.CompletedTask;
            }, _ => Task.CompletedTask, WaitForCancellation);
        engine.StatusUpdated += status =>
        {
            if (!status.Text.StartsWith("匹配成功!", StringComparison.Ordinal)) return;
            engine.Stop();
            Start(engine, Rules("新请求"), Coordinates(200));
        };
        engine.MatchFound += () => successEvents++;
        engine.Stopped += _ => stopped.TrySetResult();
        try
        {
            Start(engine, Rules("旧请求"), Coordinates(100));
            Await(stopped.Task);
            Equal(2, runCalls, "成功状态回调里的新请求必须独立执行");
            Equal(0, successEvents, "停止/重启后旧任务不得再发成功事件或成功副作用");
        }
        finally { Shutdown(engine); }
    });

    public static void Mode3ExcludedAugmentationNeverAdvancesToRegal()
    {
        foreach (var total in new[] { 0, 1, 2, 3 })
        {
            var rules = Rules("目标");
            rules.Mode = CraftMode.AltAugRegal;
            rules.PrimaryHitCount = total > 0 ? 1 : 0;
            rules.SecondaryHitCount = Math.Max(0, total - 1);
            rules.SecondaryAffixes.Add(new AffixRule { Text = "次甲" });
            rules.SecondaryAffixes.Add(new AffixRule { Text = "次乙" });
            rules.ExcludeAffixes.Add(new AffixRule { Text = "禁用" });
            if (total == 0)
                Require(!rules.Validate().Ok, "主0且次0 必须在启动前被拒绝（引擎判定不受影响）");
            else
                Require(rules.Validate().Ok, "测试必须使用合法命中需求");
            var item = AffixEngine.ParseItem("物品类别: 头盔\n稀有度: 魔法\n铁帽\n--------\n" +
                "{ 前缀属性 \"测试前缀\" (等阶: 1) }\n目标\n" +
                "{ 后缀属性 \"测试后缀\" (等阶: 1) }\n禁用");
            var result = AffixEngine.CheckAffixes(item, rules);
            Require(result.HasExclude, "样本必须触发实际解析后的排除匹配");
            Equal(Mode3MagicDecision.ContinueAlteration,
                CraftDecisions.AfterAugmentation(result.TotalHits, Math.Max(0, total - 1), result.HasExclude),
                "增幅排除命中不能因阈值为零而进入富豪");
            Equal(Mode3MagicDecision.ProceedToRegal,
                CraftDecisions.AfterAugmentation(Math.Max(0, total - 1), Math.Max(0, total - 1), false),
                "无排除且达阈值仍必须进入富豪，保留原边界");
        }
    }

    public static void FracturedAlterationRepeatsOnlyOneSuccessfulCopy() => OnSta(() =>
    {
        var environment = new CraftTestEnvironment(AppContext.BaseDirectory);
        using var cancellation = new CancellationTokenSource();
        var fractured = new CraftItemSnapshot(CraftLoopChecks.FracturedAmulet, includeFracturedAffixes: true);
        var withSuffix = fractured.Text.Replace("+62(60-64) 最大魔力",
            "+62(60-64) 最大魔力\n{ 后缀属性 \"恢复之\" (等阶：2) }\n你的攻击击中每个敌人会回复 3 生命",
            StringComparison.Ordinal);
        var ordinary = new CraftItemSnapshot(fractured.Text.Replace("破碎的 ", "", StringComparison.Ordinal)
            .Replace("分裂之物", "分裂", StringComparison.Ordinal));
        var wrongRarity = fractured.Text.Replace("魔法", "稀有", StringComparison.Ordinal);

        foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug })
        {
            var rules = Rules("样本词缀");
            rules.Mode = mode;
            var request = new CraftRunRequest(1, rules, Coordinates(100), 10, false, false, "", 10,
                false, false, null, CancellationToken.None, cancellation);
            var run = new CraftRun(environment, request, (_, _, _) => { }, (_, _) => { }, _ => { });
            Equal(withSuffix, ReadAlteration(withSuffix).Text, "有变化的首份物品文本应立即判定");
            Equal(withSuffix, ReadAlteration(fractured.Text, withSuffix).Text, "复查读到变化时使用最新词缀");
            Equal(fractured.Text, ReadAlteration(fractured.Text, fractured.Text).Text, "两份相同的有效复制即可放行");
            Equal(fractured.Text, ReadAlteration(null, fractured.Text, null, fractured.Text).Text,
                "空复制不能计入两份相同文本，仍须等待下一份有效文本");

            RequireRegularFailure(ordinary, CraftCurrencyOperation.Alteration, startedOnFracturedItem: true);
            RequireRegularFailure(fractured, CraftCurrencyOperation.Alteration, startedOnFracturedItem: false);
            RequireRegularFailure(fractured, CraftCurrencyOperation.Augmentation, startedOnFracturedItem: true);
            RequireRegularFailure(fractured, CraftCurrencyOperation.Alteration, startedOnFracturedItem: true,
                secondCopy: wrongRarity);

            CraftItemSnapshot ReadAlteration(params string?[] copies)
            {
                var queue = new Queue<string?>(copies);
                environment.CopyReply = (_, _) => queue.Dequeue();
                var item = run.WaitForExpectedTransitionAsync(fractured, CraftCurrencyOperation.Alteration, "改造石",
                    cancellation.Token, startedOnFracturedItem: true)
                    .GetAwaiter().GetResult();
                Equal(0, queue.Count, "符合条件的改造应在指定的有效复制次数内完成");
                return item.Item!;
            }

            void RequireRegularFailure(CraftItemSnapshot baseline, CraftCurrencyOperation operation,
                bool startedOnFracturedItem, string? secondCopy = null)
            {
                var copies = 0;
                environment.CopyReply = (_, _) => ++copies == 2 && secondCopy is not null ? secondCopy : baseline.Text;
                var result = run.WaitForExpectedTransitionAsync(baseline, operation, "测试通货", cancellation.Token,
                    startedOnFracturedItem).GetAwaiter().GetResult();
                Equal(secondCopy is null ? CraftObservationOutcome.Unchanged : CraftObservationOutcome.Failed,
                    result.Outcome, "常规校验不会直接接受相同文本");
                Equal(secondCopy is null ? CraftWindowStopTrigger.ObservationBudget : CraftWindowStopTrigger.RejectionLimit,
                    result.Window.StopTrigger, "只有读到不同但不相容的文本才使用有效拒绝阈值");
                Require(secondCopy is null ? copies > 10 : copies == 10, $"实际复制次数 {copies}");
            }
        }
    });

    private static CraftRules Rules(string target)
    {
        var rules = new CraftRules { Mode = CraftMode.Single };
        rules.PrimaryAffixes.Add(new AffixRule { Text = target });
        return rules;
    }

    private static Dictionary<string, Point> Coordinates(int position) => new()
    {
        [Currency.Alteration] = new Point(position + 20, position + 20),
        ["item"] = new Point(position, position),
    };

    private static void Start(CraftEngine engine, CraftRules rules, Dictionary<string, Point> coordinates)
        => engine.Start(rules, coordinates, 33, false, false, "", 10, false, false);

    private static Task WaitForCancellation(CancellationToken token) => Task.Delay(Timeout.Infinite, token);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Await(Task task) => task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
    private static void Shutdown(CraftEngine engine)
        => Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "无输入洗装验证必须结束常驻任务");

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(20)), "无输入洗装验证线程未按时结束");
        if (failure is not null) throw failure;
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
