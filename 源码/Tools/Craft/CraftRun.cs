using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using ShiKe.Services;

namespace ShiKe.Tools.Craft;

internal sealed record CraftRunRequest(int Id, CraftRules Rules, IReadOnlyDictionary<string, Point> Coordinates,
    int DelayMs, bool SoundEnabled, bool PopupEnabled, string SelectedSound, int ExhaustionThreshold,
    bool Mode2ScourAlch, bool UseExalt, ParsedHotkey? StopKey,
    CancellationToken EmergencyToken, CancellationTokenSource Cancellation);

/// <summary>一次洗装的配置快照、同步状态和各模式执行。由引擎串行认领和收尾。</summary>
internal sealed class CraftRun(ICraftEnvironment environment, CraftRunRequest request,
    Action<CraftRun, string, bool> statusUpdated, Action<CraftRun, CancellationToken> completed,
    Action<Mode3DiagnosticSample> recordMode3Miss)
{
    private const int ZeroAffixAlterationLimit = 3;
    private static readonly CraftTimingProfile Timing = CraftTimingProfile.Default;
    private readonly ICraftEnvironment _environment = environment;
    private readonly CraftCopyPreference? _copyPreference = request.Rules.Mode is
        CraftMode.Single or CraftMode.AltAug or CraftMode.AltAugRegal ? new CraftCopyPreference() : null;
    private string? _activeCurrency;
    private Point _activeCurrencyCoordinate;
    private int _consecutiveZeroAffixAlterations;

    private sealed record CraftStep(string Label, string? Currency, CraftCurrencyOperation Operation, string CopySlot,
        Func<CraftInputWindow, CancellationToken, Task> Click,
        Func<CraftInputWindow, CancellationToken, Task>? Reselect,
        Func<CraftItemSnapshot, bool>? PreserveMatch = null);

    private readonly record struct CraftRecheck(CraftItemSnapshot? Item, bool Changed, string? Issue = null,
        string? ReasonCode = null, CraftTransitionCheck? AffixEvidence = null)
    {
        internal bool Valid => Item is not null && Issue is null && AffixEvidence is null;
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
            _ => Task.CompletedTask,
        };
    }

    // ── 低层操作（对齐 auto_operator.py）──

    private async Task AwaitForegroundAsync(CancellationToken token, CraftInputWindow? window = null)
    {
        token.ThrowIfCancellationRequested();
        if (_environment.IsTargetForeground(window)) return;
        if (window is { Recovery: true }) throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
        ReportStatus($"⏳ 等待切换至游戏窗口（{_environment.TargetProcess}）...");
        Measurement.PauseForeground();
        ForegroundWaitResult wait;
        try { wait = await _environment.WaitForTargetForegroundAsync(token, window); }
        finally { Measurement.ResumeForeground(); }
        if (!wait.ShiftWasHeld) return;

        if (_activeCurrency is null)
            throw new InputSimulationException("返回游戏后无法确定当前通货，已停止以避免空点");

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
    private async IAsyncEnumerable<(string? Text, bool AlternatePending)> CopyAttemptsAsync(string slot,
        Stopwatch stopwatch, int timeoutMs, int firstWaitMs, bool isBaseline, [EnumeratorCancellation] CancellationToken token,
        CraftInputWindow? window = null, Func<bool>? requireSequence = null)
    {
        _copyPreference?.BeginItemRead();
        if (firstWaitMs > 0) await Task.Delay(firstWaitMs, token);
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var text = await TryCopyClipboardOnceAsync(slot, isBaseline, token, window, requireSequence?.Invoke() == true);
            yield return (text, _copyPreference?.IsTryingAlternate(_environment.IsShiftHeld, isBaseline) == true);
            if (stopwatch.ElapsedMilliseconds >= timeoutMs) yield break;
            await Task.Delay(CraftStateSync.RetryBackoffMs, token);
        }
    }

    private async Task<string?> TryCopyClipboardOnceAsync(string slot, bool isBaseline, CancellationToken token,
        CraftInputWindow? window, bool requireSequence)
    {
        await AwaitForegroundAsync(token, window);
        Measurement.CopyAttempt();
        var item = Request.Coordinates[slot];
        await _environment.MoveToAsync((int)item.X, (int)item.Y, Timing.ItemMovementMs, token, window);
        if (!_environment.TryClearClipboard(token))
        {
            Measurement.EmptyCopy();
            return null;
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
            return null;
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
                return text;
            }
            await Task.Delay(Timing.ClipboardPollMs, token);
        }

        copyPreference?.RecordAttempt(receivedFreshItem: false, shiftHeld, isBaseline);
        var sequenceInfo = !checkSequence
            ? "" : $", seqBefore={sequenceBeforeCopy}, seqNow={_environment.ReadClipboardSequenceNumber()}";
        _environment.Log($"[剪贴板] 本次复制未收到物品文本: {stopwatch.ElapsedMilliseconds}ms, shortcut={shortcut}{sequenceInfo}");
        Measurement.EmptyCopy();
        return null;
    }

    private Task<CraftItemSnapshot> CopyBaselineWithRetryAsync(string context, CancellationToken token)
        => CopyWithRetryAsync(context, CraftSlot.Item, isBaseline: true, token);

    private CraftItemSnapshot CreateItemSnapshot(string text)
        => new(text, includeFracturedAffixes: Request.Rules.Mode switch
        {
            CraftMode.Single => Request.Rules.SingleCurrency == Currency.Alteration,
            CraftMode.AltAug => !Request.Mode2ScourAlch,
            _ => false,
        });

    // 备用组合仍读不到高级头时，保留已收到的原文供各模式检查基线。
    private async Task<CraftItemSnapshot> CopyWithRetryAsync(string context, string slot, bool isBaseline, CancellationToken token)
    {
        var timeoutMs = CraftStateSync.CalculateChangeTimeoutMs(Request.DelayMs);
        var stopwatch = Stopwatch.StartNew();
        var attempts = 0;
        string? captured = null;
        await foreach (var (text, alternatePending) in CopyAttemptsAsync(slot, stopwatch, timeoutMs, firstWaitMs: 0,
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
                    throw new InvalidOperationException($"{context}读到已污染物品，已停止");
                }
                Measurement.RecordObservedItem(captured);
            }
            return snapshot;
        }

        _environment.Log($"[同步] {context} {(isBaseline ? "启动基线复制超时" : "复制超时")}: " +
                         $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}");
        if (!isBaseline) Measurement.SyncFailed();
        var location = slot == CraftSlot.HarvestArea ? "工艺区域" : "装备上";
        throw new InvalidOperationException(isBaseline
            ? $"启动时连续复制物品信息失败（{timeoutMs}ms）；已安全停止，请确认鼠标位于装备上；若游戏以管理员身份运行，拾刻也需以管理员身份启动"
            : $"{context}连续复制物品信息失败（{timeoutMs}ms）；已安全停止，请确认鼠标位于{location}");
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
        CraftTransitionCheck? affixEvidence = null;
        CraftItemSnapshot? rejectedItem = null;
        CraftItemSnapshot? acceptedWithoutHeaders = null;
        var stopForAffixIssue = false;
        var stopTrigger = CraftWindowStopTrigger.ObservationBudget;
        var sequenceRequired = false;
        Func<bool>? requireSequence = step.CopySlot == CraftSlot.HarvestArea ? () => sequenceRequired : null;

        try
        {
            await foreach (var (candidate, alternatePending) in CopyAttemptsAsync(step.CopySlot, stopwatch, timeoutMs,
                               Timing.FirstWaitMs(Request.DelayMs), isBaseline: false, token, window, requireSequence))
            {
                token.ThrowIfCancellationRequested();
                attempts++;
                if (candidate is null)
                {
                    emptyCopies++;
                }
                else
                {
                    var changed = baseline.HasChangedTo(candidate);
                    if (!changed && requireSequence is not null && !sequenceRequired)
                    {
                        // 庄园常规路径沿用 Ctrl+C。首份同文只是迹象，后续必须验证写入序号。
                        sequenceRequired = true;
                        continue;
                    }
                    var observed = changed ? CreateItemSnapshot(candidate) : baseline;
                    var after = observed.State;
                    var check = CraftStateSync.CheckTransition(step.Operation, before, after, changed, observed.Parsed);
                    var badHeader = IsAffixHeaderIssue(check.Reason);
                    var corrupted = changed && observed.IsCorrupted;
                    if (check.Accepted && !corrupted &&
                        (!badHeader || CanProceedWithoutExplicitAffixHeaders(step.Operation, observed, changed)))
                    {
                        if (badHeader)
                            _environment.Log($"[同步] {step.Label}收到符合转换的文本，词缀头证据={check.Reason}");
                        if (!alternatePending) return Confirm(observed);
                        acceptedWithoutHeaders = observed;
                        continue;
                    }

                    if (changed) differentRejectedCopies++;
                    else sameCopies++;
                    Measurement.RejectCopy(unchanged: !changed);
                    if (corrupted)
                    {
                        rejectedItem = observed;
                        affixEvidence = null;
                        lastReason = "读到已污染物品";
                        stopTrigger = CraftWindowStopTrigger.IncompatibleItem;
                        acceptedWithoutHeaders = null;
                        break;
                    }
                    if (badHeader)
                    {
                        if (affixEvidence is null) rejectedItem = observed;
                        affixEvidence ??= check;
                        lastReason = DescribeAffixHeaderIssue(check.Reason);
                        stopForAffixIssue |= check.Accepted;
                    }
                    else if (changed && rejectedItem is null)
                    {
                        rejectedItem = observed;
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
                if (acceptedWithoutHeaders is not null) return Confirm(acceptedWithoutHeaders);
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

            if (acceptedWithoutHeaders is not null) return Confirm(acceptedWithoutHeaders);
            token.ThrowIfCancellationRequested();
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
            return new(CraftObservationOutcome.Failed, null, GetWindow(interrupted), error.Message, rejectedItem, affixEvidence);
        }
        Measurement.SyncFailed();
        var elapsedMs = stopwatch.ElapsedMilliseconds;
        _environment.Log($"[同步] {step.Label} 状态转换确认失败: total={elapsedMs}ms, attempts={attempts}, " +
                         $"same={sameCopies}, different={differentRejectedCopies}, empty={emptyCopies}, " +
                         $"reason={affixEvidence?.Reason.ToString() ?? lastReason}, stop={stopTrigger}");
        var outcome = sameCopies >= CraftStateSync.RequiredSameCopies && differentRejectedCopies == 0
            ? CraftObservationOutcome.Unchanged : CraftObservationOutcome.Failed;
        return new(outcome, null, GetWindow(stopTrigger), lastReason, rejectedItem, affixEvidence);

        CraftObservationWindow GetWindow(CraftWindowStopTrigger trigger) => new(attempts, sameCopies, emptyCopies,
            differentRejectedCopies, trigger, stopwatch.ElapsedMilliseconds, timeoutMs, rejectionLimit);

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
        var window = new CraftInputWindow();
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
                    if (observation.Window.StopTrigger is CraftWindowStopTrigger.ForegroundLost or CraftWindowStopTrigger.InputFailed)
                        throw new InputSimulationException(observation.Reason!);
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
                    var message = step.Operation == CraftCurrencyOperation.Exalted
                        ? $"崇高连续 {unchangedWindows} 次点击均未观察到变化，当前识别到 {baseline.State.ExplicitAffixCount} 条显式词缀；" +
                          "请核对底材是否已满、通货及装备位置"
                        : $"{step.Label}连续 {unchangedWindows} 次点击均未观察到物品变化，已停止。请核对当前物品和操作位置。";
                    throw new InvalidOperationException(message);
                }

                if (RecoveryItemIssue(step, baseline, beforeClick: true) is { } issue)
                {
                    segmentStop = CraftStallStopTrigger.RecheckFailed;
                    throw new InvalidOperationException($"{step.Label}无法复核当前物品（{issue.Message}），已停止");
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
                    step.Currency, step.Label, step.Operation, step.CopySlot, window, baseline,
                    evidence.Observation.Window, segmentStop, UseCount, evidence.Observation.Reason!, CreateItemSnapshot, token);
                Measurement.ExcludeDiagnosticTime(Stopwatch.GetElapsedTime(diagnosticStarted).TotalMilliseconds);
            }
            token.ThrowIfCancellationRequested();
            if (foregroundLost && window.Recovery)
                throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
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
            var first = Check(await TryCopyClipboardOnceAsync(step.CopySlot, isBaseline: false, token, window, requireSequence: true));
            result = first;
            if (_copyPreference?.IsTryingAlternate(_environment.IsShiftHeld) == true)
            {
                await Task.Delay(CraftStateSync.RetryBackoffMs, token);
                attempts++;
                var alternate = Check(await TryCopyClipboardOnceAsync(step.CopySlot, isBaseline: false, token, window, requireSequence: true));
                // 备用键可以确认合格变化，但回读同文不能抵消此前观察到的异常或变化。
                if ((alternate.Valid && alternate.Changed) || first.Item is null ||
                    (first.Valid && alternate.Item is not null && (!first.Changed || !alternate.Valid)))
                    result = alternate;
            }
            RequireRecoveryForeground(window, token);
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
            Measurement.RecordStallRecheck(firstClickNumber, new(UseCount, attempts, stopwatch.ElapsedMilliseconds,
                outcome, result.AffixEvidence?.Reason.ToString() ?? result.ReasonCode, result.Issue,
                !result.Valid && result.Item is { } item ? CraftRunMeasurement.TruncateEvidence(item.Text) : null));
        }

        CraftRecheck Check(string? candidate)
        {
            if (candidate is null) return default;
            var changed = baseline.HasChangedTo(candidate);
            var item = changed ? CreateItemSnapshot(candidate) : baseline;
            if (RecoveryItemIssue(step, item, beforeClick: !changed) is { } issue)
                return new(item, changed, issue.Message, issue.Code);
            var check = CraftStateSync.CheckTransition(step.Operation, baseline.State, item.State, changed, item.Parsed);
            var headerIssue = check.Reason;
            if (step.Currency is not (null or Currency.Custom) && item.Parsed.Rarity is ItemRarity.Magic or ItemRarity.Rare)
                headerIssue = CraftDecisions.GetAffixHeaderIssue(item.Parsed);
            var hasHeaderIssue = IsAffixHeaderIssue(headerIssue);
            if (hasHeaderIssue && !CanProceedWithoutExplicitAffixHeaders(step.Operation, item, changed))
                return new(item, changed, AffixEvidence: check with
                {
                    Reason = headerIssue,
                    ExpectedRarity = check.ExpectedRarity == ItemRarity.Unknown ? item.State.Rarity : check.ExpectedRarity,
                });
            return changed && !check.Accepted
                ? new(item, true, $"状态转换不符合 {step.Operation}（{check.Reason}）", check.Reason.ToString())
                : new(item, changed, ReasonCode: hasHeaderIssue ? headerIssue.ToString() : null);
        }
    }

    private InvalidOperationException CreateRecheckFailure(CraftItemSnapshot baseline, CraftStep step, CraftRecheck result)
    {
        var location = step.CopySlot == CraftSlot.HarvestArea ? "工艺区域" : "装备";
        if (result.Item is null)
            return new($"{step.Label}复查{location}时未收到新写入的有效物品文本，已停止");
        if (result.AffixEvidence is { } evidence)
            return CreateAffixTransitionFailure($"{step.Label}复查", baseline.State.Rarity, evidence.ExpectedRarity,
                evidence.Reason, result.Item);
        return new($"{step.Label}复查{location}发现{result.Issue}，已停止");
    }

    private void RequireRecoveryForeground(CraftInputWindow window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_environment.IsTargetForeground(window))
            throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
        token.ThrowIfCancellationRequested();
    }

    private static (string Code, string Message)? RecoveryItemIssue(CraftStep step, CraftItemSnapshot item, bool beforeClick)
    {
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
        var label = Currency.Label(currency);
        if (item.IsCorrupted) return $"物品已污染，{label}无法使用，未点击装备";
        var expected = currency switch
        {
            Currency.Alteration => ItemRarity.Magic,
            Currency.Chaos => ItemRarity.Rare,
            _ => ItemRarity.Unknown,
        };
        if (expected == ItemRarity.Unknown || item.State.Rarity == expected) return null;
        return $"{label}需要{RarityLabel(expected)}物品，当前为{RarityLabel(item.State.Rarity)}，未点击装备";
    }

    private InvalidOperationException CreateObservationFailure(CraftItemSnapshot baseline, CraftStep step, CraftObservation observation)
    {
        var window = observation.Window;
        if (window.Same + window.Different == 0)
        {
            var location = step.CopySlot == CraftSlot.HarvestArea ? "工艺区域" : "装备上";
            return new($"{step.Label}后连续复制物品信息失败（{window.BudgetMs}ms）；已安全停止，请确认鼠标位于{location}");
        }
        if (window.Same == 1 && window.Different == 0)
            return new($"{step.Label}后只读到一份有效同文，无法确认当前物品状态；已停止");
        if (observation.AffixEvidence is { } evidence)
            return CreateAffixTransitionFailure(step.Label, baseline.State.Rarity, evidence.ExpectedRarity,
                evidence.Reason, observation.RejectedItem!);
        return new($"{step.Label}后未观察到预期物品变化（{observation.Reason}）；已安全停止，未继续使用其他通货");
    }

    private static bool IsAffixHeaderIssue(CraftTransitionReason reason)
        => reason is CraftTransitionReason.MissingAdvancedAffixHeaders or CraftTransitionReason.NoRecognizedExplicitAffixHeaders;

    private static bool CanProceedWithoutExplicitAffixHeaders(CraftCurrencyOperation operation, CraftItemSnapshot item, bool changed)
        => operation is CraftCurrencyOperation.Alteration or CraftCurrencyOperation.Transmutation ||
           (!changed && operation == CraftCurrencyOperation.Scouring &&
            item.State is { Rarity: ItemRarity.Magic, ExplicitAffixCount: 0 });

    private static string DescribeAffixHeaderIssue(CraftTransitionReason reason)
        => reason == CraftTransitionReason.MissingAdvancedAffixHeaders
            ? "未读到词缀标题，请悬停物品按 Ctrl+C 并反馈原文。"
            : "未识别出前缀或后缀，请反馈该物品的 Ctrl+C 原文。";

    private InvalidOperationException CreateAffixTransitionFailure(string operationLabel, ItemRarity before,
        ItemRarity expected, CraftTransitionReason reason, CraftItemSnapshot observed)
    {
        Measurement.RecordAffixFailure(reason.ToString(), observed);
        var clicks = Measurement.SentClicks == 0 ? "通货点击 0 次" : $"已发送 {Measurement.SentClicks} 次通货点击";
        return new InvalidOperationException(
            $"{operationLabel}后无法确认显式词缀数量（{DescribeAffixHeaderIssue(reason)}），" +
            $"稀有度 {RarityLabel(before)} → {RarityLabel(observed.Parsed.Rarity)}（期望 {RarityLabel(before)} → {RarityLabel(expected)}），" +
            $"{clicks}，请核查复制文本");
    }

    private static string RarityLabel(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Normal => "普通",
        ItemRarity.Magic => "魔法",
        ItemRarity.Rare => "稀有",
        _ => rarity.ToString(),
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
        var evidence = (parsed.HeaderLineCount, parsed.RecognizedExplicitHeaderCount) switch
        {
            (0, _) => "复制文本没有属性头，请悬停物品按 Ctrl+C 反馈原文。",
            (_, 0) => "复制文本有属性头，当前识别到 0 个前缀或后缀头，请反馈完整原文。",
            _ => "文本有已识别的词缀头，本模式计入 0 条，请反馈完整原文。",
        };
        throw new InvalidOperationException(
            $"连续 {ZeroAffixAlterationLimit} 次改造后物品文本均有变化，显式词缀识别数均为 0，已停止。{evidence}");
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
        string? pairedWith = null, Func<CraftItemSnapshot, bool>? preserveMatch = null)
    {
        var item = Request.Coordinates[CraftSlot.Item];
        var resident = pairedWith ?? currency;
        var currencyCoordinate = Request.Coordinates[resident];
        return new(label ?? Currency.Label(currency), currency, operation, CraftSlot.Item,
            pairedWith is null
                ? (window, token) => _environment.ShiftClickAsync((int)item.X, (int)item.Y, Timing.ItemMovementMs, token, window)
                : (window, token) => _environment.ShiftAltClickAsync((int)item.X, (int)item.Y, Timing.ItemMovementMs, token, window),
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

    private bool MeetsRareFinalRules(CraftItemSnapshot item) => item.State.Rarity == ItemRarity.Rare && MeetsFinalRules(item);

    internal void ReportStatus(string text, bool force = false) => statusUpdated(this, text, force);

    internal void OnSuccess(CancellationToken token) => completed(this, token);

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
            if (startupIssue is not null) throw new InvalidOperationException(startupIssue);
            while (true)
            {
                var text = await ExecuteStepWithRecoveryAsync(baseline, step, token);

                var (result, _) = CheckItem(text);
                MatchCount = result.TotalHits;
                var status = $"#{UseCount} 主:{result.PrimaryHits} 次:{result.SecondaryHits}";
                if (result.HasExclude) status += " [排除]";
                ReportStatus(status);

                if (result.MeetsFinalRules(Request.Rules))
                {
                    OnSuccess(token);
                    return;
                }

                baseline = text;
            }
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
        var craft = new CraftStep("庄园工艺", null, CraftCurrencyOperation.AnyChange, CraftSlot.HarvestArea,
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
            throw new InvalidOperationException("Mode 2 不支持已污染物品，未执行通货操作");

        var initialItem = text.Parsed;
        if (initialItem.Rarity != ItemRarity.Magic)
            throw new InvalidOperationException(
                $"Mode 2 改造+增幅要求启动物品为魔法稀有度，当前为 {initialItem.Rarity}，未执行通货操作");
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
            throw new InvalidOperationException("重铸+点金不支持已污染物品，未执行通货操作");

        var currentItem = text.Parsed;
        if (currentItem.Rarity is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare))
            throw new InvalidOperationException(
                $"重铸+点金无法处理当前物品稀有度（{currentItem.Rarity}），未执行通货操作");

        var scouring = CurrencyStep(Currency.Scouring, CraftCurrencyOperation.Scouring, pairedWith: Currency.Alchemy);
        var alchemy = CurrencyStep(Currency.Alchemy, CraftCurrencyOperation.Alchemy, preserveMatch: MeetsRareFinalRules);
        await Mode2PairedCurrencyLoop.RunScouringAlchemyAsync(Request.Rules, currentItem.Rarity,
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
                return new Mode2AlterationStep(text, result);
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

    private async Task<(CraftItemSnapshot Item, Mode3MagicDecision Decision)> RollMode3AlterationsAsync(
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
                if (result.HasExclude)
                {
                    ReportStatus($"#{UseCount} 排除命中，继续改造...");
                    continue;
                }

                var hits = result.TotalHits;
                if (CraftDecisions.ShouldCaptureMode3Miss(affixCount, hits, threshold, result.HasExclude))
                {
                    recordMode3Miss(new Mode3DiagnosticSample(DateTimeOffset.Now, item.Text, Request.Rules,
                        result, affixCount, threshold, Request.Id, UseCount));
                }

                var decision = CraftDecisions.AfterAlteration(affixCount, hits, threshold);
                if (decision != Mode3MagicDecision.ContinueAlteration) return (item, decision);
                ReportStatus(affixCount >= 2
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

        ReportStatus("检查 Mode 3 装备初始状态...", force: true);
        var item = await CopyBaselineWithRetryAsync("Mode3", token);
        if (item.IsCorrupted)
            throw new InvalidOperationException("Mode 3 不支持已污染物品，未执行任何通货操作");

        var initialItem = item.Parsed;
        var startDecision = CraftDecisions.BeforeMode3(initialItem.Rarity);
        _environment.Log($"[引擎] Mode3 初始预检: rarity={initialItem.Rarity}, decision={startDecision}, " +
                         $"affixes={initialItem.ExplicitAffixCount}");
        if (startDecision == Mode3StartDecision.StopUnsupported)
            throw new InvalidOperationException($"Mode 3 无法处理当前物品稀有度（{initialItem.Rarity}），未执行通货操作");
        if (startDecision == Mode3StartDecision.ScourFirst)
        {
            ReportStatus("当前为魔法/稀有物品，先重铸为普通物品...", force: true);
            item = await UseMode3CurrencyOnceAsync(Currency.Scouring, CraftCurrencyOperation.Scouring, item, token,
                label: "重铸石（启动预处理）");
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            await AwaitForegroundAsync(token);
            item = await UseMode3CurrencyOnceAsync(Currency.Transmutation, CraftCurrencyOperation.Transmutation, item, token);

            // 蜕变直出的词缀先判定，再决定改造、增幅或富豪。
            var (transmutation, affixCount) = CheckItem(item);
            if (affixCount > 2)
                throw new InvalidOperationException($"已变为魔法，识别到 {affixCount} 条显式词缀，超出当前流程支持范围，请核对原文");
            MatchCount = transmutation.TotalHits;
            var decision = CraftDecisions.AfterTransmutation(affixCount, MatchCount, threshold, transmutation.HasExclude);
            _environment.Log($"[引擎] Mode3 蜕变后判定: affixes={affixCount}, hits={MatchCount}, " +
                             $"exclude={transmutation.HasExclude}, threshold={threshold}, decision={decision}");
            ReportStatus(decision switch
            {
                Mode3MagicDecision.ProceedToRegal => $"#{UseCount} 蜕变后命中{MatchCount}，进入富豪...",
                Mode3MagicDecision.UseAugmentation => $"#{UseCount} 蜕变后单词缀命中，进入增幅...",
                _ when affixCount == 0 => $"#{UseCount} 已蜕变为魔法，识别到 0 条显式词缀，开始改造...",
                _ when transmutation.HasExclude => $"#{UseCount} 蜕变后命中排除，进入改造...",
                _ => $"#{UseCount} 蜕变后未达阈值，进入改造...",
            }, force: true);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                await AwaitForegroundAsync(token);
                if (decision == Mode3MagicDecision.ContinueAlteration)
                    (item, decision) = await RollMode3AlterationsAsync(item, threshold, token);
                if (decision == Mode3MagicDecision.ProceedToRegal) break;

                item = await UseMode3CurrencyOnceAsync(Currency.Augmentation, CraftCurrencyOperation.Augmentation, item, token,
                    augmented =>
                    {
                        var (result, _) = CheckItem(augmented);
                        MatchCount = result.TotalHits;
                        decision = CraftDecisions.AfterAugmentation(MatchCount, threshold, result.HasExclude);
                        if (decision != Mode3MagicDecision.ProceedToRegal)
                            ReportStatus(result.HasExclude
                                ? $"#{UseCount} 增幅后排除命中，继续改造..."
                                : $"#{UseCount} 增幅后命中{MatchCount}不足{threshold}，继续改造...");
                    });
                if (decision == Mode3MagicDecision.ProceedToRegal) break;
            }

            var matched = false;
            item = await UseMode3CurrencyOnceAsync(Currency.Regal, CraftCurrencyOperation.Regal, item, token, CheckFinal);
            if (matched) return;
            if (Request.UseExalt)
            {
                item = await UseMode3CurrencyOnceAsync(Currency.Exalted, CraftCurrencyOperation.Exalted, item, token, CheckFinal);
                if (matched) return;
            }

            ReportStatus($"#{UseCount} 富豪失败，重铸重来...");
            item = await UseMode3CurrencyOnceAsync(Currency.Scouring, CraftCurrencyOperation.Scouring, item, token);

            void CheckFinal(CraftItemSnapshot confirmed)
            {
                var (result, _) = CheckItem(confirmed);
                MatchCount = result.TotalHits;
                matched = result.MeetsFinalRules(Request.Rules);
                if (matched) OnSuccess(token);
            }
        }
    }
}
