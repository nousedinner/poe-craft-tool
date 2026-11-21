using ShiKe.Runtime;

namespace ShiKe.Services;

/// <summary>
/// 洗装所需的前台、输入、剪贴板和通知能力。桌面宿主负责实现系统操作。
/// </summary>
public interface ICraftEnvironment : IAutomationRuntime
{
    string DataDirectory { get; }
    string? TargetProcess { get; }
    bool IsShiftHeld { get; }
    bool IsTargetForeground();
    bool IsKeyDown(ushort virtualKey);
    Task<ForegroundWaitResult> WaitForTargetForegroundAsync(CancellationToken token);
    void ResetCraftClickInterval();
    Task ReleaseAllKeysAsync(CancellationToken token);
    Task HoldShiftAsync(CancellationToken token);
    Task ReleaseShiftAsync(CancellationToken token);
    Task MoveToAsync(int x, int y, int settleMs, CancellationToken token);
    Task RightClickAsync(int x, int y, CancellationToken token);
    Task ShiftClickAsync(int x, int y, int settleMs, CancellationToken token);
    Task ShiftAltClickAsync(int x, int y, int settleMs, CancellationToken token);
    Task ClickAtExactAsync(int x, int y, int settleMs, CancellationToken token);
    Task<uint> CopyItemTextAsync(int beforeMs, int afterMs, bool withAlt, bool captureClipboardSequence, CancellationToken token);
    bool TryClearClipboard(CancellationToken token);
    string ReadClipboardText(uint? sequenceBeforeCopy, CancellationToken token);
    uint ReadClipboardSequenceNumber();
    void PlayCompletionSound(string name);
    void ShowCompletionNotification(string message);
}
