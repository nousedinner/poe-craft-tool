namespace ShiKe.Services;

internal readonly record struct TargetWindowIdentity(nint Handle, uint ProcessId);

/// <summary>记录原击的前台窗口。恢复输入必须继续发送到同一窗口。</summary>
public sealed class CraftInputWindow
{
    internal const string LostForegroundMessage = "无法确认原游戏窗口仍在前台。请切回原游戏窗口后重新启动任务。";
    private TargetWindowIdentity? _original;

    internal bool Recovery { get; private set; }
    internal bool LostForeground { get; private set; }
    internal int ClicksSent { get; private set; }

    internal bool Check(TargetWindowIdentity? current, bool startingClick = false)
    {
        if (_original is { } original && current != original) LostForeground = true;
        if (Recovery && (_original is null || LostForeground)) return false;
        if (startingClick) _original ??= current;
        return current.HasValue;
    }

    internal void StartRecovery() => Recovery = true;
    internal void ClickSent() => ClicksSent++;
}
