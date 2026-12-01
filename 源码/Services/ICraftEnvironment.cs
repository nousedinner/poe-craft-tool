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
    bool IsTargetForeground(CraftInputWindow? window = null);
    bool IsKeyDown(ushort virtualKey);
    Task<ForegroundWaitResult> WaitForTargetForegroundAsync(CancellationToken token, CraftInputWindow? window = null);
    void ResetCraftClickInterval();
    Task ReleaseAllKeysAsync(CancellationToken token);
    Task HoldShiftAsync(CancellationToken token, CraftInputWindow? window = null);
    Task ReleaseShiftAsync(CancellationToken token);
    Task MoveToAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null);
    Task RightClickAsync(int x, int y, CancellationToken token, CraftInputWindow? window = null);
    Task ShiftClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null, bool exactPosition = false);
    Task ShiftAltClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null, bool exactPosition = false);
    Task ClickAtExactAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null);
    Task ControlClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow window);
    Task<uint> CopyItemTextAsync(int beforeMs, int afterMs, bool withAlt, bool captureClipboardSequence,
        CancellationToken token, CraftInputWindow? window = null);
    bool TryClearClipboard(CancellationToken token);
    string ReadClipboardText(uint? sequenceBeforeCopy, CancellationToken token);
    uint ReadClipboardSequenceNumber();
    void PlayCompletionSound(string name);
    void ShowCompletionNotification(string message);
}
