using ShiKe.Services;

namespace ShiKe.Host;

/// <summary>录制页面共用的全局热键会话，只在宿主 UI 线程上调用。</summary>
internal sealed class HotkeyCaptureSession(ToolHost host)
{
    private ITool? _owner;

    internal bool IsActive => _owner is not null;
    internal bool IsOwnedBy(ITool tool) => ReferenceEquals(_owner, tool);

    internal string? TryBegin(ITool tool, string action)
    {
        if (IsOwnedBy(tool)) return null;
        if (_owner is not null)
            return $"「{_owner.Name}」正在录制按键，请先完成或取消录制。";
        if (ToolCapabilities.RunningToolsMessage(host, action) is { } running) return running;

        host.Hotkeys.UnregisterAll();
        _owner = tool;
        Diag.Log($"[按键录制] {tool.Name}开始录制，已暂停全局热键");
        return null;
    }

    internal IReadOnlyList<string> End(ITool tool, bool notify = false, bool hotkeysAlreadyRegistered = false)
    {
        if (!IsOwnedBy(tool)) return [];

        IReadOnlyList<string> issues;
        try
        {
            issues = hotkeysAlreadyRegistered ? [] : host.Hotkeys.ReRegister(host.BuildHotkeyRequests());
            _owner = null;
        }
        catch (Exception error)
        {
            // 注册器异常时保留会话归属，取消、切页等后续出口仍可重试恢复。
            issues = [$"恢复热键时发生异常：{error.Message}"];
        }

        Diag.Log(issues.Count == 0
            ? $"[按键录制] {tool.Name}结束录制，已恢复全局热键"
            : $"[按键录制] {tool.Name}恢复热键失败：" + string.Join(" | ", issues));
        if (notify && issues.Count > 0)
            host.Notification.ShowError("录制结束后恢复全局热键失败：\n" + string.Join("\n", issues));
        return issues;
    }
}
