namespace ShiKe.Services;

internal readonly record struct TargetWindowIdentity(nint Handle, uint ProcessId);

/// <summary>记录原击或整包启动时的前台窗口，用于校验后续输入。</summary>
public sealed class CraftInputWindow
{
    internal const string LostForegroundMessage = "无法确认原游戏窗口仍在前台。请切回原游戏窗口后重新启动任务。";
    private TargetWindowIdentity? _original;

    internal bool Recovery { get; private set; }
    internal bool PinToFirstTarget { get; init; }
    internal bool StopOnForegroundLoss => PinToFirstTarget || Recovery;
    internal bool LostForeground { get; private set; }
    internal int ClicksSent { get; private set; }

    internal bool Check(TargetWindowIdentity? current, bool startingClick = false)
    {
        if (PinToFirstTarget) _original ??= current;
        if (_original is { } original && current != original) LostForeground = true;
        if (StopOnForegroundLoss && (_original is null || LostForeground)) return false;
        if (startingClick) _original ??= current;
        return current.HasValue;
    }

    internal CraftInputWindow ForNextStep() => new()
    {
        _original = this._original,
        PinToFirstTarget = this.PinToFirstTarget,
        LostForeground = this.LostForeground,
    };

    internal void StartRecovery() => Recovery = true;
    internal void ClickSent() => ClicksSent++;
}
