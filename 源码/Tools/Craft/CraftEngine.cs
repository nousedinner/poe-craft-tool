using System.Windows;
using ShiKe.Services;

namespace ShiKe.Tools.Craft;

/// <summary>洗装状态推送（引擎 250ms 节流后发出）。</summary>
public sealed record CraftStatus(string Text, int UseCount, int MatchCount, bool Running);

/// <summary>负责洗装请求的认领、取消、清理和对外状态。每次洗装的执行由独立的 CraftRun 持有。</summary>
public sealed class CraftEngine
{
    private readonly ICraftEnvironment _environment;
    private readonly Func<CraftRun, CancellationToken, Task>? _craftAction;
    private readonly Func<CancellationToken, Task> _releaseKeys;
    private readonly Func<CancellationToken, Task>? _pollStopKey;
    private readonly Action? _runClaimed;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly Task _worker;
    private CraftRunRequest? _pendingRun;
    private CraftRun? _activeRun;
    private bool _running;
    private bool _shutdownRequested;
    private int _runId;
    private ParsedHotkey? _configuredStopKey;
    private (int UseCount, int MatchCount) _lastCounts;
    private Mode3DiagnosticRecorder? _diagnostics;

    public bool IsRunning { get { lock (_gate) return _running; } }
    internal bool ShutdownCompleted => _worker.IsCompleted;
    public int UseCount { get { lock (_gate) return _activeRun?.UseCount ?? _lastCounts.UseCount; } }
    public int MatchCount { get { lock (_gate) return _activeRun?.MatchCount ?? _lastCounts.MatchCount; } }

    public event Action<CraftStatus>? StatusUpdated;
    public event Action? MatchFound;
    public event Action<string>? Stopped;
    public event Action<string>? ErrorOccurred;

    public CraftEngine(ICraftEnvironment environment)
        : this(environment, null, environment.ReleaseAllKeysAsync)
    {
    }

    // 生命周期用例可单独控制认领、轮询和清理。完整模式用例通过 ICraftEnvironment 替换系统操作。
    internal CraftEngine(ICraftEnvironment environment, Func<CraftRun, CancellationToken, Task>? craftAction,
        Func<CancellationToken, Task> releaseKeys, Func<CancellationToken, Task>? pollStopKey = null, Action? runClaimed = null)
    {
        _environment = environment;
        _craftAction = craftAction;
        _releaseKeys = releaseKeys;
        _pollStopKey = pollStopKey;
        _runClaimed = runClaimed;
        _environment.Log("[引擎] CraftEngine 构造，开始等待运行请求");
        _worker = Loop();
    }

    public void Start(CraftRules rules, Dictionary<string, Point> coordinates, int delayMs,
        bool soundEnabled, bool popupEnabled, string selectedSound, int exhaustionThreshold,
        bool mode2ScourAlch, bool useExalt)
        => StartRun(rules, coordinates, delayMs, soundEnabled, popupEnabled, selectedSound, exhaustionThreshold,
            mode2ScourAlch, useExalt, batchMaps: false, stashMaps: false);

    internal void StartMapBatch(CraftRules rules, Dictionary<string, Point> coordinates, int delayMs,
        bool soundEnabled, bool popupEnabled, string selectedSound, int exhaustionThreshold, bool useExalt, bool stashMaps)
        => StartRun(rules, coordinates, delayMs, soundEnabled, popupEnabled, selectedSound, exhaustionThreshold,
            mode2ScourAlch: false, useExalt, batchMaps: true, stashMaps);

    private void StartRun(CraftRules rules, Dictionary<string, Point> coordinates, int delayMs,
        bool soundEnabled, bool popupEnabled, string selectedSound, int exhaustionThreshold,
        bool mode2ScourAlch, bool useExalt, bool batchMaps, bool stashMaps)
    {
        var resetEmergencyStop = false;
        string startMessage;
        lock (_gate)
        {
            if (_running) return;
            if (_shutdownRequested)
            {
                ErrorOccurred?.Invoke("拾刻正在关闭。请重新打开后再启动洗词缀。");
                return;
            }

            if (_environment.EmergencyToken.IsCancellationRequested)
            {
                _environment.ResetEmergencyStop();
                resetEmergencyStop = true;
            }

            batchMaps &= rules.Mode == CraftMode.Map;
            var missing = CheckCoordinates(rules, coordinates, mode2ScourAlch, useExalt, batchMaps);
            if (missing is not null)
            {
                ErrorOccurred?.Invoke($"请先在洗词缀页录制「{missing}」的坐标。");
                return;
            }

            var batchWindow = batchMaps ? new CraftInputWindow { PinToFirstTarget = true } : null;
            if (batchWindow is not null && !_environment.IsTargetForeground(batchWindow))
            {
                ErrorOccurred?.Invoke("请先在游戏前台打开背包，再启动整包洗地图。");
                return;
            }

            var emergencyToken = _environment.EmergencyToken;
            _pendingRun = new CraftRunRequest(++_runId, rules.CreateSnapshot(),
                coordinates.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                delayMs, soundEnabled, popupEnabled, selectedSound, exhaustionThreshold,
                mode2ScourAlch, useExalt, _configuredStopKey, emergencyToken,
                CancellationTokenSource.CreateLinkedTokenSource(emergencyToken), batchWindow, batchMaps && stashMaps);
            _running = true;
            WakeWorker();
            startMessage = $"[引擎] Start: runId={_runId}, mode={rules.Mode}, delay={delayMs}ms, 坐标数={coordinates.Count}";
        }
        if (resetEmergencyStop) _environment.Log("[引擎] Start: EmergencyCts 已取消，重置");
        _environment.Log(startMessage);
    }

    public void Stop()
    {
        string stopMessage;
        lock (_gate)
        {
            stopMessage = $"[引擎] Stop: runId={_runId}, 活动任务={_activeRun is not null}, " +
                          $"EmergencyCts.IsCancellationRequested={_environment.EmergencyToken.IsCancellationRequested}";
            StopLocked();
        }
        _environment.Log(stopMessage);
    }

    private void StopLocked()
    {
        _running = false;
        _activeRun?.Request.Cancellation.Cancel();
        var cancelledPending = _pendingRun is not null;
        CancelPendingRun();
        // 待运行请求由停止方发布结果，活动任务仍由自己的 finally 清理。
        if (cancelledPending) Stopped?.Invoke("已停止");
    }

    /// <summary>永久关闭常驻循环，并在限定时间内等待最后的按键释放。</summary>
    public bool Shutdown(TimeSpan timeout)
    {
        lock (_gate)
        {
            _shutdownRequested = true;
            _running = false;
            _activeRun?.Request.Cancellation.Cancel();
            CancelPendingRun();
            WakeWorker();
        }
        try { return _worker.Wait(timeout); }
        catch (AggregateException) { return _worker.IsCompleted; }
    }

    public void SetStopKey(string key)
    {
        var parsed = HotkeyParser.Parse(key);
        lock (_gate) _configuredStopKey = parsed;
    }

    private void CancelPendingRun()
    {
        if (_pendingRun is not { } pending) return;
        _pendingRun = null;
        pending.Cancellation.Cancel();
        pending.Cancellation.Dispose();
    }

    // Start 和 Shutdown 在 _gate 下投递。只保留一次唤醒，具体请求以锁内的最新状态为准。
    private void WakeWorker()
    {
        if (_wakeSignal.CurrentCount == 0) _wakeSignal.Release();
    }

    private static bool IsValid(Point point) => point.X != 0 || point.Y != 0;

    internal static bool HasCoordinate(IReadOnlyDictionary<string, Point> coordinates, string slot)
        => coordinates.TryGetValue(slot, out var point) && IsValid(point);

    /// <summary>坐标检查（对齐 Python _check_coordinates；Mode2 按子模式正确检查——修复 Python 错位 bug，方案 §6）。</summary>
    internal static string? CheckCoordinates(CraftRules rules, Dictionary<string, Point> coords,
        bool mode2ScourAlch, bool useExalt, bool batchMaps = false)
    {
        if (rules.Mode == CraftMode.Harvest)
        {
            // 庄园工艺不用通货。物品在工艺台界面内、工艺按钮也在同一界面，
            // 与背包里的装备位置不是同一处，所以工艺区域单独占一个槽位。
            if (!coords.TryGetValue(CraftSlot.HarvestBench, out var bench) || !IsValid(bench))
                return "工艺按钮";
            if (!coords.TryGetValue(CraftSlot.HarvestArea, out var area) || !IsValid(area))
                return "工艺区域";
            return null;
        }
        if (rules.Mode == CraftMode.Single)
        {
            if (!coords.TryGetValue(rules.SingleCurrency, out var c1) || !IsValid(c1))
                return Currency.Label(rules.SingleCurrency);
        }
        else if (rules.Mode == CraftMode.AltAug)
        {
            // 按子模式检查（C# 修复：Python 固定查改造/增幅，选重铸+点金时检查错位）
            if (mode2ScourAlch)
            {
                if (!coords.TryGetValue(Currency.Alchemy, out var alch) || !IsValid(alch))
                    return "点金石";
            }
            else
            {
                if (!coords.TryGetValue(Currency.Alteration, out var alt) || !IsValid(alt))
                    return "改造石";
            }
        }
        else if (rules.Mode == CraftMode.AltAugRegal)
        {
            // 破碎装备走魔法底材路线。是否需要蜕变要等到读过启动物品才知道。
            foreach (var key in new[] { Currency.Alteration, Currency.Augmentation, Currency.Regal, Currency.Scouring })
            {
                if (!HasCoordinate(coords, key))
                    return Currency.Label(key);
            }
            if (useExalt && !HasCoordinate(coords, Currency.Exalted))
                return "崇高石";
        }

        if (rules.Mode == CraftMode.Map)
        {
            var currencies = rules.Map.Strategy == MapStrategy.ChaosExalt
                ? new[] { Currency.Alchemy, Currency.Chaos }
                : new[] { Currency.Alchemy, Currency.Scouring };
            foreach (var key in currencies)
                if (!coords.TryGetValue(key, out var coordinate) || !IsValid(coordinate))
                    return Currency.Label(key);
            if (useExalt && (!coords.TryGetValue(Currency.Exalted, out var exalt) || !IsValid(exalt)))
                return "崇高石";
            if (batchMaps)
            {
                if (!coords.TryGetValue(CraftSlot.MapBackpackFirst, out var first)) return MapBackpack.FirstLabel;
                if (!coords.TryGetValue(CraftSlot.MapBackpackLast, out var last)) return MapBackpack.LastLabel;
                return new MapBackpack(first, last).IsValid ? null : "背包左上和右下格中心（核对顺序和间距）";
            }
        }

        if (!coords.TryGetValue(CraftSlot.Item, out var item) || !IsValid(item))
            return "装备位置";
        return null;
    }

    private async Task Loop()
    {
        try
        {
            while (true)
            {
                await _wakeSignal.WaitAsync().ConfigureAwait(false);
                CraftRun run;
                lock (_gate)
                {
                    if (_shutdownRequested) break;
                    if (_pendingRun is not { } request) continue;
                    _pendingRun = null;
                    run = new CraftRun(_environment, request, ReportStatus, OnSuccess, RecordMode3Miss);
                    _activeRun = run;
                }

                await RunAsync(run);
            }
        }
        finally
        {
            if (_diagnostics is { } diagnostics)
            {
                try { await diagnostics.CompleteAsync().WaitAsync(TimeSpan.FromMilliseconds(300)); }
                catch (TimeoutException) { _environment.Log("[Mode3诊断] 关闭时未能及时保存待写样本"); }
                catch (Exception error)
                {
                    _environment.Log($"[Mode3诊断] 后台写入异常结束: {error.GetType().Name}: {error.Message}");
                }
            }
        }
    }

    private async Task RunAsync(CraftRun run)
    {
        var request = run.Request;
        var runContext = run.CreateReportContext();
        _environment.Log($"[引擎] Loop: 开始运行, runId={request.Id}");
        try
        {
            _environment.ResetCraftClickInterval();
            _runClaimed?.Invoke();
            var token = request.Cancellation.Token;
            token.ThrowIfCancellationRequested();

            using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var pollToken = pollCts.Token;
            var pollTask = Task.Run(() => _pollStopKey is null ? PollStopKeyAsync(request, pollToken) : _pollStopKey(pollToken));
            try
            {
                await _releaseKeys(token);
                token.ThrowIfCancellationRequested();
                _environment.Log("[引擎] Loop: ReleaseAllKeys 完成，进入 DoCrafting");
                if (_craftAction is null) await run.ExecuteAsync(token);
                else await _craftAction(run, token);
                _environment.Log("[引擎] Loop: DoCrafting 正常结束");
            }
            finally
            {
                pollCts.Cancel();
                try { await pollTask; }
                catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException ex)
        {
            _environment.Log($"[引擎] Loop: OperationCanceledException, runId={request.Id}, " +
                             $"_workCts.Cancelled={request.Cancellation.IsCancellationRequested}, " +
                             $"EmergencyCts.Cancelled={request.EmergencyToken.IsCancellationRequested}, message={ex.Message}");
        }
        catch (Exception ex)
        {
            _environment.Log($"[引擎] Loop: 异常 runId={request.Id}: {ex}");
            lock (_gate)
            {
                if (!request.Cancellation.IsCancellationRequested)
                {
                    var message = ex is CraftRunException or InputSimulationException
                        ? ex.Message
                        : "洗词缀运行失败。请先核对当前物品状态。若问题再次出现，请反馈诊断日志。";
                    message = run.DescribeFailure(message);
                    run.CompletionReason = message;
                    if (_runId == request.Id)
                    {
                        _running = false;
                        ErrorOccurred?.Invoke(message);
                    }
                }
            }
        }
        finally
        {
            var reason = run.CompletionReason ?? "已停止";
            // 在原位置停表，释放输入之后再计算分位数和写报告。
            run.Measurement.StopTiming();
            try { await _releaseKeys(CancellationToken.None); } catch { }
            _environment.Log($"[引擎] Loop: finally 兜底释放完成, runId={request.Id}");
            if (run.Measurement.HasAffixFailureEvidence) Diagnostics.EnqueueReport(SaveReport);
            else SaveReport();

            lock (_gate)
            {
                request.Cancellation.Dispose();
                _lastCounts = (run.UseCount, run.MatchCount);
                _activeRun = null;
                if (_runId == request.Id)
                {
                    _running = false;
                    _environment.Log($"[引擎] Loop: Stopped 事件触发, runId={request.Id}, reason={reason}");
                    Stopped?.Invoke(reason);
                }
            }

            void SaveReport()
            {
                var summary = run.Measurement.Stop(reason);
                var report = CraftRunReportStore.Save(run.Measurement, summary, runContext, _environment.DataDirectory);
                _environment.Log($"[洗装报告] {report.Text} report={report.Path ?? "未保存"}");
            }
        }
    }

    private async Task PollStopKeyAsync(CraftRunRequest request, CancellationToken token)
    {
        if (request.StopKey is not { } key) return;
        while (true)
        {
            await Task.Delay(50, token);
            if (!IsRunning || !_environment.IsKeyDown(key.Vk) ||
                !HotkeyParser.AreModifiersPressed(key.Modifiers, _environment.IsKeyDown)) continue;

            lock (_gate)
            {
                // 上一次轮询不能越过取消或运行代次去停止新请求。
                if (token.IsCancellationRequested || _runId != request.Id) return;
                StopLocked();
            }
            _environment.Log("[引擎] PollStopKey: 检测到停止键物理按下，已停止");
            return;
        }
    }

    private void ReportStatus(CraftRun run, string text, bool force)
    {
        lock (_gate)
        {
            if (_runId != run.Request.Id) return;
            var now = DateTime.Now;
            if (!force && now - run.LastStatusTime < TimeSpan.FromMilliseconds(250)) return;
            run.LastStatusTime = now;
            StatusUpdated?.Invoke(new CraftStatus(text, run.UseCount, run.MatchCount, _running));
        }
    }

    private void OnSuccess(CraftRun run, CancellationToken token)
    {
        lock (_gate)
        {
            CheckActive();
            var message = run.BatchCompletionMessage ?? $"匹配成功！共使用 {run.UseCount} 次通货。";
            _environment.Log($"[引擎] OnSuccess: {message} " +
                             $"soundEnabled={run.Request.SoundEnabled}, selectedSound={run.Request.SelectedSound}");
            ReportStatus(run, message, force: true);
            // 状态订阅者可能在同一线程停止并排入新运行。
            CheckActive();
            run.CompletionReason = message;
            if (run.Request.SoundEnabled) _environment.PlayCompletionSound(run.Request.SelectedSound);
            if (run.Request.PopupEnabled) _environment.ShowCompletionNotification(message);
            MatchFound?.Invoke();
        }

        void CheckActive()
        {
            token.ThrowIfCancellationRequested();
            if (!_running || _runId != run.Request.Id) throw new OperationCanceledException(token);
        }
    }

    private Mode3DiagnosticRecorder Diagnostics
        => _diagnostics ??= new Mode3DiagnosticRecorder(_environment.DataDirectory, _environment.Log);

    private void RecordMode3Miss(Mode3DiagnosticSample sample) => Diagnostics.Enqueue(sample);
}
