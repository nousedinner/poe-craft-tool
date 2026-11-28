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
    private static readonly CraftTimingProfile Timing = CraftTimingProfile.Default;
    private readonly ICraftEnvironment _environment = environment;
    private readonly CraftCopyPreference? _copyPreference = request.Rules.Mode is
        CraftMode.Single or CraftMode.AltAug or CraftMode.AltAugRegal ? new CraftCopyPreference() : null;
    private string? _activeCurrency;
    private Point _activeCurrencyCoordinate;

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

    private async Task AwaitForegroundAsync(CancellationToken token)
    {
        if (_environment.IsTargetForeground()) return;
        ReportStatus($"⏳ 等待切换至游戏窗口（{_environment.TargetProcess}）...");
        Measurement.PauseForeground();
        var wait = await _environment.WaitForTargetForegroundAsync(token);
        Measurement.ResumeForeground();
        if (!wait.ShiftWasHeld) return;

        if (_activeCurrency is null)
            throw new InputSimulationException("返回游戏后无法确定当前通货，已停止以避免空点");

        ReportStatus($"已返回游戏，重新选择{Currency.Label(_activeCurrency)}...");
        _environment.Log($"[引擎] 前台恢复: 重新选择 {_activeCurrency} " +
                 $"({_activeCurrencyCoordinate.X},{_activeCurrencyCoordinate.Y}) 并恢复 Shift");
        await _environment.ReleaseAllKeysAsync(token);
        await _environment.RightClickAsync((int)_activeCurrencyCoordinate.X,
            (int)_activeCurrencyCoordinate.Y, token);
        await Task.Delay(200, token);
        await _environment.HoldShiftAsync(token);
    }

    /// <summary>
    /// 选择一类通货。所有模式共用同一条安全路径，避免 Ctrl/Alt/Shift 残留令右键失效。
    /// 固定附加 0.2s 等待来自旧版实机经验，确保通货已附着到光标。
    /// </summary>
    private async Task SelectCurrencyAsync(string currency, Point coordinate, CancellationToken token)
    {
        await AwaitForegroundAsync(token);
        await _environment.ReleaseAllKeysAsync(token);
        _environment.Log($"[引擎] 选择通货开始: {currency} ({coordinate.X},{coordinate.Y})");
        await _environment.RightClickAsync((int)coordinate.X, (int)coordinate.Y, token);
        await Task.Delay(200, token);
        _activeCurrency = currency;
        _activeCurrencyCoordinate = coordinate;
        _environment.Log($"[引擎] 选择通货完成: {currency}");
    }

    // 所有模式的复制尝试共用同一退避与预算。调用方负责判断何时接受物品或提前停止。
    private async IAsyncEnumerable<(string? Text, bool AlternatePending)> CopyAttemptsAsync(string slot,
        Stopwatch stopwatch, int timeoutMs, int firstWaitMs, bool isBaseline, [EnumeratorCancellation] CancellationToken token)
    {
        _copyPreference?.BeginItemRead();
        if (firstWaitMs > 0) await Task.Delay(firstWaitMs, token);
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var text = await TryCopyClipboardOnceAsync(CraftStateSync.CopyAttemptTimeoutMs, slot, isBaseline, token);
            yield return (text, _copyPreference?.IsTryingAlternate(_environment.IsShiftHeld, isBaseline) == true);
            if (stopwatch.ElapsedMilliseconds >= timeoutMs) yield break;
            await Task.Delay(CraftStateSync.RetryBackoffMs, token);
        }
    }

    private async Task<string?> TryCopyClipboardOnceAsync(int timeoutMs, string slot, bool isBaseline, CancellationToken token)
    {
        await AwaitForegroundAsync(token);
        Measurement.CopyAttempt();
        var item = Request.Coordinates[slot];
        await _environment.MoveToAsync((int)item.X, (int)item.Y, Timing.ItemMovementMs, token);
        if (!_environment.TryClearClipboard(token))
        {
            Measurement.EmptyCopy();
            return null;
        }

        var copyPreference = _copyPreference;
        var shiftHeld = copyPreference is not null && _environment.IsShiftHeld;
        var withAlt = copyPreference?.UseAlt(shiftHeld, isBaseline) == true;
        var shortcut = withAlt ? "Ctrl+Alt+C" : "Ctrl+C";
        if (copyPreference?.IsTryingAlternate(shiftHeld, isBaseline) == true)
            _environment.Log($"[剪贴板] 准备尝试备用复制 {shortcut}");

        var stopwatch = Stopwatch.StartNew();
        var sequenceBeforeCopy = await _environment.CopyItemTextAsync(Timing.CopyBeforeMs, Timing.CopyAfterMs,
            withAlt, captureClipboardSequence: copyPreference is not null, token);
        if (copyPreference is not null && sequenceBeforeCopy == 0)
        {
            _environment.Log("[剪贴板] 发键前无法读取剪贴板写入序号，本次未发送复制快捷键");
            Measurement.EmptyCopy();
            return null;
        }
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            Measurement.ClipboardRead();
            var text = _environment.ReadClipboardText(copyPreference is null ? null : sequenceBeforeCopy, token);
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
        var sequenceInfo = copyPreference is null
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
            else Measurement.ConfirmTransition(captured);
            return snapshot;
        }

        _environment.Log($"[同步] {context} {(isBaseline ? "启动基线复制超时" : "复制超时")}: " +
                         $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}");
        if (!isBaseline) Measurement.SyncFailed();
        var location = slot == CraftSlot.HarvestArea ? "工艺区域" : "装备上";
        throw new InvalidOperationException(isBaseline
            ? $"启动时连续复制物品信息失败（{timeoutMs}ms）；已安全停止，请确认鼠标位于装备上"
            : $"{context}连续复制物品信息失败（{timeoutMs}ms）；已安全停止，请确认鼠标位于{location}");
    }

    internal async Task<CraftObservation> WaitForExpectedTransitionAsync(CraftItemSnapshot baseline,
        CraftCurrencyOperation operation, string operationLabel, CancellationToken token, bool startedOnFracturedItem = false)
    {
        var timeoutMs = CraftStateSync.CalculateChangeTimeoutMs(Request.DelayMs);
        var stopwatch = Stopwatch.StartNew();
        var attempts = 0;
        var rejectedCopies = 0;
        var emptyCopies = 0;
        var anyChange = operation == CraftCurrencyOperation.AnyChange;
        var before = baseline.State;
        var lastReason = "未收到有效物品文本";
        CraftTransitionCheck? affixEvidence = null;
        CraftItemSnapshot? rejectedItem = null;
        CraftItemSnapshot? acceptedWithoutHeaders = null;
        var allowUnchanged = startedOnFracturedItem &&
            CraftStateSync.CanAcceptUnchangedAlteration(Request.Rules.Mode, operation, baseline);
        var sameCopies = 0;
        var differentRejectedCopies = 0;
        var stopTrigger = CraftWindowStopTrigger.ObservationBudget;

        var rejectionLimit = Math.Max(1, Request.ExhaustionThreshold);
        await foreach (var (candidate, alternatePending) in CopyAttemptsAsync(CraftSlot.Item, stopwatch, timeoutMs,
                           Timing.FirstWaitMs(Request.DelayMs), isBaseline: false, token))
        {
            attempts++;
            if (candidate is null)
            {
                emptyCopies++;
                if (!alternatePending && acceptedWithoutHeaders is not null) return Confirm(acceptedWithoutHeaders);
                if (!alternatePending && differentRejectedCopies > 0 && rejectedCopies >= rejectionLimit)
                {
                    stopTrigger = CraftWindowStopTrigger.RejectionLimit;
                    break;
                }
                continue;
            }

            var changed = baseline.HasChangedTo(candidate);
            var observed = changed ? CreateItemSnapshot(candidate) : baseline;
            var after = observed.State;
            var check = CraftStateSync.CheckTransition(operation, before, after, changed, observed.Parsed);
            // 读到变化后恢复常规校验。只有相同状态的有效复制才计入破碎装备的短复查。
            if (changed) allowUnchanged = false;
            if (check.Accepted)
            {
                if (!alternatePending) return Confirm(observed);
                acceptedWithoutHeaders = observed;
                continue;
            }

            if (!changed) sameCopies++;
            if (allowUnchanged && sameCopies == 2)
            {
                token.ThrowIfCancellationRequested();
                _environment.Log($"[同步] {operationLabel} 后两次有效复制均为相同的破碎装备，按当前词缀判定: " +
                                 $"total={stopwatch.ElapsedMilliseconds}ms, attempts={attempts}, empty={emptyCopies}");
                Measurement.RecordUnchangedResult(baseline.Text);
                return CraftObservation.Accepted(baseline);
            }

            rejectedCopies++;
            if (changed) differentRejectedCopies++;
            Measurement.RejectCopy(unchanged: !changed);
            if (IsAffixHeaderIssue(check.Reason))
            {
                if (affixEvidence is null) rejectedItem = observed;
                affixEvidence ??= check;
                lastReason = DescribeAffixHeaderIssue(check.Reason);
            }
            else
            {
                if (changed) rejectedItem ??= observed;
                if (changed)
                    lastReason = $"状态转换不符合 {operation}：{before.Rarity}/{before.ExplicitAffixCount} → {after.Rarity}/{after.ExplicitAffixCount}";
                else if (differentRejectedCopies == 0)
                    lastReason = "完整物品文本仍与点击前相同";
            }
            _environment.Log(anyChange
                ? $"[同步] Mode1 仍为点击前状态: total={stopwatch.ElapsedMilliseconds}ms, attempt={attempts}"
                : $"[同步] {operationLabel} 尚未观察到预期转换: total={stopwatch.ElapsedMilliseconds}ms, " +
                  $"attempt={attempts}, reason={lastReason}");
            if (alternatePending) continue;
            if (acceptedWithoutHeaders is not null) return Confirm(acceptedWithoutHeaders);
            if (differentRejectedCopies > 0 && rejectedCopies >= rejectionLimit)
            {
                stopTrigger = CraftWindowStopTrigger.RejectionLimit;
                break;
            }
        }

        if (acceptedWithoutHeaders is not null) return Confirm(acceptedWithoutHeaders);
        token.ThrowIfCancellationRequested();
        Measurement.SyncFailed();
        var elapsedMs = stopwatch.ElapsedMilliseconds;
        if (anyChange)
        {
            _environment.Log($"[同步] Mode1 等待状态变化超时: total={elapsedMs}ms, " +
                             $"attempts={attempts}, unchanged={sameCopies}, empty={emptyCopies}, stop={stopTrigger}");
        }
        else
        {
            _environment.Log($"[同步] {operationLabel} 状态转换确认失败: total={elapsedMs}ms, " +
                             $"attempts={attempts}, rejected={rejectedCopies}, empty={emptyCopies}, " +
                             $"reason={affixEvidence?.Reason.ToString() ?? lastReason}, stop={stopTrigger}");
        }

        var outcome = sameCopies >= 2 && differentRejectedCopies == 0
            ? CraftObservationOutcome.Unchanged : CraftObservationOutcome.Failed;
        return new(outcome, null, new(attempts, sameCopies, emptyCopies, differentRejectedCopies,
            stopTrigger, elapsedMs, timeoutMs, rejectionLimit), lastReason, rejectedItem, affixEvidence);

        CraftObservation Confirm(CraftItemSnapshot observed)
        {
            token.ThrowIfCancellationRequested();
            var after = observed.State;
            _environment.Log(anyChange
                ? $"[同步] Mode1 物品状态已变化: total={stopwatch.ElapsedMilliseconds}ms, " +
                  $"attempts={attempts}, unchanged={rejectedCopies}, empty={emptyCopies}"
                : $"[同步] {operationLabel} 状态转换已确认: {before.Rarity}/{before.ExplicitAffixCount}→" +
                  $"{after.Rarity}/{after.ExplicitAffixCount}, total={stopwatch.ElapsedMilliseconds}ms, " +
                  $"attempts={attempts}, rejected={rejectedCopies}, empty={emptyCopies}");
            Measurement.ConfirmTransition(observed.Text);
            return CraftObservation.Accepted(observed);
        }
    }

    private async Task<CraftItemSnapshot> ReadTransitionOrStopAsync(CraftItemSnapshot baseline,
        CraftCurrencyOperation operation, string operationLabel, CancellationToken token, bool startedOnFracturedItem = false)
    {
        var observation = await WaitForExpectedTransitionAsync(baseline, operation, operationLabel, token, startedOnFracturedItem);
        if (observation.Item is { } item) return item;
        if (UseCount > 0 && observation.CanCaptureDiagnostic)
        {
            var diagnosticStarted = Stopwatch.GetTimestamp();
            await StopDiagnostics.CaptureAsync(_environment, Request, UseCount, _activeCurrency ?? Request.Rules.SingleCurrency,
                operation == CraftCurrencyOperation.AnyChange ? "Mode1" : operationLabel, operation, baseline,
                observation.Window, observation.Reason!, CreateItemSnapshot, token);
            Measurement.ExcludeDiagnosticTime(Stopwatch.GetElapsedTime(diagnosticStarted).TotalMilliseconds);
        }
        token.ThrowIfCancellationRequested();
        throw CreateObservationFailure(baseline, operationLabel, observation);
    }

    private InvalidOperationException CreateObservationFailure(CraftItemSnapshot baseline,
        string operationLabel, CraftObservation observation)
    {
        var window = observation.Window;
        if (window.Same + window.Different == 0)
            return new($"{operationLabel}后连续复制物品信息失败（{window.BudgetMs}ms）；已安全停止，请确认鼠标位于装备上");
        if (window.Same == 1 && window.Different == 0)
            return new($"{operationLabel}后只读到一份有效同文，无法确认当前物品状态；已停止");
        if (observation.AffixEvidence is { } evidence)
            return CreateAffixTransitionFailure(operationLabel, baseline.State.Rarity, evidence.ExpectedRarity,
                evidence.Reason, observation.RejectedItem!);
        return new($"{operationLabel}后未观察到预期物品变化（{observation.Reason}）；已安全停止，未继续使用其他通货");
    }

    private static bool IsAffixHeaderIssue(CraftTransitionReason reason)
        => reason is CraftTransitionReason.MissingAdvancedAffixHeaders or CraftTransitionReason.NoRecognizedExplicitAffixHeaders;

    private static string DescribeAffixHeaderIssue(CraftTransitionReason reason)
        => reason == CraftTransitionReason.MissingAdvancedAffixHeaders
            ? "未获取到高级词缀头"
            : "有属性头但未识别到显式前缀或后缀";

    private InvalidOperationException CreateAffixTransitionFailure(string operationLabel, ItemRarity before,
        ItemRarity expected, CraftTransitionReason reason, CraftItemSnapshot observed)
    {
        Measurement.RecordAffixFailure(reason, observed);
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

    private (AffixCheckResult Result, int AffixCount) CheckItem(CraftItemSnapshot item)
    {
        var parsed = item.Parsed;
        var result = AffixEngine.CheckAffixes(parsed, Request.Rules);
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

    private async Task ClickItemAsync(Point itemCoord, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Measurement.BeginClick(_activeCurrency is null ? "未确认通货" : Currency.Label(_activeCurrency));
        await _environment.ShiftClickAsync((int)itemCoord.X, (int)itemCoord.Y,
            Timing.ItemMovementMs, token);
        Measurement.ClickSent();
    }

    private async Task ClickMode2PairedCurrencyAsync(string currency, Point itemCoord, CancellationToken token)
    {
        await AwaitForegroundAsync(token);
        token.ThrowIfCancellationRequested();
        Measurement.BeginClick(Currency.Label(currency));
        await _environment.ShiftAltClickAsync((int)itemCoord.X, (int)itemCoord.Y,
            Timing.ItemMovementMs, token);
        Measurement.ClickSent();
        // 常驻通货保持改造/点金，前台恢复时重选它，不能重选 Alt 配对通货。
    }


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
        var startedOnFracturedItem = Request.Rules.SingleCurrency == Currency.Alteration &&
            CraftStateSync.CanAcceptUnchangedAlteration(Request.Rules.Mode, CraftCurrencyOperation.Alteration, baseline);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                await AwaitForegroundAsync(token);
                // Mode 1 的 delay 已用于点击后的服务器同步窗口，此处不再叠加点击前等待。
                await ClickItemAsync(itemCoord, token);
                UseCount++;

                var operation = startedOnFracturedItem ? CraftCurrencyOperation.Alteration : CraftCurrencyOperation.AnyChange;
                var text = await ReadTransitionOrStopAsync(baseline, operation, "改造石", token, startedOnFracturedItem);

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

    /// <summary>
    /// 庄园工艺台循环：点工艺按钮（一次＝一次转换）→ 等 delay → 移到物品区域复制 → 判定。
    /// 不复用「等待文本变化」的闸门，因为随机转换本来就可能转出同一个道具；
    /// 但连续多次完全相同仍然说明按钮没点中，此时按既有未变化阈值停止。
    /// </summary>
    private async Task HarvestAsync(CancellationToken token)
    {
        var benchCoord = Request.Coordinates[CraftSlot.HarvestBench];
        var areaCoord = Request.Coordinates[CraftSlot.HarvestArea];

        ReportStatus("启动庄园工艺模式...", force: true);
        _environment.Log($"[引擎] 庄园工艺: 开始, 工艺按钮 ({benchCoord.X},{benchCoord.Y}), " +
                 $"工艺区域 ({areaCoord.X},{areaCoord.Y})");

        // 判定骨架在 Core（HarvestLoop），这里只负责“点一下、等一会儿、复制工艺区域”这段 I/O。
        await HarvestLoop.RunAsync(Request.Rules, Request.ExhaustionThreshold,
            async workToken =>
            {
                await AwaitForegroundAsync(workToken);
                // 与 Mode1 相同的产品语义：先动手再判定，启动时不预先读一次物品。
                await ClickHarvestBenchAsync(benchCoord, workToken);
                var firstWaitMs = Timing.FirstWaitMs(Request.DelayMs);
                if (firstWaitMs > 0) await Task.Delay(firstWaitMs, workToken);
                // 物品在工艺台界面内，复制的是工艺区域而不是背包里的装备槽位。
                return await CopyWithRetryAsync("庄园工艺", CraftSlot.HarvestArea, isBaseline: false, workToken);
            },
            item => CheckItem(item).Result,
            step =>
            {
                UseCount = step.UseCount;
                MatchCount = step.Result.TotalHits;
                var name = step.Item.Parsed.ItemName.Length > 0 ? step.Item.Parsed.ItemName : "(未识别名称)";
                var status = $"#{step.UseCount} {name} 主:{step.Result.PrimaryHits} 次:{step.Result.SecondaryHits}";
                if (step.Result.HasExclude) status += " [排除]";
                ReportStatus(status);
                _environment.Log($"[庄园工艺] #{step.UseCount} rarity={step.Item.Parsed.Rarity}, " +
                         $"name={name}, affixes={step.Item.Parsed.ExplicitAffixCount}, " +
                         $"连续同结果={step.IdenticalResults}");
            },
            token);

        OnSuccess(token);
    }

    private async Task ClickHarvestBenchAsync(Point benchCoord, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Measurement.BeginClick("庄园工艺");
        await _environment.ClickAtExactAsync((int)benchCoord.X, (int)benchCoord.Y,
            Timing.ItemMovementMs, token);
        Measurement.ClickSent();
    }

    // ── Mode 2：改造+增幅（Python _mode2）──

    private async Task Mode2Async(CancellationToken token)
    {
        var altCoord = Request.Coordinates[Currency.Alteration];
        var itemCoord = Request.Coordinates[CraftSlot.Item];

        ReportStatus("启动改造+增幅模式...", force: true);

        // 启动状态只作为第一次改造的基线，不判定命中。
        var text = await CopyBaselineWithRetryAsync("Mode2", token);
        if (text.IsCorrupted)
            throw new InvalidOperationException("Mode 2 不支持已污染物品，未执行通货操作");

        var initialItem = text.Parsed;
        if (initialItem.Rarity != ItemRarity.Magic)
            throw new InvalidOperationException(
                $"Mode 2 改造+增幅要求启动物品为魔法稀有度，当前为 {initialItem.Rarity}，未执行通货操作");
        var headerIssue = CraftDecisions.GetAffixHeaderIssue(initialItem);
        if (IsAffixHeaderIssue(headerIssue))
        {
            Measurement.RecordAffixFailure(headerIssue, text);
            throw new InvalidOperationException(
                $"启动时无法确认显式词缀数量（{DescribeAffixHeaderIssue(headerIssue)}），通货点击 0 次，请核查复制文本");
        }
        var startedOnFracturedItem =
            CraftStateSync.CanAcceptUnchangedAlteration(Request.Rules.Mode, CraftCurrencyOperation.Alteration, text);

        await Mode2PairedCurrencyLoop.RunAlterationAugmentationAsync(Request.Rules,
            async workToken =>
            {
                await SelectCurrencyAsync(Currency.Alteration, altCoord, workToken);
                await _environment.HoldShiftAsync(workToken);
                _environment.Log("[引擎] Mode2: 常驻改造石并保持Shift，Alt临时使用增幅石");
            },
            ReleaseShiftQuietlyAsync,
            async workToken =>
            {
                await AwaitForegroundAsync(workToken);
                await ClickItemAsync(itemCoord, workToken);
                UseCount++;
                var beforeRarity = text.Parsed.Rarity;
                text = await ReadTransitionOrStopAsync(text,
                    CraftCurrencyOperation.Alteration, "改造石", workToken, startedOnFracturedItem);
                var (result, _) = CheckItem(text);
                MatchCount = result.TotalHits;
                var issue = CraftDecisions.GetAffixHeaderIssue(text.Parsed);
                if (IsAffixHeaderIssue(issue))
                    throw CreateAffixTransitionFailure("改造石", beforeRarity, ItemRarity.Magic, issue, text);
                return new Mode2AlterationStep(text, result);
            },
            async workToken =>
            {
                // 仍只在恰好一条词缀且有命中时增幅。左键/Alt释放后才复制。
                await ClickMode2PairedCurrencyAsync(Currency.Augmentation, itemCoord, workToken);
                UseCount++;
                text = await ReadTransitionOrStopAsync(text,
                    CraftCurrencyOperation.Augmentation, "增幅石", workToken);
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
        var itemCoord = Request.Coordinates[CraftSlot.Item];

        ReportStatus("启动重铸+点金模式...", force: true);

        var text = await CopyBaselineWithRetryAsync("Mode2重铸点金", token);
        if (text.IsCorrupted)
            throw new InvalidOperationException("重铸+点金不支持已污染物品，未执行通货操作");

        var currentItem = text.Parsed;
        if (currentItem.Rarity is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare))
            throw new InvalidOperationException(
                $"重铸+点金无法处理当前物品稀有度（{currentItem.Rarity}），未执行通货操作");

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
                await ClickMode2PairedCurrencyAsync(Currency.Scouring, itemCoord, workToken);
                UseCount++;
                text = await ReadTransitionOrStopAsync(text,
                    CraftCurrencyOperation.Scouring, "重铸石", workToken);
            },
            async workToken =>
            {
                await AwaitForegroundAsync(workToken);
                await ClickItemAsync(itemCoord, workToken);
                UseCount++;
                text = await ReadTransitionOrStopAsync(text,
                    CraftCurrencyOperation.Alchemy, "点金石", workToken);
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

    // 一次性通货共用选择、按住 Shift、点击、确认与释放。需要判定词缀时在释放前完成判定。
    private async Task<CraftItemSnapshot> UseMode3CurrencyOnceAsync(string currency, CraftCurrencyOperation operation,
        CraftItemSnapshot baseline, CancellationToken token, Action<CraftItemSnapshot>? onConfirmed = null, string? label = null)
    {
        await SelectCurrencyAsync(currency, Request.Coordinates[currency], token);
        await _environment.HoldShiftAsync(token);
        try
        {
            var item = await ClickMode3CurrencyAsync(baseline, operation, label ?? Currency.Label(currency), token);
            onConfirmed?.Invoke(item);
            return item;
        }
        finally { await ReleaseShiftQuietlyAsync(CancellationToken.None); }
    }

    private async Task<CraftItemSnapshot> ClickMode3CurrencyAsync(CraftItemSnapshot baseline,
        CraftCurrencyOperation operation, string label, CancellationToken token)
    {
        await AwaitForegroundAsync(token);
        await ClickItemAsync(Request.Coordinates[CraftSlot.Item], token);
        UseCount++;
        return await ReadTransitionOrStopAsync(baseline, operation, label, token);
    }

    private async Task<(CraftItemSnapshot Item, Mode3MagicDecision Decision)> RollMode3AlterationsAsync(
        CraftItemSnapshot item, int threshold, CancellationToken token)
    {
        await SelectCurrencyAsync(Currency.Alteration, Request.Coordinates[Currency.Alteration], token);
        await _environment.HoldShiftAsync(token);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                item = await ClickMode3CurrencyAsync(item, CraftCurrencyOperation.Alteration, "改造石", token);
                var (result, affixCount) = CheckItem(item);
                MatchCount = result.TotalHits;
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
        finally { await ReleaseShiftQuietlyAsync(CancellationToken.None); }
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
            MatchCount = transmutation.TotalHits;
            var decision = CraftDecisions.AfterTransmutation(affixCount, MatchCount, threshold, transmutation.HasExclude);
            _environment.Log($"[引擎] Mode3 蜕变后判定: affixes={affixCount}, hits={MatchCount}, " +
                             $"exclude={transmutation.HasExclude}, threshold={threshold}, decision={decision}");
            ReportStatus(decision switch
            {
                Mode3MagicDecision.ProceedToRegal => $"#{UseCount} 蜕变后命中{MatchCount}，进入富豪...",
                Mode3MagicDecision.UseAugmentation => $"#{UseCount} 蜕变后单词缀命中，进入增幅...",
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
