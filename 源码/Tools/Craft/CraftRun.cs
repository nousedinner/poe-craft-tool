using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using ShiKe.Services;

namespace ShiKe.Tools.Craft;

internal sealed record CraftRunRequest(int Id, CraftRules Rules, IReadOnlyDictionary<string, Point> Coordinates,
    int DelayMs, bool SoundEnabled, bool PopupEnabled, string SelectedSound, int ExhaustionThreshold,
    bool Mode2ScourAlch, bool UseExalt, ParsedHotkey? StopKey,
    CancellationToken EmergencyToken, CancellationTokenSource Cancellation, CraftInputWindow? BatchWindow = null, bool StashMaps = false);

/// <summary>一次洗装的配置快照、同步状态和各模式执行。由引擎串行认领和收尾。</summary>
internal sealed partial class CraftRun(ICraftEnvironment environment, CraftRunRequest request,
    Action<CraftRun, string, bool> statusUpdated, Action<CraftRun, CancellationToken> completed,
    Action<Mode3DiagnosticSample> recordMode3Miss)
{
    private const int ZeroAffixAlterationLimit = 3;
    private const string CorruptedItemMessage = "物品已污染，无法重塑词缀。";
    private const string UnverifiedExclusionsMessage = "未读到可核对排除词缀的完整物品信息，已停止。请检查高级物品复制快捷键和客户端文本。";
    private static readonly CraftTimingProfile Timing = CraftTimingProfile.Default;
    private readonly ICraftEnvironment _environment = environment;
    private readonly CraftInputWindow? _batchInput = request.BatchWindow;
    private readonly CraftCopyPreference? _copyPreference = request.Rules.Mode is
        CraftMode.Single or CraftMode.AltAug or CraftMode.AltAugRegal or CraftMode.Map ? new CraftCopyPreference() : null;
    private string? _activeCurrency;
    private Point _activeCurrencyCoordinate;
    private int _consecutiveZeroAffixAlterations;

    private sealed record CraftStep(string Label, string? Currency, CraftCurrencyOperation Operation, string CopySlot, Point CopyPoint,
        Func<CraftInputWindow, CancellationToken, Task> Click,
        Func<CraftInputWindow, CancellationToken, Task>? Reselect,
        Func<CraftItemSnapshot, bool>? PreserveMatch = null);

    private readonly record struct CopyAttempt(string? Text, bool HasNewData);

    private readonly record struct CraftRecheck(CraftItemSnapshot? Item, bool Changed, string? Issue = null,
        string? ReasonCode = null, CraftTransitionCheck? TransitionFailure = null)
    {
        internal bool Valid => Item is not null && Issue is null && TransitionFailure is null;
    }

    internal CraftRunRequest Request { get; } = request;
    internal CraftRunMeasurement Measurement { get; } = new();
    internal string? CompletionReason { get; set; }
    internal DateTime LastStatusTime { get; set; }
    internal int UseCount { get; private set; }
    internal int MatchCount { get; private set; }

    internal object CreateReportContext() => new
    {
        version = NetworkService.CurrentVersion.ToString(),
        profile = "稳健组合", timings = Timing,
        configuredDelayMs = Request.DelayMs, effectiveFirstWaitMs = Timing.FirstWaitMs(Request.DelayMs),
        copyRetryBackoffMs = CraftStateSync.RetryBackoffMs,
        requiredSameCopies = CraftStateSync.RequiredSameCopies,
        reselectAtWindow = CraftStateSync.ReselectAtWindow,
        stallWindowLimit = CraftStateSync.StallWindowLimit,
        changeTimeoutMs = CraftStateSync.CalculateChangeTimeoutMs(Request.DelayMs),
        exhaustionThreshold = Request.ExhaustionThreshold, mousePressMs = 20, currencySelectionWaitMs = 200,
        mode2ScourAlch = Request.Mode2ScourAlch, useExalt = Request.UseExalt,
        batchMaps = _batchInput is not null, stashMaps = Request.StashMaps,
        mode2AltShortcut = Request.Rules.Mode == CraftMode.AltAug,
        mode2AltSettleMs = CraftAltClick.ModifierSettleMs,
        copyShortcut = "Ctrl+C",
        copyShortcutFallback = _copyPreference is not null ? "Ctrl+Alt+C" : null,
        rules = Request.Rules,
    };

    internal Task ExecuteAsync(CancellationToken token)
    {
        _environment.Log($"[洗装时序] 稳健组合：首次等待{Timing.FirstWaitMs(Request.DelayMs)}ms，装备移动{Timing.ItemMovementMs}ms，" +
                         $"复制前后{Timing.CopyBeforeMs}+{Timing.CopyAfterMs}ms，读取间隔{Timing.ClipboardPollMs}ms");
        return Request.Rules.Mode switch
        {
            CraftMode.Single => Mode1Async(token),
            CraftMode.AltAug => Request.Mode2ScourAlch ? Mode2ScourAlchAsync(token) : Mode2Async(token),
            CraftMode.AltAugRegal => Mode3Async(token),
            CraftMode.Harvest => HarvestAsync(token),
            CraftMode.Map => _batchInput is { } batchWindow ? MapBatchAsync(batchWindow, token) : MapAsync(token),
            _ => Task.CompletedTask,
        };
    }

    // ── 低层操作（对齐 auto_operator.py）──

    private async Task AwaitForegroundAsync(CancellationToken token, CraftInputWindow? window = null)
    {
        token.ThrowIfCancellationRequested();
        if (_environment.IsTargetForeground(window)) return;
        if (window is { StopOnForegroundLoss: true }) throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
        ReportStatus($"⏳ 等待切换至游戏窗口（{_environment.TargetProcess}）...");
        Measurement.PauseForeground();
        ForegroundWaitResult wait;
        try { wait = await _environment.WaitForTargetForegroundAsync(token, window); }
        finally { Measurement.ResumeForeground(); }
        if (!wait.ShiftWasHeld) return;

        if (_activeCurrency is null)
            throw new InputSimulationException("返回游戏后无法确认当前通货。请重新启动任务。");

        ReportStatus($"已返回游戏，重新选择{Currency.Label(_activeCurrency)}...");
        _environment.Log($"[引擎] 前台恢复: 重新选择 {_activeCurrency} " +
                 $"({_activeCurrencyCoordinate.X},{_activeCurrencyCoordinate.Y}) 并恢复 Shift");
        await _environment.ReleaseAllKeysAsync(token);
        await _environment.RightClickAsync((int)_activeCurrencyCoordinate.X,
            (int)_activeCurrencyCoordinate.Y, token, window);
        await Task.Delay(200, token);
        await _environment.HoldShiftAsync(token, window);
    }

    /// <summary>
    /// 选择一类通货。所有模式共用同一条安全路径，避免 Ctrl/Alt/Shift 残留令右键失效。
    /// 固定附加 0.2s 等待来自旧版实机经验，确保通货已附着到光标。
    /// </summary>
    private async Task SelectCurrencyAsync(string currency, Point coordinate, CancellationToken token, CraftInputWindow? window = null)
    {
        window ??= _batchInput;
        await AwaitForegroundAsync(token, window);
        await _environment.ReleaseAllKeysAsync(token);
        _environment.Log($"[引擎] 选择通货开始: {currency} ({coordinate.X},{coordinate.Y})");
        await _environment.RightClickAsync((int)coordinate.X, (int)coordinate.Y, token, window);
        await Task.Delay(200, token);
        _activeCurrency = currency;
        _activeCurrencyCoordinate = coordinate;
        _environment.Log($"[引擎] 选择通货完成: {currency}");
    }

    // 所有模式的复制尝试共用同一退避与预算。调用方负责判断何时接受物品或提前停止。
    private async IAsyncEnumerable<(string? Text, bool AlternatePending)> CopyAttemptsAsync(Point point,
        Stopwatch stopwatch, int timeoutMs, int firstWaitMs, bool isBaseline, [EnumeratorCancellation] CancellationToken token,
        CraftInputWindow? window = null, Func<bool>? requireSequence = null)
    {
        _copyPreference?.BeginItemRead();
        if (firstWaitMs > 0) await Task.Delay(firstWaitMs, token);
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var attempt = await TryCopyClipboardOnceAsync(point, isBaseline, token, window, requireSequence?.Invoke() == true);
            yield return (attempt.Text, _copyPreference?.IsTryingAlternate(_environment.IsShiftHeld, isBaseline) == true);
            if (stopwatch.ElapsedMilliseconds >= timeoutMs) yield break;
            await Task.Delay(CraftStateSync.RetryBackoffMs, token);
        }
    }

    private async Task<CopyAttempt> TryCopyClipboardOnceAsync(Point point, bool isBaseline, CancellationToken token,
        CraftInputWindow? window, bool requireSequence, bool requireClipboard = false)
    {
        await AwaitForegroundAsync(token, window);
        Measurement.CopyAttempt();
        await _environment.MoveToAsync((int)point.X, (int)point.Y, Timing.ItemMovementMs, token, window);
        if (!_environment.TryClearClipboard(token))
        {
            Measurement.EmptyCopy();
            if (requireClipboard) throw new CraftRunException("无法清空剪贴板。请检查是否有其他程序占用剪贴板。");
            return default;
        }

        var copyPreference = _copyPreference;
        var checkSequence = requireSequence || copyPreference is not null;
        var shiftHeld = copyPreference is not null && _environment.IsShiftHeld;
        var withAlt = copyPreference?.UseAlt(shiftHeld, isBaseline) == true;
        var shortcut = withAlt ? "Ctrl+Alt+C" : "Ctrl+C";
        if (copyPreference?.IsTryingAlternate(shiftHeld, isBaseline) == true)
            _environment.Log($"[剪贴板] 准备尝试备用复制 {shortcut}");

        var stopwatch = Stopwatch.StartNew();
        var sequenceBeforeCopy = await _environment.CopyItemTextAsync(Timing.CopyBeforeMs, Timing.CopyAfterMs,
            withAlt, captureClipboardSequence: checkSequence, token, window);
        if (checkSequence && sequenceBeforeCopy == 0)
        {
            _environment.Log("[剪贴板] 发键前无法读取剪贴板写入序号，本次未发送复制快捷键");
            Measurement.EmptyCopy();
            if (requireClipboard) throw new CraftRunException("无法读取剪贴板写入序号，未能复制当前格。");
            return default;
        }
        while (stopwatch.ElapsedMilliseconds < CraftStateSync.CopyAttemptTimeoutMs)
        {
            token.ThrowIfCancellationRequested();
            Measurement.ClipboardRead();
            var text = _environment.ReadClipboardText(checkSequence ? sequenceBeforeCopy : null, token);
            if (ClipboardHelper.IsItemText(text))
            {
                var withoutHeaders = copyPreference is not null && (shiftHeld || isBaseline) &&
                                     !AffixEngine.HasAffixHeaderLine(text);
                _environment.Log(withoutHeaders
                    ? $"[剪贴板] 本次复制收到物品文本但无高级词缀头: {stopwatch.ElapsedMilliseconds}ms, shortcut={shortcut}"
                    : $"[剪贴板] 获取新物品文本成功: {stopwatch.ElapsedMilliseconds}ms, {text.Length} chars");
                if (copyPreference?.RecordAttempt(receivedFreshItem: !withoutHeaders, shiftHeld,
                        isBaseline, receivedHeaderlessItem: withoutHeaders) == true)
                    _environment.Log($"[剪贴板] 本轮复制首选已切换至 {shortcut}");
                return new(text, HasNewData: true);
            }
            await Task.Delay(Timing.ClipboardPollMs, token);
        }

        copyPreference?.RecordAttempt(receivedFreshItem: false, shiftHeld, isBaseline);
        var sequenceAfterCopy = checkSequence ? _environment.ReadClipboardSequenceNumber() : 0;
        var sequenceInfo = !checkSequence ? "" : $", seqBefore={sequenceBeforeCopy}, seqNow={sequenceAfterCopy}";
        _environment.Log($"[剪贴板] 本次复制未收到物品文本: {stopwatch.ElapsedMilliseconds}ms, shortcut={shortcut}{sequenceInfo}");
        Measurement.EmptyCopy();
        if (requireClipboard && sequenceAfterCopy == 0)
            throw new CraftRunException("无法确认剪贴板写入序号，请核对复制是否可用。");
        return new(null, sequenceAfterCopy != 0 && sequenceAfterCopy != sequenceBeforeCopy);
    }

    private Task<CraftItemSnapshot> CopyBaselineWithRetryAsync(string context, CancellationToken token)
        => CopyWithRetryAsync(context, CraftSlot.Item, isBaseline: true, token);

    // 运行期快照走统一解析：破碎词缀占真实词缀位是解析层事实，不再由调用方选择。
    internal static CraftItemSnapshot CreateItemSnapshot(string text)
        => new(text);

    // 备用组合仍读不到高级头时，保留已收到的原文供各模式检查基线。
    private async Task<CraftItemSnapshot> CopyWithRetryAsync(string context, string slot, bool isBaseline, CancellationToken token)
    {
        var timeoutMs = CraftStateSync.CalculateChangeTimeoutMs(Request.DelayMs);
        var stopwatch = Stopwatch.StartNew();
        var attempts = 0;
        string? captured = null;
        await foreach (var (text, alternatePending) in CopyAttemptsAsync(Request.Coordinates[slot], stopwatch, timeoutMs, firstWaitMs: 0,
                           isBaseline, token))
        {
            attempts++;
            captured = text ?? captured;
            if (captured is not null && !alternatePending) break;
        }

        if (captured is not null)
        {
            var operation = isBaseline ? "启动基线已建立" : "复制成功";
            _environment.Log($"[同步] {context} {operation}: " +
                             $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}, {captured.Length} chars");
            var snapshot = CreateItemSnapshot(captured);
            if (isBaseline) Measurement.RecordBaseline(captured);
            else
            {
                if (snapshot.IsCorrupted)
                {
                    Measurement.SyncFailed();
                    _environment.Log($"[同步] {context} 读到已污染物品: " +
                                     $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}, budget={timeoutMs}ms");
                    throw new CraftRunException(CorruptedItemMessage);
                }
                Measurement.RecordObservedItem(captured);
            }
            return snapshot;
        }

        _environment.Log($"[同步] {context} {(isBaseline ? "启动基线复制超时" : "复制超时")}: " +
                         $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}, budget={timeoutMs}ms");
        if (!isBaseline) Measurement.SyncFailed();
        throw isBaseline
            ? new CraftRunException(Request.Rules.Mode == CraftMode.Map
                ? "未读到地图的物品信息。请核对地图坐标、复制快捷键和运行权限。"
                : "无法读取物品信息。请检查录制坐标、复制快捷键冲突及运行权限。")
            : CreateRuntimeCopyFailure(slot);
    }

    private async Task<CraftObservation> WaitForExpectedTransitionAsync(CraftItemSnapshot baseline,
        CraftStep step, CraftInputWindow window, int firstClickNumber, CancellationToken token)
    {
        var timeoutMs = CraftStateSync.CalculateChangeTimeoutMs(Request.DelayMs);
        var stopwatch = Stopwatch.StartNew();
        var attempts = 0;
        var sameCopies = 0;
        var differentRejectedCopies = 0;
        var emptyCopies = 0;
        var rejectionLimit = Math.Max(1, Request.ExhaustionThreshold);
        var before = baseline.State;
        var lastReason = "未收到有效物品文本";
        CraftTransitionCheck? transitionFailure = null;
        CraftItemSnapshot? rejectedItem = null;
        (CraftItemSnapshot Item, bool NeedsFullText)? pendingCopy = null;
        var stopForAffixIssue = false;
        var stopTrigger = CraftWindowStopTrigger.ObservationBudget;
        // 破碎蓝装的改造同文是合法结果：保留原有快速判定，只提前收窗，后续仍走补点前复查。
        var allowUnchanged = CraftStateSync.CanAcceptUnchangedAlteration(Request.Rules.Mode, step.Operation, baseline);
        var sequenceRequired = false;
        Func<bool>? requireSequence = step.CopySlot == CraftSlot.HarvestArea ? () => sequenceRequired : null;

        try
        {
            await foreach (var (candidate, alternatePending) in CopyAttemptsAsync(step.CopyPoint, stopwatch, timeoutMs,
                               Timing.FirstWaitMs(Request.DelayMs), isBaseline: false, token, window, requireSequence))
            {
                token.ThrowIfCancellationRequested();
                attempts++;
                if (candidate is null)
                {
                    emptyCopies++;
                    if (!alternatePending && pendingCopy is { NeedsFullText: false } fallback)
                        return Confirm(fallback.Item);
                }
                else
                {
                    // 新写入要独立判定。备用键读回原物品或不兼容状态时，先前的无头候选随即失效。
                    var verifyingExclusions = pendingCopy is { NeedsFullText: true };
                    pendingCopy = null;
                    var changed = baseline.HasChangedTo(candidate);
                    if (!changed && requireSequence is not null && !sequenceRequired)
                    {
                        // 庄园常规路径沿用 Ctrl+C。首份同文只是迹象，后续必须验证写入序号。
                        sequenceRequired = true;
                        continue;
                    }
                    var observed = changed ? CreateItemSnapshot(candidate) : baseline;
                    var after = observed.State;
                    var check = CraftStateSync.CheckTransition(Request.Rules.Mode, step.Operation, baseline, observed, changed);
                    var badHeader = IsAffixHeaderIssue(check.Reason);
                    var mapError = Request.Rules.Mode == CraftMode.Map ? GetMapReadError(observed.Parsed) : null;
                    var incompatible = mapError ?? (changed && observed.IsCorrupted ? "读到已污染物品" : null);
                    if (incompatible is null && (!changed || check.Accepted) &&
                        NeedsFullTextForExclusions(observed, verifyingExclusions))
                    {
                        pendingCopy = (observed, true);
                        Measurement.RejectCopy(unchanged: !changed);
                        continue; // 在原观察预算内只复读，不能凭缺失的词缀名宣布命中或补点。
                    }
                    if (check.Accepted && incompatible is null &&
                        (!badHeader || CanProceedWithoutExplicitAffixHeaders(step.Operation, observed, changed)))
                    {
                        if (badHeader)
                            _environment.Log($"[同步] {step.Label}收到符合转换的文本，词缀头证据={check.Reason}");
                        if (!alternatePending) return Confirm(observed);
                        pendingCopy = (observed, false);
                        continue;
                    }

                    if (changed) differentRejectedCopies++;
                    else sameCopies++;
                    Measurement.RejectCopy(unchanged: !changed);
                    if (allowUnchanged && !alternatePending && sameCopies >= CraftStateSync.RequiredSameCopies &&
                        differentRejectedCopies == 0)
                    {
                        // 两次有效复制一致即可确认这一击没有产生新结果，立即收窗；
                        // 外层仍会做补点前复查，晚到变化不会被跳过。
                        _environment.Log($"[同步] {step.Label} 两次有效复制均为相同的破碎装备，提前收窗交复查: " +
                                         $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}, empty={emptyCopies}");
                        stopTrigger = CraftWindowStopTrigger.LegalUnchanged;
                        break;
                    }
                    if (incompatible is not null)
                    {
                        rejectedItem = observed;
                        transitionFailure = null;
                        lastReason = incompatible;
                        stopTrigger = CraftWindowStopTrigger.IncompatibleItem;
                        if (mapError is not null && alternatePending && !observed.IsCorrupted && !observed.Parsed.IsUnidentified)
                            continue;
                        break;
                    }
                    if (badHeader)
                    {
                        if (transitionFailure is not { } previous || !IsAffixHeaderIssue(previous.Reason))
                        {
                            rejectedItem = observed;
                            transitionFailure = check;
                        }
                        lastReason = DescribeAffixHeaderIssue(check.Reason);
                        stopForAffixIssue |= check.Accepted;
                    }
                    else if (changed && rejectedItem is null)
                    {
                        rejectedItem = observed;
                        transitionFailure = check;
                        lastReason = $"状态转换不符合 {step.Operation}：{before.Rarity}/{before.ExplicitAffixCount} → {after.Rarity}/{after.ExplicitAffixCount}";
                    }
                    else if (differentRejectedCopies == 0)
                    {
                        lastReason = "完整物品文本仍与点击前相同";
                    }
                    _environment.Log($"[同步] {step.Label} 尚未观察到预期转换: total={stopwatch.ElapsedMilliseconds}ms, " +
                                     $"attempt={attempts}, reason={lastReason}");
                }

                if (alternatePending) continue;
                if (stopForAffixIssue)
                {
                    stopTrigger = CraftWindowStopTrigger.IncompatibleItem;
                    break;
                }
                if (differentRejectedCopies > 0 && sameCopies + differentRejectedCopies >= rejectionLimit)
                {
                    stopTrigger = CraftWindowStopTrigger.RejectionLimit;
                    break;
                }
            }

            token.ThrowIfCancellationRequested();
            if (pendingCopy is { } last)
            {
                if (!last.NeedsFullText) return Confirm(last.Item);
                Measurement.SyncFailed();
                Measurement.RecordAffixFailure("UnverifiedExclusions", last.Item, step.Label);
                throw new CraftRunException(UnverifiedExclusionsMessage);
            }
        }
        catch (OperationCanceledException)
        {
            RecordInterruptedWindow(CraftWindowStopTrigger.Cancelled);
            throw;
        }
        catch (InputSimulationException error)
        {
            Measurement.SyncFailed();
            var interrupted = window.LostForeground ? CraftWindowStopTrigger.ForegroundLost : CraftWindowStopTrigger.InputFailed;
            var interruptedWindow = GetWindow(interrupted);
            LogFailure(interruptedWindow, error.Message);
            return new(CraftObservationOutcome.Failed, null, interruptedWindow, error.Message, rejectedItem, transitionFailure, error);
        }
        Measurement.SyncFailed();
        var reason = transitionFailure is { } failure && IsAffixHeaderIssue(failure.Reason)
            ? failure.Reason.ToString() : lastReason;
        LogFailure(GetWindow(stopTrigger), reason);
        var outcome = sameCopies >= CraftStateSync.RequiredSameCopies && differentRejectedCopies == 0
            ? CraftObservationOutcome.Unchanged : CraftObservationOutcome.Failed;
        return new(outcome, null, GetWindow(stopTrigger), lastReason, rejectedItem, transitionFailure);

        CraftObservationWindow GetWindow(CraftWindowStopTrigger trigger) => new(attempts, sameCopies, emptyCopies,
            differentRejectedCopies, trigger, stopwatch.ElapsedMilliseconds, timeoutMs, rejectionLimit);

        void LogFailure(CraftObservationWindow failed, string reason)
            => _environment.Log($"[同步] {step.Label} 状态转换确认失败: total={failed.ElapsedMs}ms, attempts={failed.Attempts}, " +
                                $"same={failed.Same}, different={failed.Different}, empty={failed.Empty}, " +
                                $"reason={reason}, stop={failed.StopTrigger}, budget={failed.BudgetMs}ms");

        void RecordInterruptedWindow(CraftWindowStopTrigger trigger)
        {
            Measurement.SyncFailed();
            RecordStallWindow(firstClickNumber, step, GetWindow(trigger), 0, lastReason, rejectedItem);
        }

        CraftObservation Confirm(CraftItemSnapshot observed)
        {
            token.ThrowIfCancellationRequested();
            var after = observed.State;
            _environment.Log($"[同步] {step.Label} 状态转换已确认: {before.Rarity}/{before.ExplicitAffixCount}→" +
                             $"{after.Rarity}/{after.ExplicitAffixCount}, total={stopwatch.ElapsedMilliseconds}ms, " +
                             $"attempts={attempts}, rejected={sameCopies + differentRejectedCopies}, empty={emptyCopies}");
            Measurement.ConfirmTransition(observed.Text);
            return CraftObservation.Accepted(observed);
        }
    }

    private async Task<CraftItemSnapshot> ExecuteStepWithRecoveryAsync(CraftItemSnapshot baseline, CraftStep step,
        CancellationToken token)
    {
        var window = _batchInput?.ForNextStep() ?? new CraftInputWindow();
        var firstClickNumber = UseCount + 1;
        var unchangedWindows = 0;
        var segmentStop = CraftStallStopTrigger.InputFailed;
        (int ClickNumber, CraftObservation Observation)? diagnostic = null;

        try
        {
            while (true)
            {
                await SendStepClickAsync(step, window, token);
                var observation = await WaitForExpectedTransitionAsync(baseline, step, window, firstClickNumber, token);
                if (observation.Item is { } accepted)
                {
                    segmentStop = CraftStallStopTrigger.TransitionAccepted;
                    return accepted;
                }

                var unchanged = observation.Outcome == CraftObservationOutcome.Unchanged;
                if (unchanged) unchangedWindows++;
                RecordStallWindow(firstClickNumber, step, observation.Window, unchanged ? unchangedWindows : 0,
                    observation.Reason, observation.RejectedItem);
                if (observation.CanCaptureDiagnostic) diagnostic = (UseCount, observation);
                if (!unchanged)
                {
                    if (observation.InputError is { } inputError)
                        ExceptionDispatchInfo.Throw(inputError);
                    segmentStop = CraftStallStopTrigger.ObservationFailed;
                    throw CreateObservationFailure(baseline, step, observation);
                }

                window.StartRecovery();
                RequireRecoveryForeground(window, token);
                if (!baseline.IsCorrupted && step.PreserveMatch?.Invoke(baseline) == true)
                {
                    token.ThrowIfCancellationRequested();
                    Measurement.RecordObservedItem(baseline.Text);
                    segmentStop = CraftStallStopTrigger.ExistingMatch;
                    return baseline;
                }
                if (unchangedWindows == CraftStateSync.StallWindowLimit)
                {
                    segmentStop = CraftStallStopTrigger.StallLimit;
                    var message = (step.Operation, step.Currency) switch
                    {
                        (CraftCurrencyOperation.Exalted, _) =>
                            $"崇高石连续 {unchangedWindows} 次点击后未观察到新增词缀。当前识别到 {baseline.State.ExplicitAffixCount} 条显式词缀，请核对通货余量、录制位置和前后缀空位。",
                        (_, { } currency) =>
                            $"{Currency.Label(currency)}连续 {unchangedWindows} 次点击均未观察到物品变化。请核对通货余量、录制位置及通货是否适用于该物品。",
                        _ => $"工艺按钮连续 {unchangedWindows} 次点击均未观察到物品变化。请核对工艺按钮、工艺区域及工艺是否适用于当前物品。",
                    };
                    throw new CraftRunException(message);
                }

                if (RecoveryItemIssue(step, baseline, beforeClick: true) is { } issue)
                {
                    segmentStop = CraftStallStopTrigger.RecheckFailed;
                    _environment.Log($"[同步] {step.Label} 补点前复查失败: outcome=IncompatibleItem, reasonCode={issue.Code}, " +
                                     $"attempts=0, elapsed=0ms, reason={issue.Message}");
                    throw CreateRecoveryItemFailure(step, baseline, issue.Code, issue.Message);
                }

                if (unchangedWindows == CraftStateSync.ReselectAtWindow)
                {
                    var action = step.Reselect is null ? "正在复核工艺区域" : "正在重选并复核装备";
                    ReportStatus($"{step.Label}未观察到变化，{action}…", force: true);
                    RequireRecoveryForeground(window, token);
                    if (step.Reselect is { } reselect)
                    {
                        Measurement.ReselectionStarted();
                        await reselect(window, token);
                        Measurement.ReselectionCompleted();
                    }
                }

                var recheck = await RecheckBeforeClickAsync(baseline, step, window, firstClickNumber, token);
                if (!recheck.Valid)
                {
                    segmentStop = CraftStallStopTrigger.RecheckFailed;
                    throw CreateRecheckFailure(baseline, step, recheck);
                }
                if (!recheck.Changed) continue;
                segmentStop = CraftStallStopTrigger.TransitionAccepted;
                Measurement.ConfirmTransition(recheck.Item!.Text);
                _environment.Log($"[同步] {step.Label}补点前复查已确认原击的变化");
                return recheck.Item;
            }
        }
        catch (OperationCanceledException)
        {
            segmentStop = CraftStallStopTrigger.Cancelled;
            throw;
        }
        catch (Exception error)
        {
            var foregroundLost = error is InputSimulationException && window.LostForeground;
            if (foregroundLost) segmentStop = CraftStallStopTrigger.ForegroundLost;
            if (diagnostic is { } evidence && !token.IsCancellationRequested)
            {
                var diagnosticStarted = Stopwatch.GetTimestamp();
                await StopDiagnostics.CaptureAsync(_environment, Request, evidence.ClickNumber,
                    step.Currency, step.Label, step.Operation, step.CopySlot, step.CopyPoint, window, baseline,
                    evidence.Observation.Window, segmentStop, UseCount, evidence.Observation.Reason!, CreateItemSnapshot, token);
                Measurement.ExcludeDiagnosticTime(Stopwatch.GetElapsedTime(diagnosticStarted).TotalMilliseconds);
            }
            token.ThrowIfCancellationRequested();
            if (foregroundLost && window.StopOnForegroundLoss)
                throw new InputSimulationException(CraftInputWindow.LostForegroundMessage, error);
            throw;
        }
        finally
        {
            if (token.IsCancellationRequested) segmentStop = CraftStallStopTrigger.Cancelled;
            Measurement.FinishStallSegment(firstClickNumber, segmentStop.ToString());
        }
    }

    private void RecordStallWindow(int firstClickNumber, CraftStep step, CraftObservationWindow window,
        int unchangedStreak, string? reason, CraftItemSnapshot? rejectedItem)
    {
        Measurement.RecordStallWindow(firstClickNumber, new(UseCount, step.Label, step.Currency,
            window.Attempts, window.Same, window.Empty, window.Different, window.StopTrigger.ToString(),
            window.ElapsedMs, window.BudgetMs, window.RejectionLimit, reason,
            rejectedItem is null ? null : CraftRunMeasurement.TruncateEvidence(rejectedItem.Text)), unchangedStreak);
    }

    private async Task<CraftRecheck> RecheckBeforeClickAsync(CraftItemSnapshot baseline,
        CraftStep step, CraftInputWindow window, int firstClickNumber, CancellationToken token)
    {
        _copyPreference?.BeginItemRead();
        var stopwatch = Stopwatch.StartNew();
        var attempts = 1;
        var outcome = "InputFailed";
        CraftRecheck result = default;

        try
        {
            var firstCopy = await TryCopyClipboardOnceAsync(step.CopyPoint, isBaseline: false, token, window, requireSequence: true);
            var first = Check(firstCopy.Text);
            result = first;
            var verifyingExclusions = false;
            if (_copyPreference?.IsTryingAlternate(_environment.IsShiftHeld) == true)
            {
                verifyingExclusions = first.Valid && NeedsFullTextForExclusions(first.Item!);
                await Task.Delay(CraftStateSync.RetryBackoffMs, token);
                attempts++;
                var alternateCopy = await TryCopyClipboardOnceAsync(step.CopyPoint, isBaseline: false, token, window, requireSequence: true);
                result = ChooseRecheck(first, Check(alternateCopy.Text));
            }
            RequireRecoveryForeground(window, token);
            if (result.Valid && NeedsFullTextForExclusions(result.Item!, verifyingExclusions))
                result = result with { Issue = UnverifiedExclusionsMessage, ReasonCode = "UnverifiedExclusions" };
            outcome = result.Item is null ? "NoFreshText" : !result.Valid ? "IncompatibleItem" : result.Changed ? "Accepted" : "Unchanged";
            return result;
        }
        catch (OperationCanceledException)
        {
            outcome = "Cancelled";
            throw;
        }
        catch (InputSimulationException) when (window.LostForeground)
        {
            outcome = "ForegroundLost";
            throw;
        }
        finally
        {
            var elapsed = stopwatch.ElapsedMilliseconds;
            var reasonCode = result.TransitionFailure?.Reason.ToString() ?? result.ReasonCode;
            Measurement.RecordStallRecheck(firstClickNumber, new(UseCount, attempts, elapsed,
                outcome, reasonCode, result.Issue,
                !result.Valid && result.Item is { } item ? CraftRunMeasurement.TruncateEvidence(item.Text) : null));
            if (outcome is not ("Accepted" or "Unchanged"))
                _environment.Log($"[同步] {step.Label} 补点前复查失败: outcome={outcome}, reasonCode={reasonCode ?? outcome}, " +
                                 $"attempts={attempts}, elapsed={elapsed}ms, reason={result.Issue}");
        }

        CraftRecheck Check(string? candidate)
        {
            if (candidate is null) return default;
            var changed = baseline.HasChangedTo(candidate);
            var item = changed ? CreateItemSnapshot(candidate) : baseline;
            if (RecoveryItemIssue(step, item, beforeClick: !changed) is { } issue)
                return new(item, changed, issue.Message, issue.Code);
            var check = CraftStateSync.CheckTransition(Request.Rules.Mode, step.Operation, baseline, item, changed);
            var headerIssue = check.Reason;
            if (step.Currency is not (null or Currency.Custom) && item.Parsed.Rarity is ItemRarity.Magic or ItemRarity.Rare)
                headerIssue = CraftDecisions.GetAffixHeaderIssue(item.Parsed);
            var hasHeaderIssue = IsAffixHeaderIssue(headerIssue);
            if (hasHeaderIssue && !CanProceedWithoutExplicitAffixHeaders(step.Operation, item, changed))
                return new(item, changed, TransitionFailure: check with
                {
                    Reason = headerIssue,
                    ExpectedRarity = check.ExpectedRarity == ItemRarity.Unknown ? item.State.Rarity : check.ExpectedRarity,
                });
            return changed && !check.Accepted
                ? new(item, true, $"状态转换不符合 {step.Operation}（{check.Reason}）", TransitionFailure: check)
                : new(item, changed, ReasonCode: hasHeaderIssue ? headerIssue.ToString() : null);
        }
    }

    private static CraftRecheck ChooseRecheck(CraftRecheck first, CraftRecheck alternate)
    {
        if (alternate.Item is null) return first;
        if (first.Item is null || alternate.Valid && alternate.Changed) return alternate;
        // 完整同文也能否决无头候选的假变化。已经观察到的污染、错误稀有度等异常继续保留。
        if (alternate.Valid && alternate.Item.Parsed.HeaderLineCount > 0 &&
            (first.Valid || first.TransitionFailure is { } failure && IsAffixHeaderIssue(failure.Reason)))
            return alternate;
        return first.Valid && (!first.Changed || !alternate.Valid) ? alternate : first;
    }

    private InvalidOperationException CreateRecheckFailure(CraftItemSnapshot baseline, CraftStep step, CraftRecheck result)
    {
        if (result.Item is null)
            return new CraftRunException("复查时未读到新复制的物品信息。请核对录制位置，并检查复制快捷键是否冲突。");
        if (result.TransitionFailure is { } failure)
            return CreateTransitionFailure(baseline, step, failure, result.Item, isRecheck: true);
        // 复查本身已拒绝这份文本。变化后的稀有度提示使用该通货的转换期望。
        if (result is { Changed: true, ReasonCode: "RarityMismatch" } && step.Operation != CraftCurrencyOperation.AnyChange)
        {
            var check = CraftStateSync.CheckTransition(Request.Rules.Mode, step.Operation, baseline, result.Item, textChanged: true);
            return CreateTransitionFailure(baseline, step, check, result.Item, isRecheck: true);
        }
        return CreateRecoveryItemFailure(step, result.Item, result.ReasonCode, result.Issue);
    }

    private void RequireRecoveryForeground(CraftInputWindow window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_environment.IsTargetForeground(window))
            throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
        token.ThrowIfCancellationRequested();
    }

    private (string Code, string Message)? RecoveryItemIssue(CraftStep step, CraftItemSnapshot item, bool beforeClick)
    {
        if (Request.Rules.Mode == CraftMode.Map && GetMapReadError(item.Parsed) is { } mapError)
            return ("MapReadError", mapError);
        if (item.IsCorrupted) return ("Corrupted", "当前物品已污染");
        var validRarity = step.Currency switch
        {
            Currency.Chaos => item.State.Rarity == ItemRarity.Rare,
            Currency.Alteration => item.State.Rarity == ItemRarity.Magic,
            _ => true,
        };
        if (!validRarity) return ("RarityMismatch", $"当前物品稀有度不适用（{item.State.Rarity}）");
        return beforeClick && !CraftStateSync.CanApplyOperation(step.Operation, item.State)
            ? ("NotApplicable", $"稀有度或显式词缀数量不适用（{item.State.Rarity}/{item.State.ExplicitAffixCount}）") : null;
    }

    /// <summary>单通货启动的必要适用性检查：明确币种与物品稀有度/污染不符时零点击停止。</summary>
    private static string? StartupApplicabilityIssue(string currency, CraftItemSnapshot item)
    {
        if (item.IsCorrupted) return CorruptedItemMessage;
        var expected = currency switch
        {
            Currency.Alteration => ItemRarity.Magic,
            Currency.Chaos => ItemRarity.Rare,
            _ => ItemRarity.Unknown,
        };
        if (expected == ItemRarity.Unknown || item.State.Rarity == expected) return null;
        return DescribeCurrencyApplicability(currency, item.State.Rarity);
    }

    private static CraftRunException CreateRecoveryItemFailure(CraftStep step, CraftItemSnapshot item, string? reasonCode, string? reason)
        => new(reasonCode switch
        {
            "UnverifiedExclusions" => UnverifiedExclusionsMessage,
            "MapReadError" when reason is not null => reason,
            "Corrupted" => CorruptedItemMessage,
            _ => DescribeCurrencyApplicability(step.Currency!, item.State.Rarity),
        });

    private static string DescribeCurrencyApplicability(string currency, ItemRarity rarity)
    {
        var condition = currency switch
        {
            Currency.Alteration or Currency.Regal => "魔法物品",
            Currency.Chaos or Currency.Exalted => "稀有物品",
            Currency.Scouring => "魔法或稀有物品",
            Currency.Augmentation => "恰有 1 条显式词缀的魔法物品",
            Currency.Transmutation or Currency.Alchemy => "普通物品",
            _ => throw new InvalidOperationException($"无法识别通货适用条件：{currency}，rarity={rarity}"),
        };
        var actual = rarity == ItemRarity.Unknown ? "" : $"当前为{RarityLabel(rarity)}物品。";
        return $"{Currency.Label(currency)}仅适用于{condition}。{actual}";
    }

    private CraftRunException CreateRuntimeCopyFailure(string slot)
    {
        if (Request.Rules.Mode == CraftMode.Map)
            return new("物品读取失败。未读到新复制的地图文本，请核对地图坐标及复制快捷键。");
        var location = slot == CraftSlot.HarvestArea ? "工艺区域" : "物品位置";
        return new($"物品读取失败。请检查{location}及复制快捷键冲突。");
    }

    private InvalidOperationException CreateObservationFailure(CraftItemSnapshot baseline, CraftStep step, CraftObservation observation)
    {
        var window = observation.Window;
        if (window.Same + window.Different == 0)
            return CreateRuntimeCopyFailure(step.CopySlot);
        if (window.Same == 1 && window.Different == 0)
            return new CraftRunException("点击后只读到 1 份有效物品文本，内容与点击前相同，无法确认结果。请检查复制快捷键是否冲突。");
        if (Request.Rules.Mode == CraftMode.Map && observation.RejectedItem is { } map &&
            GetMapReadError(map.Parsed) is { } mapError)
            return new CraftRunException(mapError);
        if (observation.RejectedItem is { IsCorrupted: true })
            return new CraftRunException(CorruptedItemMessage);
        if (observation.TransitionFailure is { } failure)
            return CreateTransitionFailure(baseline, step, failure, observation.RejectedItem!);
        return new($"{step.Label}后未观察到预期物品变化（{observation.Reason}）");
    }

    private static bool IsAffixHeaderIssue(CraftTransitionReason reason)
        => reason is CraftTransitionReason.MissingAdvancedAffixHeaders or CraftTransitionReason.NoRecognizedExplicitAffixHeaders;

    private static bool CanProceedWithoutExplicitAffixHeaders(CraftCurrencyOperation operation, CraftItemSnapshot item, bool changed)
        => operation is CraftCurrencyOperation.Alteration or CraftCurrencyOperation.Transmutation ||
           (!changed && operation == CraftCurrencyOperation.Scouring &&
            item.State is { Rarity: ItemRarity.Magic, ExplicitAffixCount: 0 });

    private static string DescribeAffixHeaderIssue(CraftTransitionReason reason)
        => reason == CraftTransitionReason.MissingAdvancedAffixHeaders
            ? "复制文本里没有词缀标题"
            : "属性标题里认不出前缀或后缀";

    private InvalidOperationException CreateTransitionFailure(CraftItemSnapshot baseline, CraftStep step,
        CraftTransitionCheck check, CraftItemSnapshot observed, bool isRecheck = false)
    {
        var label = step.Currency is { } currency ? Currency.Label(currency) : step.Label;
        if (IsAffixHeaderIssue(check.Reason))
        {
            Measurement.RecordAffixFailure(check.Reason.ToString(), observed);
            _environment.Log($"[同步] {step.Label} 词缀标题校验失败: reasonCode={check.Reason}, recheck={isRecheck}, " +
                             $"rarity={baseline.State.Rarity}→{observed.State.Rarity}, expected={check.ExpectedRarity}, " +
                             $"clicks={Measurement.SentClicks}, headerLines={check.HeaderLineCount}, recognized={check.RecognizedExplicitHeaderCount}");
            var prefix = isRecheck ? "复查时" : $"{label}后";
            return new CraftRunException($"{prefix}，{DescribeAffixHeaderIssue(check.Reason)}。可能是客户端打了修改物品文本的补丁，请关闭补丁后重试。");
        }
        if (check.Reason == CraftTransitionReason.RarityMismatch)
            return new CraftRunException($"{label}后应读到{RarityLabel(check.ExpectedRarity)}物品，实际为{RarityLabel(check.ActualRarity)}。请核对物品与通货。");
        if (check.Reason == CraftTransitionReason.FracturedAffixMismatch)
            return new CraftRunException($"{label}后无法确认原有的破碎词缀。请核对装备位置和完整词缀文本。");
        if (check.Reason == CraftTransitionReason.AffixCountMismatch)
        {
            var expected = step.Operation switch
            {
                CraftCurrencyOperation.Augmentation => "从 1 条增至 2 条",
                CraftCurrencyOperation.Regal or CraftCurrencyOperation.Exalted => "增加 1 条",
                CraftCurrencyOperation.Scouring when check.ExpectedRarity == ItemRarity.Magic => "只保留原有的破碎词缀",
                CraftCurrencyOperation.Scouring => "为 0 条",
                CraftCurrencyOperation.Alchemy => "非 0 条",
                _ => null,
            };
            if (expected is not null)
                return new CraftRunException($"{label}前后识别到 {baseline.State.ExplicitAffixCount}/{observed.State.ExplicitAffixCount} 条显式词缀，预期{expected}。请核对物品与通货。");
        }
        return new InvalidOperationException($"{step.Label}状态转换失败：{check}，{baseline.State}→{observed.State}");
    }

    private static string RarityLabel(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Normal => "普通",
        ItemRarity.Magic => "魔法",
        ItemRarity.Rare => "稀有",
        ItemRarity.Unique => "传奇",
        ItemRarity.Currency => "通货",
        _ => "未知",
    };

    private (AffixCheckResult Result, int AffixCount) CheckItem(CraftItemSnapshot item, string? confirmedAlterationPhase = null)
    {
        var parsed = item.Parsed;
        var result = AffixEngine.CheckAffixes(parsed, Request.Rules);
        if (confirmedAlterationPhase is not null)
            CheckZeroAffixAlteration(item, result.HasExclude, confirmedAlterationPhase);
        if (result.HasAnyHit || result.HasExclude)
        {
            _environment.Log($"[词缀] rarity={parsed.Rarity}, affixes={parsed.ExplicitAffixCount}, " +
                     $"primary={result.PrimaryHits}[{string.Join(',', result.MatchedPrimaryRules)}], " +
                     $"secondary={result.SecondaryHits}[{string.Join(',', result.MatchedSecondaryRules)}], " +
                     $"exclude={result.HasExclude}[{string.Join(',', result.MatchedExcludeRules)}], " +
                     $"命中片段={MatchedLineDigest(result)}");
        }
        Measurement.CompleteMatching(item.Text, result);
        return (result, parsed.ExplicitAffixCount);
    }

    private void CheckZeroAffixAlteration(CraftItemSnapshot item, bool hasExclude, string phase)
    {
        var parsed = item.Parsed;
        if (parsed.ExplicitAffixCount > 0 || hasExclude)
        {
            _consecutiveZeroAffixAlterations = 0;
            return;
        }
        if (++_consecutiveZeroAffixAlterations < ZeroAffixAlterationLimit) return;

        Measurement.RecordAffixFailure("ConsecutiveZeroAffixAlterations", item, phase, _consecutiveZeroAffixAlterations);
        throw new CraftRunException(
            $"连续 {ZeroAffixAlterationLimit} 次改造后的文本有变化，但没认出词缀。可能是客户端打了修改物品文本的补丁，请关闭补丁后重试。");
    }

    private async Task<(CraftItemSnapshot Item, AffixCheckResult Result)> RollAlterationAsync(
        CraftItemSnapshot baseline, CraftStep step, CancellationToken token)
    {
        var item = await ExecuteStepWithRecoveryAsync(baseline, step, token);
        // 命中保护返回原基线，晚到的转换返回新快照。
        var (result, _) = CheckItem(item, ReferenceEquals(item, baseline) ? null : step.Label);
        MatchCount = result.TotalHits;
        return (item, result);
    }

    /// <summary>
    /// 命中的匹配片段，用来说明规则到底撞上了哪一句。高级描述的头会带出词缀名，
    /// 例如规则「独裁」命中 '{ 前缀属性 "独裁者的" ... }'，不打出来很难自己看明白。
    /// 注意显式词缀的匹配单元是「属性头 + 描述」的合并文本，这里输出的是该单元而不是严格的原行，
    /// 并且截断到 80 字符——只用于诊断，不能当成逐行定位的依据。
    /// </summary>
    private static string MatchedLineDigest(AffixCheckResult result)
    {
        var lines = result.MatchedPrimary
            .Concat(result.MatchedSecondary)
            .Concat(result.MatchedExclude)
            .Distinct(StringComparer.Ordinal)
            .Select(line => line.Length <= 80 ? line : line[..80] + "…")
            .ToArray();
        return lines.Length == 0 ? "(无)" : string.Join(" ‖ ", lines);
    }

    private CraftStep CurrencyStep(string currency, CraftCurrencyOperation operation, string? label = null,
        string? pairedWith = null, Func<CraftItemSnapshot, bool>? preserveMatch = null, Point? mapTarget = null)
    {
        var item = mapTarget ?? Request.Coordinates[CraftSlot.Item];
        var exactPosition = _batchInput is not null;
        var resident = pairedWith ?? currency;
        var currencyCoordinate = Request.Coordinates[resident];
        return new(label ?? Currency.Label(currency), currency, operation, CraftSlot.Item, item,
            pairedWith is null
                ? (window, token) => _environment.ShiftClickAsync((int)item.X, (int)item.Y, Timing.ItemMovementMs, token, window, exactPosition)
                : (window, token) => _environment.ShiftAltClickAsync((int)item.X, (int)item.Y, Timing.ItemMovementMs, token, window, exactPosition),
            async (window, token) =>
            {
                await SelectCurrencyAsync(resident, currencyCoordinate, token, window);
                await _environment.HoldShiftAsync(token, window);
            }, preserveMatch);
    }

    private async Task SendStepClickAsync(CraftStep step, CraftInputWindow window, CancellationToken token)
    {
        await AwaitForegroundAsync(token, window);
        var sentBefore = window.ClicksSent;
        Measurement.BeginClick(step.Label);
        try { await step.Click(window, token); }
        finally
        {
            if (window.ClicksSent > sentBefore)
            {
                UseCount++;
                Measurement.ClickSent(supplement: window.Recovery);
            }
        }
    }

    private bool MeetsFinalRules(CraftItemSnapshot item) => AffixEngine.CheckAffixes(item.Parsed, Request.Rules)
        .MeetsFinalRules(Request.Rules);

    private bool NeedsFullTextForExclusions(CraftItemSnapshot item, bool verifyingHit = false)
        => Request.Rules.Mode == CraftMode.Single && item.Parsed.RecognizedExplicitHeaderCount == 0 &&
           item.Parsed.Rarity is ItemRarity.Magic or ItemRarity.Rare &&
           Request.Rules.ExcludeAffixes.Any(rule => !string.IsNullOrWhiteSpace(rule.Text)) &&
           (verifyingHit || MeetsFinalRules(item));

    private bool MeetsRareFinalRules(CraftItemSnapshot item) => item.State.Rarity == ItemRarity.Rare && MeetsFinalRules(item);

    internal void ReportStatus(string text, bool force = false) => statusUpdated(this, WithBatchProgress(text), force);

    internal void OnSuccess(CancellationToken token) => completed(this, token);

    // 只共用点击与确认循环；选币和 Shift 会话仍由各模式负责。
    private async Task<CraftItemSnapshot> RunClicksUntilAsync(CraftStep step, CraftItemSnapshot item,
        Func<CraftItemSnapshot, bool> done, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            item = await ExecuteStepWithRecoveryAsync(item, step, token);
            if (done(item)) return item;
        }
    }

    // ── Mode 1：单通货（Python _mode1）──

    private async Task Mode1Async(CancellationToken token)
    {
        var currCoord = Request.Coordinates[Request.Rules.SingleCurrency];
        var itemCoord = Request.Coordinates[CraftSlot.Item];

        ReportStatus("启动单通货模式...", force: true);
        _environment.Log($"[引擎] Mode1: 开始, 通货={Request.Rules.SingleCurrency} ({currCoord.X},{currCoord.Y}), 物品 ({itemCoord.X},{itemCoord.Y})");

        await SelectCurrencyAsync(Request.Rules.SingleCurrency, currCoord, token);
        await _environment.HoldShiftAsync(token);
        _environment.Log("[引擎] Mode1: HoldShift 完成，复制启动基线（不判定命中）");

        // 启动时的装备可能已命中，但 Mode 1 的产品语义是 F5 后仍先使用一次通货。
        // 因此此处只建立点击前基线，不调用 CheckItem。
        var baseline = await CopyBaselineWithRetryAsync("Mode1", token);
        // 原版仅在启动物品是有效的破碎蓝装时为单通货改造启用专门的转换校验。
        var operation = Request.Rules.SingleCurrency == Currency.Alteration && baseline.Parsed.IsFractured &&
                        !baseline.IsCorrupted && baseline.State is { Rarity: ItemRarity.Magic, ExplicitAffixCount: 1 or 2 }
            ? CraftCurrencyOperation.Alteration : CraftCurrencyOperation.AnyChange;
        var step = CurrencyStep(Request.Rules.SingleCurrency, operation, preserveMatch: MeetsFinalRules);
        try
        {
            var startupIssue = StartupApplicabilityIssue(Request.Rules.SingleCurrency, baseline);
            if (startupIssue is not null)
            {
                _environment.Log($"[引擎] Mode1 初始预检: currency={Request.Rules.SingleCurrency}, " +
                                 $"rarity={baseline.State.Rarity}, corrupted={baseline.IsCorrupted}");
                throw new CraftRunException(startupIssue);
            }
            await RunClicksUntilAsync(step, baseline, text =>
            {
                // 与 Mode2/3 一致：破碎改造读不到显式词缀时按连续次数软停，避免静默烧光通货。
                var (result, _) = CheckItem(text,
                    operation == CraftCurrencyOperation.Alteration ? "Mode1改造" : null);
                MatchCount = result.TotalHits;
                var status = $"#{UseCount} 主:{result.PrimaryHits} 次:{result.SecondaryHits}";
                if (result.HasExclude) status += " [排除]";
                ReportStatus(status);

                return result.MeetsFinalRules(Request.Rules);
            }, token);
            OnSuccess(token);
        }
        finally
        {
            await ReleaseShiftQuietlyAsync(CancellationToken.None);
        }
    }

    // ── 庄园工艺：工艺按钮随机转换 + 复制判定（继承 Mode1 的先动手后判定）──

    private async Task HarvestAsync(CancellationToken token)
    {
        var bench = Request.Coordinates[CraftSlot.HarvestBench];
        var area = Request.Coordinates[CraftSlot.HarvestArea];
        var craft = new CraftStep("庄园工艺", null, CraftCurrencyOperation.AnyChange, CraftSlot.HarvestArea, area,
            (window, workToken) => ClickHarvestBenchAsync(bench, window, workToken), Reselect: null,
            PreserveMatch: MeetsFinalRules);

        ReportStatus("启动庄园工艺模式...", force: true);
        _environment.Log($"[引擎] 庄园工艺: 开始, 工艺按钮 ({bench.X},{bench.Y}), 工艺区域 ({area.X},{area.Y})");
        await HarvestLoop.RunAsync(Request.Rules,
            async (baseline, workToken) =>
            {
                if (baseline is not null)
                    return await ExecuteStepWithRecoveryAsync(baseline, craft, workToken);
                await SendStepClickAsync(craft, new CraftInputWindow(), workToken);
                var firstWaitMs = Timing.FirstWaitMs(Request.DelayMs);
                if (firstWaitMs > 0) await Task.Delay(firstWaitMs, workToken);
                return await CopyWithRetryAsync("庄园工艺", CraftSlot.HarvestArea, isBaseline: false, workToken);
            },
            item => CheckItem(item).Result,
            step =>
            {
                MatchCount = step.Result.TotalHits;
                var name = step.Item.Parsed.ItemName.Length > 0 ? step.Item.Parsed.ItemName : "(未识别名称)";
                var status = $"#{UseCount} {name} 主:{step.Result.PrimaryHits} 次:{step.Result.SecondaryHits}";
                if (step.Result.HasExclude) status += " [排除]";
                ReportStatus(status);
                _environment.Log($"[庄园工艺] #{UseCount} rarity={step.Item.Parsed.Rarity}, " +
                         $"name={name}, affixes={step.Item.Parsed.ExplicitAffixCount}");
            },
            token);

        OnSuccess(token);
    }

    private Task ClickHarvestBenchAsync(Point bench, CraftInputWindow window, CancellationToken token)
        => _environment.ClickAtExactAsync((int)bench.X, (int)bench.Y, Timing.ItemMovementMs, token, window);

    // ── Mode 2：改造+增幅（Python _mode2）──

    private async Task Mode2Async(CancellationToken token)
    {
        var altCoord = Request.Coordinates[Currency.Alteration];
        ReportStatus("启动改造+增幅模式...", force: true);

        // 启动状态只作为第一次改造的基线，不判定命中。
        var text = await CopyBaselineWithRetryAsync("Mode2", token);
        if (text.IsCorrupted)
            throw new CraftRunException(CorruptedItemMessage);

        var initialItem = text.Parsed;
        if (initialItem.Rarity != ItemRarity.Magic)
        {
            _environment.Log($"[引擎] Mode2 初始预检: rarity={initialItem.Rarity}");
            throw new CraftRunException("改造＋增幅仅适用于魔法物品。");
        }
        var alteration = CurrencyStep(Currency.Alteration, CraftCurrencyOperation.Alteration,
            preserveMatch: item => item.State.ExplicitAffixCount == 2 && MeetsFinalRules(item));
        var augmentation = CurrencyStep(Currency.Augmentation, CraftCurrencyOperation.Augmentation,
            pairedWith: Currency.Alteration, preserveMatch: MeetsFinalRules);

        await Mode2PairedCurrencyLoop.RunAlterationAugmentationAsync(Request.Rules,
            async workToken =>
            {
                await SelectCurrencyAsync(Currency.Alteration, altCoord, workToken);
                await _environment.HoldShiftAsync(workToken);
                _environment.Log("[引擎] Mode2: 常驻改造石并保持Shift，Alt临时使用增幅石");
            },
            FinishAlterationPhaseAsync,
            async workToken =>
            {
                (text, var result) = await RollAlterationAsync(text, alteration, workToken);
                return new Mode2AlterationStep(text, result);
            },
            async workToken =>
            {
                // 仍只在恰好一条词缀且有命中时增幅。左键/Alt释放后才复制。
                _consecutiveZeroAffixAlterations = 0;
                text = await ExecuteStepWithRecoveryAsync(text, augmentation, workToken);
                var (result, _) = CheckItem(text);
                MatchCount = result.TotalHits;
                return new Mode2AlterationStep(text, result);
            },
            step => ReportStatus(step.Result.HasExclude
                ? $"#{UseCount} 排除命中，继续改造..."
                : step.Item.Parsed.ExplicitAffixCount == 2 && step.Result.HasAnyHit
                    ? $"#{UseCount} 2条词缀不满足，继续改造..."
                    : $"#{UseCount} 改造中..."),
            () => ReportStatus($"#{UseCount} 增幅后不满足，继续改造..."), token);
        token.ThrowIfCancellationRequested();
        OnSuccess(token);
    }

    // ── Mode 2 子模式：重铸+点金（Python _mode2_scour_alch）──

    private async Task Mode2ScourAlchAsync(CancellationToken token)
    {
        var alchCoord = Request.Coordinates[Currency.Alchemy];
        ReportStatus("启动重铸+点金模式...", force: true);

        var text = await CopyBaselineWithRetryAsync("Mode2重铸点金", token);
        if (text.IsCorrupted)
            throw new CraftRunException(CorruptedItemMessage);

        var currentItem = text.Parsed;
        if (FlowPolicies.RarityPrep(currentItem.Rarity, ItemRarity.Normal, canUsePrep: true,
                next: FlowRoute.Next(Currency.Alchemy)) == FlowRoute.Stop)
        {
            _environment.Log($"[引擎] Mode2 重铸点金初始预检: rarity={currentItem.Rarity}");
            throw new CraftRunException(Mode2PairedCurrencyLoop.UnsupportedScourAlchemyRarity);
        }

        var scouring = CurrencyStep(Currency.Scouring, CraftCurrencyOperation.Scouring, pairedWith: Currency.Alchemy);
        var alchemy = CurrencyStep(Currency.Alchemy, CraftCurrencyOperation.Alchemy, preserveMatch: MeetsRareFinalRules);
        await Mode2PairedCurrencyLoop.RunScouringAlchemyAsync(currentItem.Rarity,
            async workToken =>
            {
                await SelectCurrencyAsync(Currency.Alchemy, alchCoord, workToken);
                await _environment.HoldShiftAsync(workToken);
                _environment.Log("[引擎] Mode2: 常驻点金石并保持Shift，Alt临时使用重铸石");
            },
            ReleaseShiftQuietlyAsync,
            async workToken =>
            {
                ReportStatus($"#{UseCount} 重铸后重新点金...");
                text = await ExecuteStepWithRecoveryAsync(text, scouring, workToken);
            },
            async workToken =>
            {
                text = await ExecuteStepWithRecoveryAsync(text, alchemy, workToken);
                var (result, _) = CheckItem(text);
                MatchCount = result.TotalHits;
                return new Mode2PairedCurrencyLoop.ScourAlchemyRoll(text, result.MeetsFinalRules(Request.Rules));
            },
            () => ReportStatus($"#{UseCount} 点金后不满足，重铸后继续..."), token);
        token.ThrowIfCancellationRequested();
        OnSuccess(token);
    }

    private async Task ReleaseShiftQuietlyAsync(CancellationToken token)
    {
        try { await _environment.ReleaseShiftAsync(token); } catch { }
    }

    private Task FinishAlterationPhaseAsync(CancellationToken token)
    {
        _consecutiveZeroAffixAlterations = 0;
        return ReleaseShiftQuietlyAsync(token);
    }

    // 一次性通货共用选择、按住 Shift、点击、确认与释放。需要判定词缀时在释放前完成判定。
    private async Task<CraftItemSnapshot> UseMode3CurrencyOnceAsync(string currency, CraftCurrencyOperation operation,
        CraftItemSnapshot baseline, CancellationToken token, Action<CraftItemSnapshot>? onConfirmed = null, string? label = null)
    {
        await SelectCurrencyAsync(currency, Request.Coordinates[currency], token);
        await _environment.HoldShiftAsync(token);
        try
        {
            var step = CurrencyStep(currency, operation, label, preserveMatch: operation is CraftCurrencyOperation.Regal
                or CraftCurrencyOperation.Exalted ? MeetsRareFinalRules : null);
            var item = await ExecuteStepWithRecoveryAsync(baseline, step, token);
            onConfirmed?.Invoke(item);
            return item;
        }
        finally { await ReleaseShiftQuietlyAsync(CancellationToken.None); }
    }

    // 地图只增加当前通货许可检查；点击、复制、重选和补点仍由既有执行层负责。
    private Task<CraftItemSnapshot> ClickMapStepAsync(CraftStep step, CraftItemSnapshot item, CancellationToken token)
    {
        RequireMapCurrency(item, step.Currency!);
        return ExecuteStepWithRecoveryAsync(item, step, token);
    }

    private static void RequireMapCurrency(CraftItemSnapshot item, string currency)
    {
        if (!CanUseMapCurrency(item, currency))
            throw new CraftRunException($"该地图无法使用{Currency.Label(currency)}修改，请核对地图限制或切换策略。", itemIncompatible: true);
    }

    private static bool CanUseMapCurrency(CraftItemSnapshot item, string currency)
        => item.Parsed.AllowedCurrencies is null || item.Parsed.AllowedCurrencies.Contains(currency);

    private static string? GetMapReadError(ItemParseResult parsed)
    {
        if (!parsed.IsMap)
            return parsed.ItemClass.Length == 0
                ? "读到了物品文本，但无法识别地图类别。请在地图上复制高级物品信息，并检查客户端文本补丁。"
                : $"读到的物品类别为「{parsed.ItemClass}」。请放入地图并核对录制坐标。";
        if (parsed.IsCorrupted) return "地图已腐化，无法修改";
        if (parsed.IsUnidentified) return "请先鉴定地图";
        if (parsed.Rarity == ItemRarity.Unknown)
            return "已读取地图，但无法识别地图稀有度。洗地图仅适用于普通及稀有地图，请重新复制地图的高级物品信息。";
        if (parsed.Rarity is not (ItemRarity.Normal or ItemRarity.Rare))
            return "洗地图仅适用于普通及稀有地图，请先核对地图稀有度。";
        if (parsed.UnreadableMapProperty is { } property)
            return $"已读取地图，但无法识别「{property}」的数值。请检查客户端文本补丁，重新复制地图信息。";
        if (parsed.AllowedCurrencies is { Count: 0 })
            return "已读取地图，但无法确认可用通货。请重新复制完整地图信息，并核对地图的通货限制。";
        if (parsed.Rarity == ItemRarity.Rare && parsed.ExplicitAffixCount == 0)
            return "已读取稀有地图，但无法识别显式词缀。请手动复制高级物品信息，并核对复制快捷键和客户端文本补丁。";
        return null;
    }

    // ── Mode 5：洗地图；达标后补满，任何一次崇高破坏目标都按原策略回滚。──
    private string MapStrategyLabel => Request.Rules.Map.Strategy == MapStrategy.AlchScourExalt
        ? "点金+重铸+崇高" : "混沌+崇高";

    private async Task MapAsync(CancellationToken token)
    {
        ReportStatus($"启动洗地图模式（{MapStrategyLabel}），正在检查地图…", force: true);
        var item = await CopyBaselineWithRetryAsync("洗地图", token);
        await WashMapAsync(item, Request.Coordinates[CraftSlot.Item], token);
        OnSuccess(token);
    }

    private async Task WashMapAsync(CraftItemSnapshot item, Point target, CancellationToken token)
    {
        var strategy = Request.Rules.Map.Strategy;
        var strategyLabel = MapStrategyLabel;
        var goal = Request.Rules.ActiveGoal ?? Request.Rules.CreateGoal();
        var lastGoalLogTime = DateTime.MinValue;
        var parsed = item.Parsed;
        if (GetMapReadError(parsed) is { } mapError) throw new CraftRunException(mapError, itemIncompatible: true);
        if ((strategy == MapStrategy.AlchScourExalt || parsed.Rarity == ItemRarity.Normal) &&
            !CanUseMapCurrency(item, Currency.Alchemy))
            throw new CraftRunException("该地图只能使用混沌石修改，请切换策略", itemIncompatible: true);

        if (strategy == MapStrategy.ChaosExalt && parsed.Rarity == ItemRarity.Normal)
        {
            RequireMapCurrency(item, Currency.Alchemy);
            await SelectCurrencyAsync(Currency.Alchemy, Request.Coordinates[Currency.Alchemy], token);
            await _environment.HoldShiftAsync(token, _batchInput);
            try
            {
                var baseline = item;
                var alchemy = CurrencyStep(Currency.Alchemy, CraftCurrencyOperation.Alchemy,
                    preserveMatch: current => goal.Meets(current.Parsed).Matched, mapTarget: target);
                item = await RunClicksUntilAsync(alchemy, item, current =>
                {
                    // 执行层保护已有命中时返回原快照，沿用原来只点一次的出口。
                    if (current.Parsed.Rarity == ItemRarity.Rare || ReferenceEquals(current, baseline)) return true;
                    RequireMapCurrency(current, Currency.Alchemy);
                    return false;
                }, token);
            }
            finally { await ReleaseShiftQuietlyAsync(CancellationToken.None); }
        }

        // 白图仍先点金一次，不能因启动属性已经达标而跳过。
        var matched = (strategy == MapStrategy.ChaosExalt || item.Parsed.Rarity != ItemRarity.Normal) && CheckGoal(item).Matched;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!matched)
            {
                if (item.Parsed.Rarity != ItemRarity.Normal) ContinueRolling();
                item = strategy == MapStrategy.AlchScourExalt
                    ? await RunMapAlchScourAsync(item, goal, token)
                    : await RunMapChaosAsync(item, goal, token);
            }

            if (!Request.UseExalt || !CanUseMapCurrency(item, Currency.Exalted)) return;

            item = await RunMapExaltFillAsync(item, goal, token);
            if (goal.Meets(item.Parsed).Matched) return;
            matched = false;
        }

        void ContinueRolling() => ReportStatus($"#{UseCount} 地图未满足目标，按{strategyLabel}继续…");

        async Task<CraftItemSnapshot> RunMapAlchScourAsync(CraftItemSnapshot current, CraftGoal targetGoal,
            CancellationToken workToken)
        {
            // 回滚先检查实际要用的重铸；禁止时沿用原提示，也不多开点金会话。
            if (current.Parsed.Rarity != ItemRarity.Normal) RequireMapCurrency(current, Currency.Scouring);
            var scouring = CurrencyStep(Currency.Scouring, CraftCurrencyOperation.Scouring, pairedWith: Currency.Alchemy,
                preserveMatch: next => targetGoal.Meets(next.Parsed).Matched, mapTarget: target);
            var alchemy = CurrencyStep(Currency.Alchemy, CraftCurrencyOperation.Alchemy,
                preserveMatch: next => targetGoal.Meets(next.Parsed).Matched, mapTarget: target);
            return await Mode2PairedCurrencyLoop.RunScouringAlchemyAsync(current.Parsed.Rarity,
                async sessionToken =>
                {
                    RequireMapCurrency(current, Currency.Alchemy);
                    await SelectCurrencyAsync(Currency.Alchemy, Request.Coordinates[Currency.Alchemy], sessionToken);
                    await _environment.HoldShiftAsync(sessionToken, _batchInput);
                },
                ReleaseShiftQuietlyAsync,
                async sessionToken => current = await ClickMapStepAsync(scouring, current, sessionToken),
                async sessionToken =>
                {
                    current = await ClickMapStepAsync(alchemy, current, sessionToken);
                    // 地图只用地图目标判定；状态、诊断和终检来自同一次匹配，不再借用装备结果。
                    return new Mode2PairedCurrencyLoop.ScourAlchemyRoll(current, CheckGoal(current).Matched);
                },
                ContinueRolling, workToken);
        }

        async Task<CraftItemSnapshot> RunMapChaosAsync(CraftItemSnapshot current, CraftGoal targetGoal,
            CancellationToken workToken)
        {
            RequireMapCurrency(current, Currency.Chaos);
            await SelectCurrencyAsync(Currency.Chaos, Request.Coordinates[Currency.Chaos], workToken);
            await _environment.HoldShiftAsync(workToken, _batchInput);
            try
            {
                var chaos = CurrencyStep(Currency.Chaos, CraftCurrencyOperation.AnyChange,
                    preserveMatch: next => targetGoal.Meets(next.Parsed).Matched, mapTarget: target);
                return await RunClicksUntilAsync(chaos, current, next =>
                {
                    if (CheckGoal(next).Matched) return true;
                    ContinueRolling();
                    // 未达标才会继续点击；在下一轮之前检查本次结果的新通货限制。
                    RequireMapCurrency(next, Currency.Chaos);
                    return false;
                }, workToken);
            }
            finally { await ReleaseShiftQuietlyAsync(CancellationToken.None); }
        }

        async Task<CraftItemSnapshot> RunMapExaltFillAsync(CraftItemSnapshot current, CraftGoal targetGoal,
            CancellationToken workToken)
        {
            if (current.Parsed.PrefixCount >= 3 && current.Parsed.SuffixCount >= 3) return current;
            await SelectCurrencyAsync(Currency.Exalted, Request.Coordinates[Currency.Exalted], workToken);
            await _environment.HoldShiftAsync(workToken, _batchInput);
            try
            {
                var exalt = CurrencyStep(Currency.Exalted, CraftCurrencyOperation.Exalted,
                    preserveMatch: next => targetGoal.Meets(next.Parsed).Matched, mapTarget: target);
                while ((current.Parsed.PrefixCount < 3 || current.Parsed.SuffixCount < 3) &&
                       CanUseMapCurrency(current, Currency.Exalted))
                {
                    var next = await ClickMapStepAsync(exalt, current, workToken);
                    if (ReferenceEquals(next, current))
                        throw new CraftRunException("崇高后未观察到新增词缀，已停止继续添加。");
                    current = next;
                    if (!CheckGoal(current, forceLog: true).Matched) break;
                }
            }
            catch (Exception error) when (error is CraftRunException or InputSimulationException)
            {
                _environment.Log($"[洗地图] 崇高停止: {error}");
                throw new CraftRunException($"{error.Message} 当前地图状态仍可手动取用。");
            }
            finally { await ReleaseShiftQuietlyAsync(CancellationToken.None); }
            return current;
        }

        GoalMatch CheckGoal(CraftItemSnapshot current, bool forceLog = false)
        {
            var facts = current.Parsed;
            var match = goal.Meets(facts);
            var representative = match.HasExclude ? match.Exclusions :
                (match.Groups.FirstOrDefault(group => group.Matched) ?? match.Groups.First()).Affixes;
            MatchCount = representative.TotalHits;
            Measurement.CompleteMatching(current.Text, representative);
            var matchedGroups = string.Join(',', match.MatchedGroupIndices.Select(index => index + 1));
            ReportStatus($"#{UseCount} {strategyLabel} {RarityLabel(facts.Rarity)} {facts.ExplicitAffixCount}条 " +
                         $"前:{facts.PrefixCount} 后:{facts.SuffixCount} 目标组:{(match.HasExclude ? "排除命中" : match.Matched ? matchedGroups : "未命中")}");
            var now = DateTime.UtcNow;
            // 连续未达标最多每5秒记一份摘要；命中和崇高后的判定保留完整证据。
            if (forceLog || match.Matched || now - lastGoalLogTime >= TimeSpan.FromSeconds(5))
            {
                lastGoalLogTime = now;
                var gaps = string.Join("; ", match.Groups.Select(group =>
                    $"组{group.GroupIndex + 1}:主缺{group.MissingPrimaryHits}/次缺{group.MissingSecondaryHits}/属性缺[{string.Join(',', group.MissingProperties)}]"));
                var actual = string.Join(',', facts.Properties.Keys.Concat(goal.Groups.SelectMany(group => group.Properties)
                    .Select(property => property.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Select(key => $"{key}={(facts.Properties.TryGetValue(key, out var value) ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "缺失")}"));
                _environment.Log($"[洗地图] 策略={strategyLabel}, rarity={facts.Rarity}, affixes={facts.ExplicitAffixCount}, " +
                                 $"prefix={facts.PrefixCount}, suffix={facts.SuffixCount}, 命中组=[{matchedGroups}], " +
                                 $"排除=[{string.Join(',', match.Exclusions.MatchedExcludeRules)}], 缺口=[{gaps}], 属性=[{actual}]");
            }
            return match;
        }
    }

    private async Task<(CraftItemSnapshot Item, FlowRoute Decision)> RollMode3AlterationsAsync(
        CraftItemSnapshot item, int threshold, CancellationToken token)
    {
        await SelectCurrencyAsync(Currency.Alteration, Request.Coordinates[Currency.Alteration], token);
        await _environment.HoldShiftAsync(token);
        try
        {
            var step = CurrencyStep(Currency.Alteration, CraftCurrencyOperation.Alteration);
            while (true)
            {
                (item, var result) = await RollAlterationAsync(item, step, token);
                var affixCount = item.Parsed.ExplicitAffixCount;
                var hits = result.TotalHits;
                if (CraftDecisions.ShouldCaptureMode3Miss(affixCount, hits, threshold, result.HasExclude))
                {
                    recordMode3Miss(new Mode3DiagnosticSample(DateTimeOffset.Now, item.Text, Request.Rules,
                        result, affixCount, threshold, Request.Id, UseCount));
                }

                var decision = CraftDecisions.AfterAlteration(affixCount, hits, threshold, result.HasExclude);
                if (decision != FlowRoute.Repeat) return (item, decision);
                ReportStatus(result.HasExclude ? $"#{UseCount} 排除命中，继续改造..." : affixCount >= 2
                    ? $"#{UseCount} 2词缀命中{hits}不足{threshold}，继续改造..."
                    : $"#{UseCount} 改造中...");
            }
        }
        finally { await FinishAlterationPhaseAsync(CancellationToken.None); }
    }

    private async Task Mode3Async(CancellationToken token)
    {
        ReportStatus("启动改造+增幅+富豪模式...", force: true);
        var threshold = Math.Max(0, Request.Rules.PrimaryHitCount + Request.Rules.SecondaryHitCount - 1);

        ReportStatus("正在检查启动装备…", force: true);
        var item = await CopyBaselineWithRetryAsync("Mode3", token);
        if (item.IsCorrupted)
            throw new CraftRunException(CorruptedItemMessage);

        var initialItem = item.Parsed;
        var startDecision = CraftDecisions.BeforeMode3(initialItem.Rarity);
        if (startDecision == FlowRoute.Stop)
            throw new CraftRunException("改造＋增幅＋富豪仅适用于普通、魔法及稀有物品。");

        if (initialItem.IsFractured)
        {
            if (CraftDecisions.GetMode3FracturedItemIssue(initialItem, Request.Rules.ExcludeAffixes) is { } issue)
                throw new CraftRunException(issue);
        }
        else if (!CraftEngine.HasCoordinate(Request.Coordinates, Currency.Transmutation))
            throw new CraftRunException("请先在洗词缀页录制「蜕变石」的坐标。");

        var needsScouring = initialItem.IsFractured
            ? initialItem.Rarity == ItemRarity.Rare : startDecision == FlowRoute.Next(Currency.Scouring);
        _environment.Log($"[引擎] Mode3 初始预检: rarity={initialItem.Rarity}, fractured={initialItem.IsFractured}, " +
                         $"scouring={needsScouring}, affixes={initialItem.ExplicitAffixCount}");
        if (needsScouring)
        {
            ReportStatus(initialItem.IsFractured ? "当前为稀有破碎装备，先重铸为魔法物品..."
                : "当前为魔法/稀有物品，先重铸为普通物品...", force: true);
            item = await UseMode3CurrencyOnceAsync(Currency.Scouring, CraftCurrencyOperation.Scouring, item, token,
                label: "重铸石（启动预处理）");
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            await AwaitForegroundAsync(token);
            var stage = "魔法阶段";
            if (item.Parsed.Rarity == ItemRarity.Normal)
            {
                item = await UseMode3CurrencyOnceAsync(Currency.Transmutation, CraftCurrencyOperation.Transmutation, item, token);
                stage = "蜕变后";
            }

            // 先判定现有蓝装或蜕变结果，再决定改造、增幅或富豪。
            var (magic, affixCount) = CheckItem(item);
            if (affixCount > 2)
                throw new CraftRunException($"{stage}识别到 {affixCount} 条显式词缀，超出本玩法支持的 2 条。请悬停物品按 Ctrl+C 反馈完整文本。");
            MatchCount = magic.TotalHits;
            var decision = CraftDecisions.AfterAlteration(affixCount, MatchCount, threshold, magic.HasExclude);
            _environment.Log($"[引擎] Mode3 {stage}判定: affixes={affixCount}, hits={MatchCount}, " +
                             $"exclude={magic.HasExclude}, threshold={threshold}, decision={decision}");
            ReportStatus(decision switch
            {
                var nextRoute when nextRoute == FlowRoute.Next(Currency.Regal) => $"#{UseCount} {stage}命中{MatchCount}，进入富豪...",
                var nextRoute when nextRoute == FlowRoute.Next(Currency.Augmentation) => $"#{UseCount} {stage}单词缀命中，进入增幅...",
                _ when affixCount == 0 => $"#{UseCount} {stage}识别到 0 条显式词缀，开始改造...",
                _ when magic.HasExclude => $"#{UseCount} {stage}命中排除，进入改造...",
                _ => $"#{UseCount} {stage}未达阈值，进入改造...",
            }, force: true);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                await AwaitForegroundAsync(token);
                if (decision == FlowRoute.Repeat || decision == FlowRoute.Next(Currency.Alteration))
                    (item, decision) = await RollMode3AlterationsAsync(item, threshold, token);
                if (decision == FlowRoute.Next(Currency.Regal)) break;

                item = await UseMode3CurrencyOnceAsync(Currency.Augmentation, CraftCurrencyOperation.Augmentation, item, token,
                    augmented =>
                    {
                        var (result, _) = CheckItem(augmented);
                        MatchCount = result.TotalHits;
                        decision = CraftDecisions.AfterAugmentation(MatchCount, threshold, result.HasExclude);
                        if (decision != FlowRoute.Next(Currency.Regal))
                            ReportStatus(result.HasExclude
                                ? $"#{UseCount} 增幅后排除命中，继续改造..."
                                : $"#{UseCount} 增幅后命中{MatchCount}不足{threshold}，继续改造...");
                    });
                if (decision == FlowRoute.Next(Currency.Regal)) break;
            }

            var route = FlowRoute.Next(Currency.Regal);
            item = await UseMode3CurrencyOnceAsync(Currency.Regal, CraftCurrencyOperation.Regal, item, token,
                confirmed => CheckFinal(confirmed, Request.UseExalt
                    ? FlowRoute.Next(Currency.Exalted) : FlowRoute.Next(Currency.Scouring)));
            if (route == FlowRoute.Complete) return;
            if (route == FlowRoute.Next(Currency.Exalted))
            {
                item = await UseMode3CurrencyOnceAsync(Currency.Exalted, CraftCurrencyOperation.Exalted, item, token,
                    confirmed => CheckFinal(confirmed, FlowRoute.Next(Currency.Scouring)));
                if (route == FlowRoute.Complete) return;
            }

            ReportStatus("词缀未满足规则，重铸后继续…");
            item = await UseMode3CurrencyOnceAsync(Currency.Scouring, CraftCurrencyOperation.Scouring, item, token);

            void CheckFinal(CraftItemSnapshot confirmed, FlowRoute onFail)
            {
                var (result, _) = CheckItem(confirmed);
                MatchCount = result.TotalHits;
                route = result.MeetsFinalRules(Request.Rules) ? FlowRoute.Complete : onFail;
                if (route == FlowRoute.Complete) OnSuccess(token);
            }
        }
    }
}
