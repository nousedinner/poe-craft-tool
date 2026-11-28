using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShiKe.Tools.Craft;
using Screen = System.Windows.Forms.Screen;

namespace ShiKe.Services;

internal static class StopDiagnostics
{
    private const int VkLButton = 0x01;
    private const int KeepCount = 20;
    private const string Kind = "shike-stop-diagnostics";
    private static readonly Regex ReportName = new(@"\A[0-9]{8}-[0-9]{6}-[0-9]+-[0-9]+\.json\z");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal static string Build { get; } = ReadBuild();

    internal static async Task CaptureAsync(ICraftEnvironment environment, CraftRunRequest request, int clickNumber,
        string? currency, string phase, CraftCurrencyOperation operation, string copySlot, CraftInputWindow window,
        CraftItemSnapshot baseline,
        CraftObservationWindow observation,
        string lastReason, Func<string, CraftItemSnapshot> parseItem, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;

        string? pendingScreenshot = null;
        try
        {
            var snapshot = ObserveDesktop(environment);
            var leftButtonDown = (GetAsyncKeyState(VkLButton) & 0x8000) != 0;
            var clipboardSequence = environment.ReadClipboardSequenceNumber();
            var itemPoint = request.Coordinates[copySlot];
            var directory = Path.Combine(environment.DataDirectory, "diag");
            Directory.CreateDirectory(directory);
            var prefix = FormattableString.Invariant($"{snapshot.LocalTime:yyyyMMdd-HHmmss}-{request.Id}-{clickNumber}");
            var path = Path.Combine(directory, prefix);
            pendingScreenshot = TrySaveScreen(path + ".png", snapshot.Cursor, environment);

            var (recheck, recheckDetails) = await RecheckAsync(environment, window, (int)itemPoint.X, (int)itemPoint.Y,
                baseline, operation, parseItem, token);
            var report = new
            {
                schemaVersion = 1, kind = Kind, build = Build, runId = request.Id,
                mode = request.Rules.Mode.ToString(), clickNumber, currency,
                currencyName = currency is null ? phase : Currency.Label(currency), copySlot,
                phase, operation = operation.ToString(), observation.Attempts,
                rejectedCopies = observation.Same + observation.Different,
                sameCopies = observation.Same, emptyCopies = observation.Empty, differentRejectedCopies = observation.Different,
                stopTrigger = observation.StopTrigger.ToString(), observation.ElapsedMs, observation.BudgetMs,
                observation.RejectionLimit, lastReason,
                baseline = new
                {
                    rarity = baseline.Parsed.Rarity.ToString(), baseline.Parsed.ExplicitAffixCount,
                    baseline.Parsed.IsFractured, baseline.IsCorrupted, baseline.Parsed.ItemName,
                    textLength = baseline.Text.Length,
                },
                snapshot, itemPoint = new { itemPoint.X, itemPoint.Y }, leftButtonDown, clipboardSequence,
                targetProcess = environment.TargetProcess,
                screenshot = pendingScreenshot is null ? "unavailable" : Path.GetFileName(pendingScreenshot),
                recheck, recheckDetails,
            };
            WriteNewFile(path + ".json", stream => JsonSerializer.Serialize(stream, report, JsonOptions));
            pendingScreenshot = null;
            PruneReports(directory, environment);
        }
        catch (Exception error)
        {
            LogFailure(environment, "保存停机诊断", error);
            if (pendingScreenshot is not null)
            {
                try { File.Delete(pendingScreenshot); }
                catch (Exception cleanupError) { LogFailure(environment, "清理未配对的截图", cleanupError); }
            }
        }
    }

    private static async Task<(string Status, object? Details)> RecheckAsync(ICraftEnvironment environment,
        CraftInputWindow window, int x, int y, CraftItemSnapshot baseline, CraftCurrencyOperation operation,
        Func<string, CraftItemSnapshot> parseItem, CancellationToken token)
    {
        DesktopSnapshot? snapshot = null;
        uint? sequenceBeforeCopy = null;
        try
        {
            window.StartRecovery();
            if (token.IsCancellationRequested) return ("skipped-cancelled", null);
            if (!environment.IsTargetForeground(window)) return ("skipped-foreground", null);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(3000);
            await Task.Delay(2000, timeout.Token);
            snapshot = ObserveDesktop(environment);
            if (!environment.IsTargetForeground(window)) return ("skipped-foreground", new { snapshot });

            await environment.MoveToAsync(x, y, CraftTimingProfile.Default.ItemMovementMs, timeout.Token, window);
            var sequence = await environment.CopyItemTextAsync(0, 10, withAlt: false,
                captureClipboardSequence: true, timeout.Token, window);
            sequenceBeforeCopy = sequence;
            var text = await ReadFreshTextAsync(environment, sequence, timeout.Token);
            if (!environment.IsTargetForeground(window)) return ("skipped-foreground", new { snapshot, sequenceBeforeCopy });
            var sequenceAfterCopy = environment.ReadClipboardSequenceNumber();
            var changed = baseline.HasChangedTo(text);
            var observed = ClipboardHelper.IsItemText(text) ? parseItem(text) : null;
            CraftTransitionCheck? transition = observed is null ? null :
                CraftStateSync.CheckTransition(operation, baseline.State, observed.State, changed, observed.Parsed);
            var details = new
            {
                snapshot, sequenceBeforeCopy, sequenceAfterCopy, textLength = text.Length, text = TruncateText(text),
                changed, rarity = observed?.Parsed.Rarity.ToString(), explicitAffixCount = observed?.Parsed.ExplicitAffixCount,
                transitionAccepted = transition?.Accepted == true, transitionReason = transition?.Reason.ToString(),
            };
            if (text.Length == 0) return ("no-fresh-text", details);
            return (observed is null ? "invalid-item-text" : "ok", details);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return ("skipped-cancelled", new { snapshot, sequenceBeforeCopy });
        }
        catch (InputSimulationException) when (window.LostForeground)
        {
            return ("skipped-foreground", new { snapshot, sequenceBeforeCopy });
        }
        catch (Exception error)
        {
            return ($"exception:{error.GetType().Name}:{error.Message}", new { snapshot, sequenceBeforeCopy });
        }
    }

    private static async Task<string> ReadFreshTextAsync(ICraftEnvironment environment, uint sequence,
        CancellationToken token)
    {
        if (sequence == 0) return string.Empty;
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < CraftStateSync.CopyAttemptTimeoutMs)
        {
            var text = environment.ReadClipboardText(sequence, token);
            if (text.Length != 0) return text;
            await Task.Delay(CraftTimingProfile.Default.ClipboardPollMs, token);
        }
        return string.Empty;
    }

    private static string TruncateText(string text)
    {
        Span<byte> buffer = stackalloc byte[2048];
        Encoding.UTF8.GetEncoder().Convert(text.AsSpan(), buffer, flush: true, out var charsUsed, out _, out _);
        return text[..charsUsed];
    }

    private static DesktopSnapshot ObserveDesktop(ICraftEnvironment environment)
    {
        var time = DateTimeOffset.Now;
        ScreenPoint? cursor = GetCursorPos(out var point) ? point : null;
        var window = GetForegroundWindow();
        uint pid = 0;
        if (window != 0) GetWindowThreadProcessId(window, out pid);
        return new(time, cursor, new($"0x{window.ToInt64():X}", pid, GetProcessName(pid)), environment.IsTargetForeground());
    }

    private static string? GetProcessName(uint pid)
    {
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static string? TrySaveScreen(string path, ScreenPoint? cursor, ICraftEnvironment environment)
    {
        if (cursor is not { } point || !Environment.UserInteractive) return null;
        try
        {
            var bounds = Screen.FromPoint(new Point(point.X, point.Y)).Bounds;
            using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            if (IsBlack(bitmap)) return null;
            WriteNewFile(path, stream => bitmap.Save(stream, ImageFormat.Png));
            return path;
        }
        catch (Exception error)
        {
            LogFailure(environment, "截图不可用", error);
            return null;
        }
    }

    private static bool IsBlack(Bitmap bitmap)
    {
        var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var bits = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var row = new int[bitmap.Width];
            for (var y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                foreach (var pixel in row)
                    if ((pixel & 0x00FFFFFF) != 0) return false;
            }
            return true;
        }
        finally { bitmap.UnlockBits(bits); }
    }

    private static void WriteNewFile(string path, Action<Stream> write)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
                write(stream);
            File.Move(temporary, path);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static void PruneReports(string directory, ICraftEnvironment environment)
    {
        var kept = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").OrderDescending(StringComparer.Ordinal))
        {
            if (!ReportName.IsMatch(Path.GetFileName(path))) continue;
            try
            {
                using var report = JsonDocument.Parse(File.ReadAllText(path));
                var root = report.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("kind", out var kind) ||
                    kind.ValueKind != JsonValueKind.String || kind.GetString() != Kind) continue;
                if (++kept <= KeepCount) continue;

                var png = Path.ChangeExtension(path, ".png");
                if (root.TryGetProperty("screenshot", out var screenshot) && screenshot.ValueKind == JsonValueKind.String &&
                    screenshot.GetString() == Path.GetFileName(png))
                    File.Delete(png);
                File.Delete(path);
            }
            catch (Exception error) { LogFailure(environment, "清理旧停机诊断", error); }
        }
    }

    private static void LogFailure(ICraftEnvironment environment, string stage, Exception error)
    {
        try { environment.Log($"[诊断] {stage}：{error.GetType().Name}: {error.Message}"); }
        catch { /* 诊断日志也可能失败。 */ }
    }

    private static string ReadBuild()
    {
        var version = typeof(StopDiagnostics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var revision = version?.Split('+', 2).ElementAtOrDefault(1);
        return revision is { Length: >= 7 } ? $"{revision[..7]}-diag" : "unknown-diag";
    }

    private sealed record DesktopSnapshot(DateTimeOffset LocalTime, ScreenPoint? Cursor, ForegroundSnapshot Foreground,
        bool IsTargetForeground);

    private sealed record ForegroundSnapshot(string Hwnd, uint Pid, string? ProcessName);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenPoint(int X, int Y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
