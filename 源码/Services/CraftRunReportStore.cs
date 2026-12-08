using System.Text.Json;
using System.Text.RegularExpressions;
using ShiKe.Tools.Craft;

namespace ShiKe.Services;

internal sealed record CraftRunReport(string Text, string? Path);

internal static class CraftRunReportStore
{
    private const int RetainedReports = 10;
    private static readonly object ReportFilesGate = new();
    private static readonly Regex ReportName = new(@"\Arun-(?<started>[0-9]{8}-[0-9]{6}-[0-9]{3})-[0-9a-f]{32}\.json\z",
        RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions ReportOptions = new()
        { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static void Write(Stream destination, CraftRunMeasurement measurement, CraftRunSummary summary, object context)
        => JsonSerializer.Serialize(destination, measurement.CreateReportData(summary, context), ReportOptions);

    internal static CraftRunReport Save(CraftRunMeasurement measurement, CraftRunSummary summary, object context,
        string dataDirectory)
    {
        var message = $"完成判定{summary.MatchedCycles}次，任务平均{summary.MatchedPerSecond:0.00}次/秒；" +
                      $"转换失败{summary.SyncFailures}次，拒绝{summary.RejectedCopies}次，空复制{summary.EmptyCopies}次。";
        if (summary.UnchangedWindows > 0)
            message += $"无变化窗{summary.UnchangedWindows}个，最长连续{summary.LongestUnchangedWindowStreak}个，已发送补点{summary.SupplementClicksSent}次。";
        try
        {
            var directory = Path.Combine(dataDirectory, "craft-runs");
            Directory.CreateDirectory(directory);
            var name = FormattableString.Invariant($"run-{measurement.StartedUtc:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.json");
            var path = Path.Combine(directory, name);
            var temporary = path + ".tmp";
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream) Write(stream, measurement, summary, context);
                lock (ReportFilesGate)
                {
                    File.Move(temporary, path);
                    if (PruneReports(directory) is { } problem)
                        message += $" 清理旧报告失败，下次保存时重试：{problem}";
                    return new(message, File.Exists(path) ? path : null);
                }
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return new(message + $" 报告未保存：{error.Message}", null);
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
