using System.Windows;
using ShiKe.Services;

namespace ShiKe.Tools.Craft;

internal sealed partial class CraftRun
{
    private int _batchSlot;
    private int _completedMaps;
    private int _skippedMaps;
    private int _stashedMaps;
    private int _nonMapSlots;
    private int _unreadSlots;

    internal string? BatchCompletionMessage { get; private set; }

    private string BatchTotals =>
        $"达标 {_completedMaps} 张，跳过 {_skippedMaps} 张，非地图 {_nonMapSlots} 格，未读到物品 {_unreadSlots} 格" +
        (Request.StashMaps ? $"，存仓复查通过 {_stashedMaps} 张" : "");

    private string WithBatchProgress(string text) => _batchSlot > 0
        ? $"整包 {_batchSlot}/{MapBackpack.CellCount} 格 · 达标 {_completedMaps} 张 · {text}"
        : text;

    internal string DescribeFailure(string text) => _batchSlot > 0
        ? $"整包在第 {_batchSlot}/{MapBackpack.CellCount} 格停止（{BatchTotals}）。{text}"
        : text;

    private async Task MapBatchAsync(CraftInputWindow window, CancellationToken token)
    {
        var backpack = new MapBackpack(Request.Coordinates[CraftSlot.MapBackpackFirst],
            Request.Coordinates[CraftSlot.MapBackpackLast]);
        await AwaitForegroundAsync(token, window);
        ReportStatus($"启动整包洗地图（{MapStrategyLabel}）…", force: true);

        for (var index = 0; index < MapBackpack.CellCount; index++)
        {
            _batchSlot = index + 1;
            MatchCount = 0;
            ReportStatus("正在读取背包…");
            var target = backpack.CellAt(index);
            var item = await ProbeMapSlotAsync(target, window, token);
            if (item is null)
            {
                _unreadSlots++;
                continue;
            }
            if (!item.Parsed.IsMap)
            {
                _nonMapSlots++;
                continue;
            }

            var clicksBefore = UseCount;
            var completed = false;
            Measurement.RecordBaseline(item.Text);
            try
            {
                await WashMapAsync(item, target, token);
                completed = true;
                _completedMaps++;
            }
            catch (CraftRunException error) when (error.ItemIncompatible && UseCount == clicksBefore)
            {
                _skippedMaps++;
                _environment.Log($"[整包洗地图] 第 {_batchSlot} 格跳过：{error.Message}");
                ReportStatus(error.Message);
            }
            finally { Measurement.EndItem(); }

            if (_activeCurrency is not null || completed && Request.StashMaps)
            {
                await _environment.ReleaseAllKeysAsync(token);
                _activeCurrency = null;
                _activeCurrencyCoordinate = default;
            }

            if (completed && Request.StashMaps)
            {
                ReportStatus("正在存仓…");
                await StashMapAsync(target, window, token);
                _stashedMaps++;
            }
        }

        await AwaitForegroundAsync(token, window);
        var hint = _unreadSlots == MapBackpack.CellCount ? "。请核对背包坐标和复制快捷键" : "";
        BatchCompletionMessage = $"整包遍历完成。{BatchTotals}{hint}。";
        OnSuccess(token);
    }

    private async Task<CraftItemSnapshot?> ProbeMapSlotAsync(Point target, CraftInputWindow window, CancellationToken token)
    {
        _copyPreference?.BeginItemRead();
        var first = await CopyBackpackSlotOnceAsync(target, window, token);
        var item = first.Text is { } text ? CreateItemSnapshot(text) : null;
        var needsAdvancedText = item?.Parsed is
            { IsMap: true, Rarity: ItemRarity.Rare, IsCorrupted: false, IsUnidentified: false, ExplicitAffixCount: 0 }
            && _copyPreference?.IsTryingAlternate(shiftHeld: false, isBaseline: true) == true;
        if (item is not null && !needsAdvancedText) return item;

        // 空格和短暂未复制都可能无新文本。每格最多两次探测，点击后的观察预算由洗练流程负责。
        await Task.Delay(CraftStateSync.RetryBackoffMs, token);
        var retry = await CopyBackpackSlotOnceAsync(target, window, token);
        return retry.Text is { } latest ? CreateItemSnapshot(latest) : item;
    }

    private async Task StashMapAsync(Point target, CraftInputWindow window, CancellationToken token)
    {
        await _environment.ControlClickAsync((int)target.X, (int)target.Y, Timing.ItemMovementMs, token, window);
        await Task.Delay(Timing.FirstWaitMs(Request.DelayMs), token);

        // 只点击一次。连续两次没有新写入作为原格已清空的依据，给延迟移出的地图留一次复查。
        _copyPreference?.BeginItemRead();
        var previousEmpty = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) await Task.Delay(CraftStateSync.RetryBackoffMs, token);
            var copy = await CopyBackpackSlotOnceAsync(target, window, token);
            var empty = !copy.HasNewData;
            if (empty && previousEmpty) return;
            previousEmpty = empty;
        }
        throw new CraftRunException("未能确认达标地图已移出背包。请核对仓库是否打开、是否有足够空间，再检查当前格。");
    }

    private Task<CopyAttempt> CopyBackpackSlotOnceAsync(Point target, CraftInputWindow window, CancellationToken token)
        => TryCopyClipboardOnceAsync(target, isBaseline: true, token, window, requireSequence: true, requireClipboard: true);
}
