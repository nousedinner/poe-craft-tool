using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using ShiKe.Host;
using ShiKe.Services;

namespace ShiKe.Tools.Hideout;

/// <summary>
/// 一键回城抽屉（阶段4 实装）。
/// - 热键声明：F2（Toggle, CheckForeground=true，由公共热键层拦截并在抽屉内二次防护）
/// - 行为：对齐 Python _execute_hideout（main.py:26-35）：
///   Enter → sleep(0.1s) → 输入 /hideout → Enter
/// - 存储：hideout 节 {enabled, hotkey}，默认 false / F2（storage.py:123-124）
/// </summary>
public sealed partial class HideoutTool : ITool, IEnableableTool
{
    private ToolHost? _host;
    private HideoutPage? _page;
    private bool _enabled;
    private string _hotkey = "F2";
    private string _command = SettingsDefaults.HideoutCommand;
    private readonly object _operationGate = new();
    private CancellationTokenSource? _operationCts;
    private Task? _operationTask;

    public string Id => "hideout";
    public string Name => "一键回城";
    public string IconKey => "hideout";

    public bool IsEnabled => _enabled;
    public string Hotkey => _hotkey;
    public string Command => _command;
    internal bool ShutdownCompleted { get { lock (_operationGate) return _operationTask?.IsCompleted ?? true; } }

    public void Initialize(ToolHost host)
    {
        _host = host;
    }

    public FrameworkElement CreatePage() => _page ??= new HideoutPage(this);

    public void OnActivate() { }

    public void OnDeactivate() { }

    public void OnShutdown()
    {
        Task? task;
        lock (_operationGate)
        {
            _operationCts?.Cancel();
            task = _operationTask;
        }
        if (task is null) return;
        try
        {
            if (!task.Wait(TimeSpan.FromSeconds(1)))
                Diag.Log("[回城] OnShutdown: 1 秒内未完成关闭");
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException)) { }
    }

    /// <summary>F2 一键回城（Toggle；公共热键层检查前台，抽屉保留二次防护）。</summary>
    public IReadOnlyList<HotkeyRequest> GetHotkeyRequests() => [new HotkeyRequest
    {
        Key = _hotkey,
        DisplayName = "一键回城",
        CheckForeground = true,
        Mode = HotkeyMode.Toggle,
        Handler = OnHotkey,
    }];

    private void OnHotkey()
    {
        if (_host is null || !_enabled)
        {
            Diag.Log($"[回城] OnHotkey: 忽略, host={_host != null}, enabled={_enabled}");
            return;
        }

        // 前台检查（对齐 Python _check_foreground：目标进程不在前台 → 静默忽略，不弹窗）
        if (string.IsNullOrWhiteSpace(_host.Foreground.TargetProcess))
        {
            Diag.Log("[回城] OnHotkey: 未配置目标进程，静默忽略");
            return;
        }
        if (!_host.Foreground.IsTargetForeground())
        {
            var current = ForegroundDetector.GetForegroundProcessName();
            Diag.Log($"[回城] OnHotkey: 前台检查失败, TargetProcess={_host.Foreground.TargetProcess}, 当前前台={current ?? "(null)"}");
            return;
        }

        // 旧文件或外部编辑可能绕过设置页校验；发送输入前再次检查命令。
        if (ValidateCommand(_command) is { } commandError)
        {
            _host.Notification.ShowError(commandError);
            return;
        }
        Diag.Log("[回城] OnHotkey: 执行回城");
        lock (_operationGate)
        {
            if (_operationTask is { IsCompleted: false })
            {
                Diag.Log("[回城] OnHotkey: 上一次操作仍在执行，忽略重复触发");
                return;
            }
            _operationCts?.Dispose();
            if (_host.EmergencyCts.IsCancellationRequested)
                _host.ResetEmergencyStop(); // 与其他工具一致：紧急停止后，下一次合法触发可重新运行。
            _operationCts = CancellationTokenSource.CreateLinkedTokenSource(_host.EmergencyCts.Token);
            _operationTask = ExecuteHideoutAsync(_command, _operationCts.Token);
        }
    }

    /// <summary>执行一键回城：Enter → 0.1s → 命令 → Enter；取消静默，真实输入错误置顶提示。</summary>
    private async Task ExecuteHideoutAsync(string command, CancellationToken token)
    {
        var finalStatus = "回城命令已发送";
        try
        {
            _host!.Statuses.Report(Id, "正在输入回城命令", true);
            await _host.Input.SendChatCommandAsync(command, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            finalStatus = "回城已取消";
            Diag.Log("[回城] ExecuteHideout: 已取消");
        }
        catch (InputSimulationException ex)
        {
            finalStatus = ex.Message;
            Diag.Log($"[回城] ExecuteHideout 失败: {ex}");
            _host?.Notification.ShowError(finalStatus);
        }
        catch (Exception ex)
        {
            finalStatus = "回城输入失败";
            Diag.Log($"[回城] ExecuteHideout 失败: {ex.GetType().Name}: {ex.Message}");
            _host?.Notification.ShowError($"一键回城执行失败：{ex.Message}");
        }
        finally { _host?.Statuses.Report(Id, finalStatus, false); }
    }

    /// <summary>页面开关调用：更新启用状态并立即保存。</summary>
    public ToolEnablementResult SetEnabled(bool enabled)
    {
        if (_host is null) return ToolEnablementResult.Fail("一键回城尚未初始化");
        var result = ToolEnablement.TryApply(_host, this, enabled, value => _enabled = value, CancelCurrentOperation, SaveNow);
        if (result.Success)
        {
            _page?.RefreshFromTool();
        }
        return result;
    }

    private void CancelCurrentOperation()
    {
        lock (_operationGate) _operationCts?.Cancel();
    }

    public void SetCommand(string command)
        => SetCommand(command, SaveNow);

    internal void SetCommand(string command, Action saveSettings)
    {
        var validationError = ValidateCommand(command);
        if (validationError is not null) throw new ArgumentException(validationError, nameof(command));
        var previous = _command;
        _command = string.IsNullOrWhiteSpace(command) ? SettingsDefaults.HideoutCommand : command.Trim();
        try { saveSettings(); }
        catch
        {
            _command = previous;
            throw;
        }
    }

    internal static string? ValidateCommand(string command)
        => command.Any(char.IsControl) ? "回城命令不能包含换行或其他控制字符"
            : command.Length > 200 ? "回城命令不能超过 200 个字符" : null;

    /// <summary>Settings 页批量应用时使用；持久化由 SettingsTool 统一原子完成。</summary>
    internal void ApplySharedSettings(bool enabled, string hotkey, string command)
    {
        _enabled = enabled;
        _hotkey = hotkey.Trim();
        _command = string.IsNullOrWhiteSpace(command) ? SettingsDefaults.HideoutCommand : command.Trim();
        _page?.RefreshFromTool();
    }

    private void SaveNow()
    {
        if (_host is null) return;
        _host.Storage.UpdateSettings(settings => settings["hideout"] = new JsonObject
        {
            ["enabled"] = _enabled,
            ["hotkey"] = _hotkey,
            ["command"] = _command,
        });
    }

    public void LoadSettings(JsonElement section)
    {
        if (section.TryGetProperty("enabled", out var e) &&
            (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False))
            _enabled = e.GetBoolean();
        _hotkey = HotkeySetting.Read(section, "hotkey", _hotkey);
        if (section.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(command.GetString()))
            _command = command.GetString()!.Trim();
    }

    public void SaveSettings(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteBoolean("enabled", _enabled);
        writer.WriteString("hotkey", _hotkey);
        writer.WriteString("command", _command);
        writer.WriteEndObject();
    }
}
