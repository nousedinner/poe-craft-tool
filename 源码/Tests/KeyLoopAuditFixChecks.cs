using System.Reflection;
using System.Text.Json;
using System.Windows;
using ShiKe.Host;
using ShiKe.Tools.Clicker;
using ShiKe.Tools.Craft;
using ShiKe.Tools.Hideout;
using ShiKe.Tools.KeyLoop;
using ShiKe.Tools.Potion;
using ShiKe.Tools.Settings;

// 只注入受控异步动作；不注册热键、不发送按键、不访问网络。
internal static class KeyLoopAuditFixChecks
{
    public static void SameRunLateProgressDoesNotReplaceStop() => WithHost(host =>
    {
        var statuses = new List<KeyLoopStatus>();
        var calls = 0;
        var engine = new KeyLoopEngine(host, () => true, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        });
        engine.StatusUpdated += statuses.Add;
        try
        {
            lock (ReadField(engine, "_gate"))
            {
                Require(engine.Start(Slots("q")), "待运行按键循环启动失败");
                var runId = (int)ReadField(engine, "_runId");
                Require(engine.Stop(), "待运行按键循环停止失败");
                // 让节流允许本次报告，确定性模拟停止消息发布已超过 250ms。
                typeof(KeyLoopEngine).GetField("_lastStatusTimestamp", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(engine, 0L);
                ReportLateRunningStatus(engine, runId, force: false);
                Require(statuses.Count == 2 && !statuses[^1].Running && statuses[^1].Text == "按键循环已停止",
                    "同轮迟到进度不能覆盖停止文案，即使节流已允许发布");
            }
        }
        finally { Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "迟到进度检查未完整关闭 worker"); }
        Require(calls == 0, "受控待运行检查不能执行按键动作");
    });

    public static void ForcedLateStartDoesNotReplaceWorkerFailure() => WithHost(host =>
    {
        using var entered = new ManualResetEventSlim();
        using var failed = new ManualResetEventSlim();
        var failAction = NewSignal();
        var statuses = new List<KeyLoopStatus>();
        var failureMessage = string.Empty;
        var engine = new KeyLoopEngine(host, () => true, async (_, _) =>
        {
            entered.Set();
            await failAction.Task;
            throw new InvalidOperationException("受控的启动后按键失败");
        });
        engine.StatusUpdated += statuses.Add;
        engine.ErrorOccurred += error =>
        {
            failureMessage = error;
            failed.Set();
        };
        try
        {
            Require(engine.Start(Slots("q")), "受控失败轮次启动失败");
            Require(entered.Wait(TimeSpan.FromSeconds(2)), "受控动作未开始");
            var runId = (int)ReadField(engine, "_runId");
            failAction.TrySetResult();
            Require(failed.Wait(TimeSpan.FromSeconds(2)), "worker 未完成真实异常收尾并发布错误");
            lock (ReadField(engine, "_gate"))
            {
                Require(!engine.IsRunning && statuses.Count == 2 && statuses[^1].Text == failureMessage,
                    "worker 异常必须先发布停止状态与具体原因");
                // 模拟 Start 唤醒 worker 后，强制运行报告晚于失败收尾才抵达。
                ReportLateRunningStatus(engine, runId, force: true);
                Require(statuses.Count == 2 && !statuses[^1].Running && statuses[^1].Text == failureMessage,
                    "同轮迟到的强制启动报告不能覆盖 worker 失败文案");
            }
        }
        finally
        {
            failAction.TrySetResult();
            Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "迟到启动报告检查未完整关闭 worker");
        }
    });

    public static void EmergencyStopSurvivesHostTokenReset() => WithHost(host =>
    {
        using var entered = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        var release = NewSignal();
        var reason = string.Empty;
        var engine = new KeyLoopEngine(host, () => true, async (_, token) =>
        {
            entered.Set();
            await release.Task;
            token.ThrowIfCancellationRequested();
        });
        engine.StatusUpdated += status =>
        {
            if (status.Running) return;
            reason = status.Text;
            stopped.Set();
        };
        try
        {
            Require(engine.Start(Slots("q")), "首轮启动失败");
            Require(entered.Wait(TimeSpan.FromSeconds(2)), "受控动作未开始");
            host.TriggerEmergencyStop();
            host.ResetEmergencyStop(); // 模拟另一个工具在旧 worker 收尾前启动。
            Require(!host.EmergencyCts.IsCancellationRequested, "宿主令牌应已换成新一轮");
            release.TrySetResult();
            Require(stopped.Wait(TimeSpan.FromSeconds(2)), "重置宿主令牌后旧运行仍必须发布停止状态");
            Require(!engine.IsRunning && reason == "按键循环已紧急停止", "应按本轮取消原因收尾，不能留下空运行");
        }
        finally
        {
            release.TrySetResult();
            Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "紧急停止检查未完整关闭 worker");
        }
    });

    public static void OldWorkerCannotFailRestartedRun() => WithHost(host =>
    {
        using var firstEntered = new ManualResetEventSlim();
        using var nextEntered = new ManualResetEventSlim();
        var releaseOld = NewSignal();
        var errors = 0;
        var engine = new KeyLoopEngine(host, () => true, async (key, token) =>
        {
            if (key == "q")
            {
                firstEntered.Set();
                await releaseOld.Task;
                throw new InvalidOperationException("受控的旧轮失败");
            }
            nextEntered.Set();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        engine.ErrorOccurred += _ => Interlocked.Increment(ref errors);
        try
        {
            Require(engine.Start(Slots("q")), "旧轮启动失败");
            Require(firstEntered.Wait(TimeSpan.FromSeconds(2)), "旧轮动作未开始");
            Require(engine.Stop(), "旧轮停止失败");
            Require(engine.Start(Slots("w")), "立即重启失败");
            releaseOld.TrySetResult();
            Require(nextEntered.Wait(TimeSpan.FromSeconds(2)), "旧 worker 结束后未接手新轮");
            Require(engine.IsRunning && errors == 0, "旧轮异常不得停止新轮或上报成新轮错误");
            Require(engine.PressCounts.All(count => count == 0), "旧轮完成不得污染新轮计数");
        }
        finally
        {
            releaseOld.TrySetResult();
            Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "重启检查未完整关闭 worker");
        }
    });

    public static void StopToleratesWorkerDisposingCollectedSource() => WithHost(host =>
    {
        using var firstEntered = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        using var cancelling = new ManualResetEventSlim();
        using var releaseCancellation = new ManualResetEventSlim();
        var releaseSecond = NewSignal();
        var firstToken = CancellationToken.None;
        Task<bool>? stopping = null;
        var engine = new KeyLoopEngine(host, () => true, async (key, token) =>
        {
            if (key == "q")
            {
                firstToken = token;
                firstEntered.Set();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            else
            {
                secondEntered.Set();
                await releaseSecond.Task;
                throw new InvalidOperationException("让第二槽位在停止快照之后结束");
            }
        });
        try
        {
            Require(engine.Start(Slots("q", "w")), "双槽启动失败");
            Require(firstEntered.Wait(TimeSpan.FromSeconds(2)) && secondEntered.Wait(TimeSpan.FromSeconds(2)),
                "两个受控动作未开始");
            var secondSource = ReadRunSource(engine, 1);
            // Stop 已收集两槽位后，阻塞第一项 Cancel；允许第二 worker 先释放其源。
            using var registration = firstToken.Register(() =>
            {
                cancelling.Set();
                releaseCancellation.Wait(TimeSpan.FromSeconds(4));
            });
            stopping = Task.Run(() => engine.Stop());
            Require(cancelling.Wait(TimeSpan.FromSeconds(2)), "停止未进入受控取消回调");
            releaseSecond.TrySetResult();
            Require(SpinWait.SpinUntil(() => IsDisposed(secondSource), TimeSpan.FromSeconds(2)),
                "第二 worker 未在取消快照之后释放源");
            releaseCancellation.Set();
            Require(stopping.Wait(TimeSpan.FromSeconds(2)) && stopping.Result, "并发释放取消源不应令 Stop 抛异常");
            Require(!engine.IsRunning, "停止后不能保留运行标记");
        }
        finally
        {
            releaseSecond.TrySetResult();
            releaseCancellation.Set();
            try { if (stopping is not null) stopping.GetAwaiter().GetResult(); }
            finally { Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "并发取消检查未完整关闭 worker"); }
        }
    });

    public static void StopBeforeWorkerStartsReleasesSources() => WithHost(host =>
    {
        var calls = 0;
        var engine = new KeyLoopEngine(host, () => true, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        });
        try
        {
            var gate = typeof(KeyLoopEngine).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
            lock (gate)
            {
                // 在 worker 取得运行快照前完成启停，确定性覆盖尚无人负责释放的源。
                for (var run = 0; run < 2; run++)
                {
                    Require(engine.Start(Slots("q", "w")), "待接手轮次启动失败");
                    var sources = new[] { ReadRunSource(engine, 0), ReadRunSource(engine, 1) };
                    Require(engine.Stop(), "待接手轮次停止失败");
                    Require(sources.All(IsDisposed), "worker 尚未接手时应由停止方释放取消源");
                }
            }
            Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "待接手检查未完整关闭 worker");
            Require(calls == 0, "已停止的待接手运行不能执行按键动作");
        }
        finally { engine.Shutdown(TimeSpan.FromSeconds(2)); }
    });

    public static void RestartDuringOtherSlotCancellationSkipsOldError() => WithHost(host =>
    {
        using var firstEntered = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        using var cancelling = new ManualResetEventSlim();
        using var releaseCancellation = new ManualResetEventSlim();
        using var restarted = new ManualResetEventSlim();
        using var oldWorkerResumed = new ManualResetEventSlim();
        var failOld = NewSignal();
        var secondToken = CancellationToken.None;
        var errors = 0;
        var staleStatuses = 0;
        var newRunStarted = 0;
        var engine = new KeyLoopEngine(host, () => true, async (key, token) =>
        {
            if (key == "q")
            {
                firstEntered.Set();
                await failOld.Task;
                throw new InvalidOperationException("受控的旧轮故障");
            }
            if (key == "w")
            {
                secondToken = token;
                secondEntered.Set();
            }
            else if (key == "e") oldWorkerResumed.Set();
            else restarted.Set();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        engine.ErrorOccurred += _ => Interlocked.Increment(ref errors);
        engine.StatusUpdated += status =>
        {
            if (Volatile.Read(ref newRunStarted) == 1 && (!status.Running || status.Text.Contains("失败", StringComparison.Ordinal)))
                Interlocked.Increment(ref staleStatuses);
        };
        try
        {
            Require(engine.Start(Slots("q", "w")), "旧双槽运行启动失败");
            Require(firstEntered.Wait(TimeSpan.FromSeconds(2)) && secondEntered.Wait(TimeSpan.FromSeconds(2)),
                "旧双槽动作未开始");
            using var registration = secondToken.Register(() =>
            {
                cancelling.Set();
                releaseCancellation.Wait(TimeSpan.FromSeconds(4));
            });
            failOld.TrySetResult();
            Require(cancelling.Wait(TimeSpan.FromSeconds(2)), "故障收尾未进入其他槽位的取消回调");
            Volatile.Write(ref newRunStarted, 1);
            // 第三 worker 可立即接手新轮；第一 worker 仍停留在旧轮的取消收尾中。
            var next = Slots("e", "w", "r");
            next[1].Enabled = false;
            Require(engine.Start(next), "旧轮收尾期间应可启动新轮");
            Require(restarted.Wait(TimeSpan.FromSeconds(2)), "新轮独立槽位未运行");
            releaseCancellation.Set();
            Require(oldWorkerResumed.Wait(TimeSpan.FromSeconds(2)), "旧 worker 未完成收尾并接手新轮");
            Require(engine.IsRunning && errors == 0 && staleStatuses == 0,
                "旧轮取消完成后不得向新轮发布错误或停止状态");
        }
        finally
        {
            Volatile.Write(ref newRunStarted, 0);
            failOld.TrySetResult();
            releaseCancellation.Set();
            Require(engine.Shutdown(TimeSpan.FromSeconds(2)), "跨轮发布检查未完整关闭 worker");
        }
    });

    /// <summary>
    /// 槽位录制会注销全部全局热键，所以别的自动化工具在跑时必须拒绝开始；
    /// 被拒绝时不能留下“热键已暂停”的状态，允许录制后结束必须恢复。
    /// </summary>
    public static void SlotCaptureRefusesWhileOtherToolRuns() => WithRegistry((host, registry) =>
    {
        var craft = new NamedRuntimeTool("craft", "洗词缀");
        registry.Register(craft);
        var keyLoop = new KeyLoopTool();
        registry.Register(keyLoop);
        keyLoop.Initialize(host);
        // 测试进程里 Hotkeys 没有附着窗口，真实 RegisterAll 只会返回“尚未附着”，
        // 断言如果只看暂停标志，删掉重注册也不会变红。这里替换注册实现，直接数调用次数。
        var registers = 0;
        host.Hotkeys.RegistrationOverride = _ => { registers++; return []; };
        try
        {
            craft.IsRunning = true;
            var refusal = keyLoop.TryBeginSlotCapture();
            Require(refusal is not null && refusal.Contains("洗词缀", StringComparison.Ordinal),
                "其他工具运行时必须拒绝开始槽位录制，并点名是哪个工具");
            Require(!keyLoop.HotkeysPausedForCapture, "被拒绝时不得注销全局热键");
            Require(registers == 0, "被拒绝时不得尝试重新注册热键");

            craft.IsRunning = false;
            Require(keyLoop.TryBeginSlotCapture() is null, "没有工具运行时必须允许开始录制");
            Require(keyLoop.HotkeysPausedForCapture, "允许录制后必须处于热键暂停状态");

            var issues = keyLoop.EndSlotCapture();
            Require(!keyLoop.HotkeysPausedForCapture, "结束录制必须解除暂停标志");
            Require(registers == 1, "结束录制必须真正重注册一次热键");
            Require(issues.Count == 0, "注册成功时不得报告恢复异常");
        }
        finally
        {
            keyLoop.EndSlotCapture(notify: false);
            keyLoop.OnShutdown();
        }
    });

    /// <summary>恢复注册返回失败项时，必须从返回值报出来，不能只写日志。</summary>
    public static void SlotCaptureReportsRestoreIssues() => WithRegistry((host, registry) =>
    {
        var keyLoop = new KeyLoopTool();
        registry.Register(keyLoop);
        keyLoop.Initialize(host);
        host.Hotkeys.RegistrationOverride = _ => ["模拟注册失败：热键被占用"];
        try
        {
            Require(keyLoop.TryBeginSlotCapture() is null, "没有工具运行时必须允许开始录制");
            var issues = keyLoop.EndSlotCapture(notify: false);
            Require(issues.Count == 1 && issues[0].Contains("模拟注册失败", StringComparison.Ordinal),
                "注册失败必须从返回值报出来");
            Require(!keyLoop.HotkeysPausedForCapture, "注册流程走完（即使有失败项）应解除暂停标志");
        }
        finally { keyLoop.OnShutdown(); }
    });

    /// <summary>
    /// 重注册抛异常时不能先清暂停标志：否则后续所有恢复出口都成了空操作，热键再也回不来。
    /// </summary>
    public static void SlotCaptureKeepsRetryWhenRestoreThrows() => WithRegistry((host, registry) =>
    {
        var keyLoop = new KeyLoopTool();
        registry.Register(keyLoop);
        keyLoop.Initialize(host);
        var attempts = 0;
        host.Hotkeys.RegistrationOverride = _ =>
        {
            attempts++;
            throw new InvalidOperationException("受控的注册器故障");
        };
        try
        {
            Require(keyLoop.TryBeginSlotCapture() is null, "没有工具运行时必须允许开始录制");
            var issues = keyLoop.EndSlotCapture(notify: false);
            Require(attempts == 1 && issues.Count == 1 &&
                    issues[0].Contains("受控的注册器故障", StringComparison.Ordinal),
                "注册器异常必须转成可显示的恢复失败");
            Require(keyLoop.HotkeysPausedForCapture,
                "恢复抛异常时必须保留暂停标志，否则后续出口无法重试");

            host.Hotkeys.RegistrationOverride = _ => [];
            var retry = keyLoop.EndSlotCapture(notify: false);
            Require(retry.Count == 0 && !keyLoop.HotkeysPausedForCapture,
                "下一次出口必须能重试并成功解除暂停");
        }
        finally
        {
            host.Hotkeys.RegistrationOverride = _ => [];
            keyLoop.EndSlotCapture(notify: false);
            keyLoop.OnShutdown();
        }
    });

    public static void SharedCaptureKeepsOneOwnerAndAllowsRestoreRetry() => WithRegistry((host, registry) =>
    {
        var keyLoop = new KeyLoopTool();
        var potion = new PotionTool();
        var settings = new SettingsTool(new CraftTool(), new ClickerTool(), keyLoop, new HideoutTool());
        foreach (var tool in new ITool[] { keyLoop, potion, settings })
        {
            registry.Register(tool);
            tool.Initialize(host);
        }

        try
        {
            Require(settings.BeginHotkeyCapture().Success && settings.OwnsHotkeyCapture,
                "设置页应取得会话");
            Require(keyLoop.TryBeginSlotCapture() is not null && potion.TryBeginSlotCapture() is not null,
                "全局热键录制期间，两个槽位入口都必须拒绝暂停热键");
            var registrations = 0;
            host.Hotkeys.RegistrationOverride = _ =>
            {
                if (++registrations == 1) throw new IOException("模拟恢复错误");
                return [];
            };
            Require(keyLoop.EndSlotCapture(notify: false).Count == 0 && registrations == 0,
                "其他页面离开时不能恢复所属设置会话");
            Require(settings.EndHotkeyCapture().Count == 1 && settings.OwnsHotkeyCapture,
                "恢复异常时应保留归属以便重试");
            Require(settings.EndHotkeyCapture().Count == 0 && !host.HotkeyCapture.IsActive && registrations == 2,
                "原页面重试成功后应释放会话");

            Require(potion.TryBeginSlotCapture() is null && !settings.BeginHotkeyCapture().Success &&
                    keyLoop.TryBeginSlotCapture() is not null && !keyLoop.SetEnabled(true).Success,
                "槽位录制期间，其他录制与工具开关都要使用同一会话门禁");
            Require(potion.EndSlotCapture(notify: false).Count == 0 && keyLoop.TryBeginSlotCapture() is null,
                "药剂恢复后按键循环可接管会话");
            Require(keyLoop.EndSlotCapture(notify: false).Count == 0 && registrations == 4 && !host.HotkeyCapture.IsActive,
                "每次完成录制只恢复一次热键");
        }
        finally { keyLoop.OnShutdown(); }
    });

    private static void WithRegistry(Action<ToolHost, ToolRegistry> check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            ToolHost? host = null;
            try
            {
                var registry = new ToolRegistry();
                host = new ToolHost(registry);
                check(host, registry);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                if (host is not null)
                {
                    host.Hotkeys.UnregisterAll();
                    host.Sound.Dispose();
                    host.Notification.Dispose();
                    host.Network.Dispose();
                }
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(15)), "槽位录制防护检查超时");
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    private sealed class NamedRuntimeTool(string id, string name) : ITool, IToolRuntime
    {
        public string Id => id;
        public string Name => name;
        public string IconKey => id;
        public bool IsRunning { get; set; }
        public bool ShutdownCompleted => !IsRunning;
        public void RequestStop() => IsRunning = false;
        public void Initialize(ToolHost host) { }
        public FrameworkElement CreatePage() => throw new InvalidOperationException("检查不创建页面");
        public void OnActivate() { }
        public void OnDeactivate() { }
        public void OnShutdown() => RequestStop();
        public IReadOnlyList<HotkeyRequest> GetHotkeyRequests() => [];
        public void LoadSettings(JsonElement section) { }
        public void SaveSettings(Utf8JsonWriter writer) { writer.WriteStartObject(); writer.WriteEndObject(); }
    }

    private static object ReadField(KeyLoopEngine engine, string name)
        => typeof(KeyLoopEngine).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;

    private static void ReportLateRunningStatus(KeyLoopEngine engine, int runId, bool force)
        => typeof(KeyLoopEngine).GetMethod("ReportStatus", BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: [typeof(string), typeof(bool), typeof(bool), typeof(int?)], modifiers: null)!
            .Invoke(engine, ["按键循环运行中...", true, force, runId]);

    private static CancellationTokenSource ReadRunSource(KeyLoopEngine engine, int index)
    {
        var slots = (Array)typeof(KeyLoopEngine).GetField("_slots", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        var runtime = slots.GetValue(index)!;
        return (CancellationTokenSource)runtime.GetType().GetProperty("RunCts")!.GetValue(runtime)!;
    }

    private static bool IsDisposed(CancellationTokenSource source)
    {
        try { _ = source.Token; return false; }
        catch (ObjectDisposedException) { return true; }
    }

    private static KeyLoopSlot[] Slots(params string[] keys) => keys
        .Select(key => new KeyLoopSlot { Enabled = true, Key = key, DelaySeconds = 0.1 }).ToArray();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void WithHost(Action<ToolHost> check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            ToolHost? host = null;
            try
            {
                host = new ToolHost(new ToolRegistry());
                check(host);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                if (host is not null)
                {
                    host.Hotkeys.UnregisterAll();
                    host.Sound.Dispose();
                    host.Notification.Dispose();
                    host.Network.Dispose();
                }
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(15)), "KeyLoop 审计修复检查超时");
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
