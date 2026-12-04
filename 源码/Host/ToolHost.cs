using ShiKe.Services;
using System.Text.Json.Nodes;
using ShiKe.Runtime;
using ShiKe.Themes;
using ShiKe.Tools.Clicker;

namespace ShiKe.Host;

/// <summary>
/// 宿主门面：所有抽屉通过它访问公共服务，不直接引用 Service 实例。
/// 阶段2：注入 8 个服务（Tray 依赖 Window 生命周期，由 App 直接管理）。
/// </summary>
public sealed class ToolHost : IClickerEnvironment, IKeyLoopEnvironment, ICraftEnvironment
{
    private readonly ToolRegistry _registry;
    private CancellationTokenSource _emergencyCts = new();

    public ToolHost(ToolRegistry registry, StorageService? storage = null, NetworkService? network = null)
    {
        _registry = registry;
        Foreground = new ForegroundDetector();
        Hotkeys = new HotkeyManager(Foreground.IsTargetForeground);
        HotkeyCapture = new HotkeyCaptureSession(this);
        // InputSimulator 动态取当前 EmergencyCts（审查 D：Reset 后不再持有旧 CTS）+ 前台检测（审查 B）
        Input = new InputSimulator(() => _emergencyCts, Foreground);
        Storage = storage ?? new StorageService();
        Storage.RegisterToolSections(registry.Tools.Select(tool => tool.Id));
        Notification = new NotificationService();
        Hotkeys.RuntimeErrorOccurred += Notification.ShowError;
        Sound = new SoundService();
        Coordinates = new CoordinateRecorder(Storage);
        Network = network ?? new NetworkService();
    }

    public CancellationTokenSource EmergencyCts => _emergencyCts;
    CancellationToken IAutomationRuntime.EmergencyToken => _emergencyCts.Token;
    void IAutomationRuntime.Log(string message) => Diag.Log(message);
    bool IClickerEnvironment.IsTargetForeground() => Foreground.IsTargetForeground();
    Task IClickerEnvironment.ClickAsync(ClickerMouseButton button, CancellationToken token)
        => button == ClickerMouseButton.Left ? Input.ClickAsync(0, token) : Input.RightClickAsync(0, token);
    void IClickerEnvironment.ReleaseMouseButtons() => Input.ReleaseMouseButtons();
    bool IKeyLoopEnvironment.IsTargetForeground() => Foreground.IsTargetForeground();
    bool IKeyLoopEnvironment.IsSupportedKey(string key)
        => KeyCode.Parse(key) != 0 || MouseButtonKey.TryParse(key, out _);
    Task IKeyLoopEnvironment.PressAndReleaseAsync(string key, CancellationToken token)
        => Input.PressAndReleaseAsync(key, token);
    string ICraftEnvironment.DataDirectory => Storage.DataDir;
    string? ICraftEnvironment.TargetProcess => Foreground.TargetProcess;
    bool ICraftEnvironment.IsShiftHeld => Input.IsShiftHeld;
    bool ICraftEnvironment.IsTargetForeground(CraftInputWindow? window) => Input.IsTargetForeground(window);
    bool ICraftEnvironment.IsKeyDown(ushort virtualKey) => InputSimulator.IsKeyDown(virtualKey);
    Task<ForegroundWaitResult> ICraftEnvironment.WaitForTargetForegroundAsync(CancellationToken token, CraftInputWindow? window)
        => Input.WaitForTargetForegroundAsync(token, window);
    void ICraftEnvironment.ResetCraftClickInterval() => Input.ResetCraftClickInterval();
    Task ICraftEnvironment.ReleaseAllKeysAsync(CancellationToken token) => Input.ReleaseAllKeysAsync(token);
    Task ICraftEnvironment.HoldShiftAsync(CancellationToken token, CraftInputWindow? window) => Input.HoldShiftAsync(token, window);
    Task ICraftEnvironment.ReleaseShiftAsync(CancellationToken token) => Input.ReleaseShiftAsync(token);
    Task ICraftEnvironment.MoveToAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window)
        => Input.MoveToAsync(x, y, settleMs, token, window);
    Task ICraftEnvironment.RightClickAsync(int x, int y, CancellationToken token, CraftInputWindow? window)
        => Input.RightClickAsync(x, y, token, window);
    Task ICraftEnvironment.ShiftClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window, bool exactPosition)
        => Input.ShiftClickAsync(x, y, 0, settleMs, token, window, exactPosition);
    Task ICraftEnvironment.ShiftAltClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window, bool exactPosition)
        => Input.ShiftAltClickAsync(x, y, 0, settleMs, token, window, exactPosition);
    Task ICraftEnvironment.ClickAtExactAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window)
        => Input.ClickAtExactAsync(x, y, settleMs, token, window);
    Task ICraftEnvironment.ControlClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow window)
        => Input.ControlClickAsync(x, y, settleMs, token, window);
    Task<uint> ICraftEnvironment.CopyItemTextAsync(int beforeMs, int afterMs, bool withAlt, bool captureClipboardSequence,
        CancellationToken token, CraftInputWindow? window)
        => Input.CopyItemTextAsync(beforeMs, afterMs, withAlt, captureClipboardSequence, token, window);
    bool ICraftEnvironment.TryClearClipboard(CancellationToken token) => ClipboardHelper.TryClear(token);
    string ICraftEnvironment.ReadClipboardText(uint? sequenceBeforeCopy, CancellationToken token)
        => sequenceBeforeCopy is { } sequence
            ? ClipboardHelper.GetTextWrittenAfter(sequence, token)
            : ClipboardHelper.GetText(token);
    uint ICraftEnvironment.ReadClipboardSequenceNumber() => ClipboardHelper.ReadSequenceNumber();
    void ICraftEnvironment.PlayCompletionSound(string name) => Sound.Play(name);
    void ICraftEnvironment.ShowCompletionNotification(string message) => Notification.Show(message);
    internal bool AutomationSuspendedForUpdate { get; set; }

    /// <summary>宿主级坐标录制热键；由 SettingsTool 读写 host.hotkeys.coordinate。</summary>
    public string CoordinateHotkey { get; set; } = SettingsDefaults.HotkeySetCoord;

    /// <summary>是否在启动后自动检测 PoE 进程；由 SettingsTool 读写 host.auto_detect_poe。</summary>
    public bool AutoDetectPoe { get; set; } = SettingsDefaults.AutoDetectPoe;

    internal AppearanceSettings Appearance { get; set; } = AppearanceSettings.Default;

    /// <summary>当前主题的背景流动速度。</summary>
    public int GradientSpeed
    {
        get => Appearance.SpeedFor(Appearance.Theme);
        internal set => Appearance = Appearance.WithSpeed(value);
    }

    internal AdminStartupSettings AdminStartup { get; set; }

    internal void SaveAdminStartup(AdminStartupSettings settings)
    {
        if (settings == AdminStartup) return;
        Storage.UpdateSettings(root =>
        {
            if (root["host"] is not JsonObject section)
            {
                section = new JsonObject();
                root["host"] = section;
            }
            AdminLaunchPolicy.WriteSettings(section, settings);
        });
        AdminStartup = settings;
    }

    /// <summary>只更新外观字段；保存成功后再修改内存，避免失败时丢失原状态。</summary>
    internal void SaveGradientSpeed(int speed)
    {
        if (speed is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(speed));
        if (speed == GradientSpeed) return;
        SaveAppearance(Appearance.WithSpeed(speed));
    }

    internal void SaveTheme(ThemePreset theme)
    {
        if (Appearance.Theme != theme) SaveAppearance(Appearance with { Theme = theme });
    }

    private void SaveAppearance(AppearanceSettings settings)
    {
        Storage.UpdateSettings(root =>
        {
            if (root["host"] is not JsonObject hostSettings)
            {
                hostSettings = new JsonObject();
                root["host"] = hostSettings;
            }
            settings.Write(hostSettings);
        });
        Appearance = settings;
    }

    /// <summary>
    /// 重置紧急停止令牌。CTS 一旦 Cancel 不可恢复（Python Event.clear() 可重置），
    /// 每次运行前检查并重置，避免"误触一次紧急停止 → 之后所有启动立即失效"。
    /// InputSimulator 每次操作动态获取当前 CTS；已运行工具仍持有本轮链接的取消令牌。
    /// </summary>
    public void ResetEmergencyStop()
    {
        _emergencyCts = new();
    }

    public InputSimulator Input { get; }
    public HotkeyManager Hotkeys { get; }
    internal HotkeyCaptureSession HotkeyCapture { get; }
    public ForegroundDetector Foreground { get; }
    public StorageService Storage { get; }
    public NotificationService Notification { get; }
    public SoundService Sound { get; }
    public CoordinateRecorder Coordinates { get; }
    public NetworkService Network { get; }
    public ToolStatusStore Statuses { get; } = new();

    /// <summary>已注册的全部抽屉。</summary>
    public IReadOnlyList<ITool> RegisteredTools => _registry.Tools;

    /// <summary>触发全局紧急停止（所有链接此 token 的后台 Task 自动停止）。</summary>
    public void TriggerEmergencyStop() => EmergencyCts.Cancel();

    /// <summary>
    /// 汇总全部工具热键和宿主级坐标录制热键。启动注册与设置页重注册必须共用此入口，
    /// 防止两处热键清单逐渐漂移。
    /// </summary>
    public IReadOnlyList<HotkeyRequest> BuildHotkeyRequests()
    {
        if (AutomationSuspendedForUpdate) return [];
        var enabledTools = RegisteredTools
            .Where(tool => tool is not IEnableableTool enableable || enableable.IsEnabled)
            .ToList();
        var requests = enabledTools.SelectMany(tool => tool.GetHotkeyRequests()).ToList();
        if (enabledTools.Any(tool => tool is ICoordinateProvider))
        {
            requests.Add(new HotkeyRequest
            {
                Key = CoordinateHotkey,
                DisplayName = "坐标录制",
                CheckForeground = false,
                Mode = HotkeyMode.Toggle,
                Handler = Coordinates.OnRecordHotkey,
            });
        }
        return requests.Where(request => !string.IsNullOrWhiteSpace(request.Key)).ToList();
    }
}
