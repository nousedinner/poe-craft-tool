using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShiKe.Tools.Craft;

internal sealed record CraftRunReport(string Text, string? Path);

internal sealed record CraftRunSummary(
    double ElapsedMs, double ForegroundPauseMs, double ActiveMs, double DiagnosticMs,
    int SentClicks, int ConfirmedTransitions, int MatchedCycles,
    int CopyAttempts, int ClipboardReads, int RejectedCopies, int UnchangedCopies,
    int UnchangedWindows, int LongestUnchangedWindowStreak, int SupplementClicksSent,
    int ReselectionAttempts, int ReselectionsCompleted,
    int EmptyCopies, int SyncFailures, double ConfirmedPerSecond, double MatchedPerSecond,
    double? MatchCycleMedianMs, double? MatchCycleP95Ms, string StopReason);

internal sealed record CraftRunSample(int Number, string Currency, bool ClickSent,
    bool Confirmed, bool Matched, double ActiveMs, int CopyAttempts, int ClipboardReads,
    int RejectedCopies, int EmptyCopies, int? PrimaryHits, int? SecondaryHits, bool? Excluded);

internal sealed record CraftRunTrace(CraftRunSample Sample, string? BeforeText, string? AfterText);

internal sealed record CraftStallWindow(int ClickNumber, string Phase, string? Currency, int Attempts,
    int Same, int Empty, int Different, string StopTrigger, long ElapsedMs, int BudgetMs, int RejectionLimit,
    string? Reason, string? ItemText);

internal sealed record CraftStallRecheck(int ClickNumber, int Attempts, long ElapsedMs, string Outcome,
    string? ReasonCode, string? Reason, string? ItemText);

internal sealed class CraftStallSegment(int firstClickNumber)
{
    public int FirstClickNumber { get; } = firstClickNumber;
    public List<CraftStallWindow> Windows { get; } = [];
    public List<CraftStallRecheck> Rechecks { get; } = [];
    public string? StopTrigger { get; set; }
}

/// <summary>
/// 完整任务用单调时钟计时；循环计时从装备点击前到匹配结束。
/// 游戏循环内只更新内存，停止后一次写报告，避免逐条测速落盘影响对照。
/// </summary>
internal sealed class CraftRunMeasurement
{
    private const int RetainedReports = 10;
    private static readonly object ReportFilesGate = new();
    private static readonly Regex ReportName = new(@"\Arun-(?<started>[0-9]{8}-[0-9]{6}-[0-9]{3})-[0-9a-f]{32}\.json\z",
        RegexOptions.CultureInvariant);
    private const int SampleLimit = 10000;
    private const int TraceLimit = 30;
    private readonly Func<double> _clock;
    private readonly double _started;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly List<CraftRunSample> _samples = [];
    private readonly Queue<CraftRunTrace> _traces = new();
    private readonly List<double> _matchDurations = [];
    private double? _stopped;
    private double? _pauseStarted;
    private double _pausedMs;
    private Step? _step;
    private string? _lastText;
    private int _stepNumber;
    private int _sentClicks;
    private int _confirmed;
    private int _matched;
    private int _copies;
    private int _reads;
    private int _rejected;
    private int _unchanged;
    private int _unchangedWindows;
    private int _longestUnchangedWindowStreak;
    private int _supplementClicks;
    private int _reselectionAttempts;
    private int _reselectionsCompleted;
    private int _empty;
    private int _syncFailures;
    private double _diagnosticMs;
    private object? _affixFailureEvidence;
    private CraftStallSegment? _recentStall;

    private sealed class Step
    {
        public required int Number;
        public required string Currency;
        public required double StartedActiveMs;
        public required int CopiesBefore;
        public required int ReadsBefore;
        public required int RejectedBefore;
        public required int EmptyBefore;
        public string? BeforeText;
        public string? AfterText;
        public bool ClickSent;
        public bool Confirmed;
        public double? ConfirmedActiveMs;
    }

    public CraftRunMeasurement(Func<double>? clock = null)
    {
        _clock = clock ?? (() => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency);
        _started = _clock();
    }

    private double Now => _stopped ?? _clock();
    private double PauseMs => _pausedMs + (_pauseStarted.HasValue ? Now - _pauseStarted.Value : 0);
    private double ElapsedMs => Math.Max(0, Now - _started - _diagnosticMs);
    private double ActiveMs => Math.Max(0, ElapsedMs - PauseMs);

    internal int SentClicks => _sentClicks;
    internal bool HasAffixFailureEvidence => _affixFailureEvidence is not null;

    public void PauseForeground()
    {
        if (!_stopped.HasValue) _pauseStarted ??= _clock();
    }

    public void ResumeForeground()
    {
        if (!_pauseStarted.HasValue || _stopped.HasValue) return;
        _pausedMs += _clock() - _pauseStarted.Value;
        _pauseStarted = null;
    }

    public void RecordBaseline(string text) => _lastText = text;

    internal void EndItem()
    {
        FinishStep(null);
        _lastText = null;
    }

    internal void RecordAffixFailure(string reasonCode, CraftItemSnapshot item,
        string? phase = null, int? consecutiveZeroAffixAlterations = null)
    {
        _affixFailureEvidence = new
        {
            reasonCode,
            phase,
            consecutiveZeroAffixAlterations,
            item.Parsed.HeaderLineCount,
            item.Parsed.RecognizedExplicitHeaderCount,
            item.Parsed.ExplicitAffixCount,
            itemText = TruncateEvidence(item.Text),
        };

        // 触发停机的原文只保留在限长证据中，已确认的转换仍然计数。
        if (_step is { } step && step.AfterText == item.Text) step.AfterText = null;
    }

    public void BeginClick(string currency)
    {
        FinishStep(null); // 重铸等仅确认转换的操作也独立记录，不假记为完成匹配。
        _step = new Step
        {
            Number = ++_stepNumber, Currency = currency, StartedActiveMs = ActiveMs,
            CopiesBefore = _copies, ReadsBefore = _reads, RejectedBefore = _rejected,
            EmptyBefore = _empty, BeforeText = _lastText,
        };
    }

    public void ClickSent(bool supplement = false)
    {
        if (_step is null || _step.ClickSent) return;
        _step.ClickSent = true;
        _sentClicks++;
        if (supplement) _supplementClicks++;
    }

    public void CopyAttempt() => _copies++;
    public void ClipboardRead() => _reads++;
    public void EmptyCopy() => _empty++;
    public void RejectCopy(bool unchanged) { _rejected++; if (unchanged) _unchanged++; }
    public void SyncFailed() => _syncFailures++;

    // 停机诊断的等待与采集耗时单独记录，原洗装报告沿用实际洗装计时。
    internal void ExcludeDiagnosticTime(double durationMs) => _diagnosticMs += durationMs;

    internal void ReselectionStarted() => _reselectionAttempts++;
    internal void ReselectionCompleted() => _reselectionsCompleted++;

    internal void RecordStallWindow(int firstClickNumber, CraftStallWindow window, int unchangedStreak = 0)
    {
        if (_recentStall?.FirstClickNumber != firstClickNumber) _recentStall = new(firstClickNumber);
        if (_recentStall.Windows.Count < CraftStateSync.StallWindowLimit) _recentStall.Windows.Add(window);
        if (unchangedStreak == 0) return;
        _unchangedWindows++;
        _longestUnchangedWindowStreak = Math.Max(unchangedStreak, _longestUnchangedWindowStreak);
    }

    internal void RecordStallRecheck(int firstClickNumber, CraftStallRecheck recheck)
    {
        if (_recentStall?.FirstClickNumber == firstClickNumber &&
            _recentStall.Rechecks.Count < CraftStateSync.StallWindowLimit - 1)
            _recentStall.Rechecks.Add(recheck);
    }

    internal void FinishStallSegment(int firstClickNumber, string stopTrigger)
    {
        if (_recentStall?.FirstClickNumber == firstClickNumber) _recentStall.StopTrigger = stopTrigger;
    }

    internal static string TruncateEvidence(string text)
    {
        Span<byte> buffer = stackalloc byte[2048];
        Encoding.UTF8.GetEncoder().Convert(text.AsSpan(), buffer, flush: true, out var charsUsed, out _, out _);
        return text[..charsUsed];
    }

    public void ConfirmTransition(string text)
    {
        if (_step is not null && _step.ClickSent && !_step.Confirmed)
        {
            _step.Confirmed = true;
            _step.ConfirmedActiveMs = ActiveMs;
            _step.AfterText = text;
            _confirmed++;
        }
        _lastText = text;
    }

    public void RecordObservedItem(string text)
    {
        // 庄园首份观察和已有命中都可以判定规则，但不计为转换。
        if (_step is { ClickSent: true }) _step.AfterText = text;
        _lastText = text;
    }

    public void CompleteMatching(string text, AffixCheckResult result)
    {
        // 每次匹配须对应已发送的点击和复制结果；启动基线不参与计数。
        if (_step is not { ClickSent: true } || _step.AfterText != text) return;
        _matched++;
        if (_matchDurations.Count < SampleLimit) _matchDurations.Add(ActiveMs - _step.StartedActiveMs);
        FinishStep(result);
    }

    private void FinishStep(AffixCheckResult? result)
    {
        if (_step is null) return;
        var finishedAt = result is null && _step.ConfirmedActiveMs.HasValue
            ? _step.ConfirmedActiveMs.Value : ActiveMs;
        var sample = new CraftRunSample(_step.Number, _step.Currency, _step.ClickSent,
            _step.Confirmed, result is not null, Math.Max(0, finishedAt - _step.StartedActiveMs),
            _copies - _step.CopiesBefore, _reads - _step.ReadsBefore,
            _rejected - _step.RejectedBefore, _empty - _step.EmptyBefore,
            result?.PrimaryHits, result?.SecondaryHits, result?.HasExclude);
        if (_samples.Count < SampleLimit) _samples.Add(sample);
        _traces.Enqueue(new(sample, _step.BeforeText, _step.AfterText));
        while (_traces.Count > TraceLimit) _traces.Dequeue();
        _step = null;
    }

    public CraftRunSummary Stop(string reason)
    {
        _stopped ??= _clock();
        FinishStep(null);
        var activeMs = ActiveMs;
        var ordered = _matchDurations.Order().ToArray();
        double? Percentile(double proportion) => ordered.Length == 0 ? null
            : ordered[Math.Clamp((int)Math.Ceiling(ordered.Length * proportion) - 1, 0, ordered.Length - 1)];
        return new(ElapsedMs, PauseMs, activeMs, _diagnosticMs, _sentClicks, _confirmed, _matched,
            _copies, _reads, _rejected, _unchanged, _unchangedWindows, _longestUnchangedWindowStreak, _supplementClicks,
            _reselectionAttempts, _reselectionsCompleted, _empty, _syncFailures,
            activeMs <= 0 ? 0 : _confirmed * 1000d / activeMs,
            activeMs <= 0 ? 0 : _matched * 1000d / activeMs,
            Percentile(0.5), Percentile(0.95), reason);
    }

    public string SerializeReport(CraftRunSummary summary, object context) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, startedUtc = _startedUtc, context, summary,
        scope = "实际引擎运行计时；不验证未被复制到的中间状态，不据此证明没有漏洗",
        timingScope = "任务平均包含启动基线、选通货、复制、判定及原有日志。活动时间扣除等待前台与独立停机诊断。循环耗时从点击前计到判定完成。",
        sampleLimit = SampleLimit, sampleCount = _samples.Count,
        samplesTruncated = _stepNumber > _samples.Count,
        percentileScope = "前10000次已完成匹配循环；仅确认转换及失败循环不参与",
        samples = _samples, recentItemStates = _traces.ToArray(), recentStall = _recentStall, affixFailureEvidence = _affixFailureEvidence,
    }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    public CraftRunReport SaveReport(CraftRunSummary summary, object context, string dataDirectory)
    {
        var message = $"完成判定{summary.MatchedCycles}次，任务平均{summary.MatchedPerSecond:0.00}次/秒；" +
                      $"转换失败{summary.SyncFailures}次，拒绝{summary.RejectedCopies}次，空复制{summary.EmptyCopies}次。";
        if (summary.UnchangedWindows > 0)
            message += $"无变化窗{summary.UnchangedWindows}个，最长连续{summary.LongestUnchangedWindowStreak}个，已发送补点{summary.SupplementClicksSent}次。";
        try
        {
            var directory = Path.Combine(dataDirectory, "craft-runs");
            var name = FormattableString.Invariant($"run-{_startedUtc:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.json");
            var path = Path.Combine(directory, name);
            var contents = SerializeReport(summary, context);
            lock (ReportFilesGate)
            {
                Directory.CreateDirectory(directory);
                WriteReport(path, contents);
                if (PruneReports(directory) is { } problem)
                    message += $" 清理旧报告失败，下次保存时重试：{problem}";
                return new(message, File.Exists(path) ? path : null);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return new(message + $" 报告未保存：{error.Message}", null);
        }
    }

    private static void WriteReport(string path, string contents)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, contents);
            File.Move(temporary, path);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string? PruneReports(string directory)
    {
        string? problem = null;
        try
        {
            var olderReports = Directory.EnumerateFiles(directory, "run-*.json")
                .Select(path => (Path: path, Name: ReportName.Match(Path.GetFileName(path))))
                .Where(report => report.Name.Success)
                .OrderByDescending(report => report.Name.Groups["started"].Value, StringComparer.Ordinal)
                .ThenByDescending(report => File.GetLastWriteTimeUtc(report.Path))
                .ThenByDescending(report => report.Path, StringComparer.Ordinal)
                .Skip(RetainedReports);
            foreach (var report in olderReports)
            {
                try { File.Delete(report.Path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    problem ??= error.Message;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem ??= error.Message;
        }
        return problem;
    }
}
