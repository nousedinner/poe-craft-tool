using System.Text;
using System.Threading.Channels;

namespace ShiKe.Tools.Craft;

// Rules 和 Result 在洗装线程上生成，提交后按只读快照使用。
internal sealed record Mode3DiagnosticSample(DateTimeOffset CapturedAt, string ItemText,
    CraftRules Rules, AffixCheckResult Result, int ExplicitAffixCount, int Threshold, int RunId, int UseCount);

/// <summary>在独立任务中写 Mode 3 样本和停机证据报告，限制待写队列与 Mode 3 样本历史。</summary>
internal sealed class Mode3DiagnosticRecorder
{
    private const int MaxSamples = 30;
    private readonly Channel<(Mode3DiagnosticSample? Sample, Action? SaveReport)> _pending;
    private readonly Task _writer;

    internal Mode3DiagnosticRecorder(string dataDirectory, Action<string> log)
        : this(batch => SaveBatch(Path.Combine(dataDirectory, "mode3-diagnostics"), batch, log), log)
    {
    }

    internal Mode3DiagnosticRecorder(Action<IReadOnlyList<Mode3DiagnosticSample>> saveBatch, Action<string> log)
    {
        _pending = Channel.CreateBounded<(Mode3DiagnosticSample?, Action?)>(new BoundedChannelOptions(MaxSamples)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });
        _writer = Task.Run(async () =>
        {
            var batch = new List<Mode3DiagnosticSample>(MaxSamples);
            while (await _pending.Reader.WaitToReadAsync())
            {
                for (var i = 0; i < MaxSamples && _pending.Reader.TryRead(out var entry); i++)
                {
                    if (entry.Sample is { } sample) batch.Add(sample);
                    else if (entry.SaveReport is { } save)
                    {
                        FlushSamples();
                        try { save(); }
                        catch (Exception error) { LogFailure(log, error, "[洗装报告] 后台写入失败"); }
                    }
                }
                FlushSamples();
            }
            void FlushSamples()
            {
                if (batch.Count == 0) return;
                try { saveBatch(batch); }
                catch (Exception error)
                {
                    // 诊断属于尽力记录，单批异常后仍继续处理后续样本。
                    LogFailure(log, error);
                }
                finally { batch.Clear(); }
            }
        });
    }

    internal void Enqueue(Mode3DiagnosticSample sample) => _pending.Writer.TryWrite((sample, null));

    internal void EnqueueReport(Action saveReport) => _pending.Writer.TryWrite((null, saveReport));

    internal Task CompleteAsync()
    {
        _pending.Writer.TryComplete();
        return _writer;
    }

    private static void SaveBatch(string directory, IReadOnlyList<Mode3DiagnosticSample> batch, Action<string> log)
    {
        Directory.CreateDirectory(directory);
        foreach (var sample in batch)
        {
            try
            {
                var fileName = $"mode3-miss-{sample.CapturedAt:yyyyMMdd-HHmmss-fff}-run{sample.RunId}-use{sample.UseCount}.txt";
                File.WriteAllText(Path.Combine(directory, fileName), BuildContents(sample));
                log($"[Mode3诊断] 已保存未达阈值样本: data\\mode3-diagnostics\\{fileName}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogFailure(log, error);
            }
        }
        TrimOldestSamples(directory);
    }

    private static void LogFailure(Action<string> log, Exception error, string operation = "[Mode3诊断] 样本保存失败")
    {
        var message = $"{operation}: {error.GetType().Name}: {error.Message}";
        try { log(message); }
        catch { System.Diagnostics.Debug.WriteLine(message); }
    }

    private static string BuildContents(Mode3DiagnosticSample sample)
    {
        var rules = sample.Rules;
        var result = sample.Result;
        var builder = new StringBuilder();
        builder.AppendLine("拾刻 Mode 3 改造阶段未达阈值诊断样本");
        builder.AppendLine($"记录时间: {sample.CapturedAt:yyyy-MM-dd HH:mm:ss.fff}");
        builder.AppendLine($"运行/使用次数: {sample.RunId}/{sample.UseCount}");
        builder.AppendLine($"显式词缀数: {sample.ExplicitAffixCount}");
        builder.AppendLine($"魔法阶段阈值: {sample.Threshold}");
        builder.AppendLine($"主命中: {result.PrimaryHits} [{string.Join(", ", result.MatchedPrimaryRules)}]");
        builder.AppendLine($"次命中: {result.SecondaryHits} [{string.Join(", ", result.MatchedSecondaryRules)}]");
        builder.AppendLine($"主词缀规则: {string.Join(" | ", rules.PrimaryAffixes.Select(rule => rule.Text))}");
        builder.AppendLine($"次词缀规则: {string.Join(" | ", rules.SecondaryAffixes.Select(rule => rule.Text))}");
        builder.AppendLine("----- 完整 Ctrl+C 物品文本 -----");
        builder.AppendLine(sample.ItemText.Trim());
        return builder.ToString();
    }

    private static void TrimOldestSamples(string directory)
    {
        var files = Directory.GetFiles(directory, "mode3-miss-*.txt")
            .Select(path => new FileInfo(path))
            .OrderBy(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.Name, StringComparer.Ordinal)
            .ToArray();

        foreach (var file in files.Take(Math.Max(0, files.Length - MaxSamples)))
            file.Delete();
    }
}
