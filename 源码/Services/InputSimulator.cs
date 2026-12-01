using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace ShiKe.Services;

/// <summary>
/// 输入模拟（SendInput 封装，对齐 Python 版 auto_operator.py 时序）。
/// - 所有等待用 Task.Delay(ms, token) 可中断
/// - 紧急停止：每次输入前检查光标 ≤(1,1) → EmergencyCts.Cancel()（对应 Python FAILSAFE）
/// - Shift 的管理（HoldShift/ReleaseShift/ReleaseAllKeys）由引擎层控制（铁律：Shift 全程按住，
///   改造循环内不释放；ShiftClick 只是带 ±10px 偏移的拆分点击，自身不按/放 Shift）
/// - 用户配置的 delay 表示相邻两次“对装备左键点击”的目标最小间隔；
///   通货右键和剪贴板复制使用各自固定的必要等待，不再叠加 delay 倍数。
/// </summary>
public sealed class InputSimulator
{
    private readonly Func<CancellationTokenSource> _emergencyCtsProvider;
    private readonly ForegroundDetector _foreground;
    private readonly object _craftTimingGate = new();
    private long _lastCraftClickTimestamp;

    public InputSimulator(Func<CancellationTokenSource> emergencyCtsProvider, ForegroundDetector foreground)
    {
        _emergencyCtsProvider = emergencyCtsProvider;
        _foreground = foreground;
    }

    // ── Win32 常量 ──
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    /// <summary>
    /// 按下与抬起之间的保持时间。沿用原键盘路径的 10ms：太短会让按帧轮询的输入漏掉这次按下。
    /// 键盘键与鼠标侧键共用同一数值，避免同一语义出现两个魔法数字。
    /// </summary>
    private const int PressHoldMs = 10;

    // ── Win32 结构体（Sequential 布局让 CLR 自动处理64位对齐）──

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    /// <summary>
    /// INPUT union — Sequential 布局让 CLR 自动处理64位对齐填充。
    /// 旧版用 Explicit+FieldOffset(4) 在64位上结构体大小错误，导致 SendInput 读到垃圾数据。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUT_UNION union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_UNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    // ── Win32 API ──

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    internal static bool IsKeyDown(ushort virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    // ── 紧急停止（对应 Python FAILSAFE：光标到屏幕角落 = 强制停止）──

    private void CheckEmergencyStop()
    {
        if (GetCursorPos(out var pt) && pt.X <= 1 && pt.Y <= 1)
        {
            Diag.Log($"[输入] 紧急停止触发: 光标位于 ({pt.X}, {pt.Y})");
            _emergencyCtsProvider().Cancel();
            throw new OperationCanceledException("紧急停止：光标已移到屏幕角落 (≤1,1)");
        }
    }

    private void CheckClickerSafetyStop()
    {
        if (!GetCursorPos(out var pt) || !IsInClickerSafetyZone(pt.X, pt.Y)) return;
        Diag.Log($"[输入] 连点器安全停止触发: 光标位于 ({pt.X}, {pt.Y})");
        _emergencyCtsProvider().Cancel();
        throw new OperationCanceledException("连点器安全停止：光标进入主屏左上角 100×200 区域");
    }

    public static bool IsInClickerSafetyZone(int x, int y)
        => x is >= 0 and <= 100 && y is >= 0 and <= 200;

    /// <summary>
    /// 等待目标进程回到前台（对齐 Python _interruptible_sleep 的前台检查）。
    /// TargetProcess 为空时 fail-closed，禁止向未知窗口发送输入。
    /// </summary>
    private readonly object _modifierGate = new();
    private bool _shiftHeld;
    private const string CursorPositionFailureMessage = "鼠标定位失败。请核对录制坐标和游戏与拾刻的运行权限。";
    private const string ShiftNotHeldMessage = "拾刻未保持 Shift。请重新启动任务。";

    internal bool IsShiftHeld
    {
        get { lock (_modifierGate) return _shiftHeld; }
    }

    private void SetShiftHeld(bool value)
    {
        lock (_modifierGate) _shiftHeld = value;
    }

    /// <summary>
    /// 等待目标进程回到前台。若等待开始时由本服务保持着 Shift，则先释放，
    /// 防止用户切到桌面后触发 Shift+任务栏点击等系统级副作用。
    /// Shift 不在这里盲目恢复：CraftEngine 必须先重新右键选择当前通货，再恢复 Shift。
    /// </summary>
    public Task<ForegroundWaitResult> WaitForTargetForegroundAsync(CancellationToken token)
        => WaitForTargetForegroundAsync(token, null);

    internal bool IsTargetForeground(CraftInputWindow? window, bool startingClick = false)
        => window is null ? _foreground.IsTargetForeground() : window.Check(_foreground.ReadTargetWindow(), startingClick);

    internal async Task<ForegroundWaitResult> WaitForTargetForegroundAsync(CancellationToken token, CraftInputWindow? window)
    {
        token.ThrowIfCancellationRequested();
        if (window is { StopOnForegroundLoss: true })
        {
            if (!IsTargetForeground(window)) throw new InputSimulationException(CraftInputWindow.LostForegroundMessage);
            return default;
        }
        if (string.IsNullOrWhiteSpace(_foreground.TargetProcess))
            throw InputFailed("等待前台时未设置目标游戏进程", ForegroundDetector.UnconfiguredTargetMessage);
        if (IsTargetForeground(window)) return default;

        var restoreShift = IsShiftHeld;
        if (restoreShift)
        {
            Diag.Log("[输入] 前台离开游戏，临时释放 Shift");
            ReleaseKeyOrThrow(KeyCode.Shift, "前台暂停时释放 Shift", "Shift");
            SetShiftHeld(false);
            await Task.Delay(50, CancellationToken.None);
        }

        Diag.Log($"[输入] AwaitForeground: 等待前台切换至 {_foreground.TargetProcess}");
        while (!IsTargetForeground(window))
            await Task.Delay(200, token);
        Diag.Log("[输入] AwaitForeground: 前台已切换");

        return new ForegroundWaitResult(Waited: true, ShiftWasHeld: restoreShift);
    }

    private Task EnsureForegroundForInputAsync(CancellationToken token)
        => EnsureForegroundForInputAsync(token, null);

    private async Task EnsureForegroundForInputAsync(CancellationToken token, CraftInputWindow? window)
    {
        var result = await WaitForTargetForegroundAsync(token, window);
        if (result.ShiftWasHeld)
            throw InputFailed("等待前台时已释放 Shift", "切换窗口时，拾刻已松开 Shift。请重新启动任务。");
    }

    /// <summary>发送鼠标事件。返回 true=SendInput 报告成功。</summary>
    private static bool SendMouse(uint flags) => SendMouse(flags, 0);

    /// <summary>
    /// 发送鼠标事件。侧键（XBUTTON）的键号写在 <c>MOUSEINPUT.mouseData</c> 的**低字**
    /// （XBUTTON1 = 1、XBUTTON2 = 2）；钩子上报走的 <c>MSLLHOOKSTRUCT.mouseData</c> 才是高字，
    /// 两套编码不能互换，换算统一走 <see cref="MouseButtonKey"/>。
    /// </summary>
    private static bool SendMouse(uint flags, uint mouseData)
    {
        Updates.UpdateAcceptanceContext.ForbidNativeOperation("SendInput(mouse)");
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            union = new INPUT_UNION { mi = new MOUSEINPUT { mouseData = mouseData, dwFlags = flags, dwExtraInfo = 0 } }
        };
        var sent = SendInput(1, [input], Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            Diag.Win32Error($"SendInput(mouse=0x{flags:X4},data=0x{mouseData:X})", Marshal.GetLastWin32Error());
            return false;
        }
        return true;
    }

    private static void SendMouseOrThrow(uint flags, string action) => SendMouseOrThrow(flags, 0, action);

    private static void SendMouseOrThrow(uint flags, uint mouseData, string action)
    {
        if (!SendMouse(flags, mouseData))
            throw InputFailed(action, "鼠标输入发送失败。请核对游戏与拾刻的运行权限。");
    }

    /// <summary>
    /// 发送键盘扫描码事件。游戏用 DirectInput/Raw Input 时扫描码兼容性更好。
    /// </summary>
    private static bool SendKey(ushort vk, bool up)
    {
        Updates.UpdateAcceptanceContext.ForbidNativeOperation("SendInput(key)");
        var scan = (ushort)MapVirtualKey(vk, 0); // MAPVK_VK_TO_VSC
        var description = DescribeKeyboardInput(vk, up, scan);
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            union = new INPUT_UNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = description.ScanCode,
                    dwFlags = description.Flags,
                    dwExtraInfo = 0,
                }
            }
        };
        var sent = SendInput(1, [input], Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            Diag.Win32Error($"SendInput(key=0x{vk:X2},scan=0x{scan:X2},up={up})", Marshal.GetLastWin32Error());
            return false;
        }
        return true;
    }

    /// <summary>纯发送描述：同一基础扫描码通过扩展标志区分导航区、Windows键与小键盘。</summary>
    internal static (ushort ScanCode, uint Flags) DescribeKeyboardInput(ushort vk, bool up, ushort mappedScanCode)
    {
        // MAPVK_VK_TO_VSC 在部分键盘布局中不返回 E0 前缀，不能只靠扫描码高字节判断。
        var extended = vk is >= 0x21 and <= 0x28 // PageUp/PageDown/End/Home/方向键
            or 0x2D or 0x2E                    // Insert/Delete
            or 0x5B or 0x5C or 0x5D            // 左/右 Windows 与菜单键
            or 0x6F or 0x90                    // 小键盘除号、NumLock
            or 0xA3 or 0xA5;                   // 右 Ctrl/Alt
        var flags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0) |
                    (extended ? KEYEVENTF_EXTENDEDKEY : 0);
        return ((ushort)(mappedScanCode & 0xFF), flags);
    }

    private static void PressKeyOrThrow(ushort vk, string action, bool copying = false)
    {
        if (!SendKey(vk, up: false))
            throw InputFailed(action, copying
                ? "复制快捷键发送失败。请核对运行权限，并检查复制快捷键是否冲突。"
                : "按键输入发送失败。请核对游戏与拾刻的运行权限。");
    }

    private static void ReleaseKeyOrThrow(ushort vk, string action, string keys, bool copying = false)
    {
        if (!SendKey(vk, up: true))
            throw KeyReleaseFailed(action, keys, copying);
    }

    private static InputSimulationException KeyReleaseFailed(string action, string keys, bool copying = false)
        => InputFailed(action, $"按键释放失败。请将 {keys} 分别按下再松开，然后重试。" +
                               (copying ? "请检查复制快捷键是否冲突。" : ""));

    private static InputSimulationException InputFailed(string action, string message)
    {
        Diag.Log($"[输入] action={action}, result=failed");
        return new InputSimulationException(message);
    }

    // ── 基础操作 ──

    /// <summary>移动到坐标并等 0.03s（Python _move_to）。</summary>
    public Task MoveToAsync(int x, int y, CancellationToken token)
        => MoveToAsync(x, y, 30, token);

    internal async Task MoveToAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null)
    {
        if (window is { StopOnForegroundLoss: true }) await EnsureForegroundForInputAsync(token, window);
        token.ThrowIfCancellationRequested();
        Updates.UpdateAcceptanceContext.ForbidNativeOperation("SetCursorPos");
        CheckEmergencyStop();
        if (!SetCursorPos(x, y))
        {
            var error = Marshal.GetLastWin32Error();
            Diag.Win32Error($"SetCursorPos({x},{y})", error);
            throw InputFailed($"移动鼠标到 ({x}, {y})", CursorPositionFailureMessage);
        }
        await Task.Delay(settleMs, token);
    }

    /// <summary>右键：MoveTo → 右键（down→0.02s→up）。
    /// down/up 间等待不可取消（防右键残留）。</summary>
    public Task RightClickAsync(int x, int y, int _, CancellationToken token)
        => RightClickAsync(x, y, token, null);

    internal async Task RightClickAsync(int x, int y, CancellationToken token, CraftInputWindow? window)
    {
        await EnsureForegroundForInputAsync(token, window);
        await InputSendBoundary.WaitThenSendAsync(MoveToAsync(x, y, 30, token, window),
            () => IsTargetForeground(window), CheckEmergencyStop,
            () => SendMouseOrThrow(MOUSEEVENTF_RIGHTDOWN, "鼠标右键按下"), token);
        try { await Task.Delay(20, CancellationToken.None); }
        finally { SendMouseOrThrow(MOUSEEVENTF_RIGHTUP, "鼠标右键抬起"); }
    }

    /// <summary>
    /// Shift+点击（Shift 已由外层按住）：±10px 随机偏移 → 等待点击间隔 → down → 0.02s → up。
    /// </summary>
    public Task ShiftClickAsync(int x, int y, int delayMs, CancellationToken token)
        => ShiftClickAsync(x, y, delayMs, 30, token);

    internal Task ShiftClickAsync(int x, int y, int delayMs, int settleMs, CancellationToken token, CraftInputWindow? window = null,
        bool exactPosition = false)
    {
        return SendCraftMouseClickAsync(PrepareCraftClickAsync(x, y, delayMs, settleMs, token, window, exactPosition), token, window);
    }

    /// <summary>常驻改造/点金并保持 Shift 时，用 Alt 临时点击配对通货；返回前必释放 Alt。</summary>
    internal async Task ShiftAltClickAsync(int x, int y, int delayMs, int settleMs, CancellationToken token, CraftInputWindow? window = null,
        bool exactPosition = false)
    {
        if (!IsShiftHeld)
            throw InputFailed("准备快捷通货时未保持 Shift", ShiftNotHeldMessage);
        await PrepareCraftClickAsync(x, y, delayMs, settleMs, token, window, exactPosition);
        await EnsureForegroundForInputAsync(token, window);
        if (!IsShiftHeld)
            throw InputFailed("按下快捷通货前未保持 Shift", ShiftNotHeldMessage);

        await CraftAltClick.RunAsync(
            () => PressCraftKey(KeyCode.Alt, "快捷通货的 Alt 按下", token, window),
            () => ReleaseKeyOrThrow(KeyCode.Alt, "快捷通货的 Alt 释放", "Alt"),
            async clickToken =>
            {
                clickToken.ThrowIfCancellationRequested();
                // Alt 已按下时不长时间等待前台，退出本次动作以免在桌面残留。
                var inForeground = IsTargetForeground(window);
                if (!inForeground || !IsShiftHeld)
                    throw InputFailed("快捷通货期间游戏失去前台或 Shift 已释放",
                        inForeground ? ShiftNotHeldMessage : InputSendBoundary.ForegroundCheckFailureMessage);
                CheckEmergencyStop();
                await SendCraftMouseClickAsync(Task.CompletedTask, clickToken, window);
            }, Task.Delay, token);
    }

    private async Task PrepareCraftClickAsync(int x, int y, int delayMs, int settleMs, CancellationToken token,
        CraftInputWindow? window, bool exactPosition)
    {
        await MoveCursorForCraftAsync(x, y, settleMs, jitter: !exactPosition, token, window);
        await WaitForCraftClickIntervalAsync(delayMs, token);
        CheckEmergencyStop();
    }

    /// <summary>
    /// 把光标放到工艺点击目标上。装备位置用 ±10px 抖动；
    /// 庄园工艺按钮是小按钮，必须 jitter:false 按录制坐标原样落点。
    /// </summary>
    private async Task MoveCursorForCraftAsync(int x, int y, int settleMs, bool jitter, CancellationToken token, CraftInputWindow? window)
    {
        Updates.UpdateAcceptanceContext.ForbidNativeOperation("SetCursorPos(craft)");
        await EnsureForegroundForInputAsync(token, window);
        var targetX = jitter ? x + Random.Shared.Next(-10, 11) : x;
        var targetY = jitter ? y + Random.Shared.Next(-10, 11) : y;
        CheckEmergencyStop();
        if (!SetCursorPos(targetX, targetY))
        {
            var error = Marshal.GetLastWin32Error();
            Diag.Win32Error($"SetCursorPos({targetX},{targetY})", error);
            throw InputFailed($"移动鼠标到 ({x}, {y})", CursorPositionFailureMessage);
        }
        await Task.Delay(settleMs, token);
    }

    private async Task SendCraftMouseClickAsync(Task preparation, CancellationToken token, CraftInputWindow? window)
    {
        await InputSendBoundary.WaitThenSendAsync(preparation, () => IsTargetForeground(window, startingClick: true),
            CheckEmergencyStop, () =>
            {
                MarkCraftClick();
                SendMouseOrThrow(MOUSEEVENTF_LEFTDOWN, "鼠标左键按下");
                window?.ClickSent();
            }, token);
        try { await Task.Delay(20, CancellationToken.None); }
        finally { SendMouseOrThrow(MOUSEEVENTF_LEFTUP, "鼠标左键抬起"); }
    }

    /// <summary>
    /// 固定坐标左键一次，不加随机偏移。庄园工艺按钮是界面上的小按钮，
    /// 装备位置用的 ±10px 抖动会点空，因此这条路径按录制坐标原样落点。
    /// </summary>
    internal async Task ClickAtExactAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow? window = null)
    {
        await MoveCursorForCraftAsync(x, y, settleMs, jitter: false, token, window);
        await SendCraftMouseClickAsync(Task.CompletedTask, token, window);
    }

    internal async Task ControlClickAsync(int x, int y, int settleMs, CancellationToken token, CraftInputWindow window)
    {
        await MoveCursorForCraftAsync(x, y, settleMs, jitter: false, token, window);
        try
        {
            PressCraftKey(KeyCode.Control, "存仓时按下 Ctrl", token, window);
            await SendCraftMouseClickAsync(Task.Delay(CraftAltClick.ModifierSettleMs, token), token, window);
        }
        finally { ReleaseKeyOrThrow(KeyCode.Control, "存仓后释放 Ctrl", "Ctrl"); }
    }

    /// <summary>普通左键点击（当前位置）。down/up 间不可取消（原子）。</summary>
    public Task ClickAsync(int delayMs, CancellationToken token)
        => ClickAtCursorAsync(MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP,
            "鼠标左键按下", "鼠标左键抬起", delayMs, token);

    /// <summary>右键点击（当前位置）。down/up 间不可取消（原子）。</summary>
    public Task RightClickAsync(int delayMs, CancellationToken token)
        => ClickAtCursorAsync(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP,
            "鼠标右键按下", "鼠标右键抬起", delayMs, token);

    private async Task ClickAtCursorAsync(uint down, uint up, string pressDescription, string releaseDescription,
        int delayMs, CancellationToken token)
    {
        await InputSendBoundary.ClickWhenForegroundAsync(EnsureForegroundForInputAsync, _foreground.IsTargetForeground,
            CheckClickerSafetyStop, () => SendMouseOrThrow(down, pressDescription),
            static () => Task.Delay(20, CancellationToken.None), () => SendMouseOrThrow(up, releaseDescription),
            token).ConfigureAwait(false);
        if (delayMs > 0) await Task.Delay(delayMs, token).ConfigureAwait(false);
    }

    // ── Shift 管理 ──

    public Task HoldShiftAsync(CancellationToken token) => HoldShiftAsync(token, null);

    internal async Task HoldShiftAsync(CancellationToken token, CraftInputWindow? window)
    {
        await EnsureForegroundForInputAsync(token, window);
        CheckEmergencyStop();
        PressCraftKey(KeyCode.Shift, "按住 Shift", token, window);
        SetShiftHeld(true);
        await Task.Delay(50, token);
    }

    public async Task ReleaseShiftAsync(CancellationToken token)
    {
        try
        {
            ReleaseKeyOrThrow(KeyCode.Shift, "释放 Shift", "Shift");
        }
        finally
        {
            SetShiftHeld(false);
        }
        await Task.Delay(50, token);
    }

    /// <summary>释放 shift/ctrl/alt（对齐 Python _release_all：只释放键盘修饰键，不释放鼠标按键）。</summary>
    public async Task ReleaseAllKeysAsync(CancellationToken token)
    {
        var shiftOk = SendKey(KeyCode.Shift, up: true);
        SetShiftHeld(false);
        var controlOk = SendKey(KeyCode.Control, up: true);
        var altOk = SendKey(KeyCode.Alt, up: true);
        if (!shiftOk || !controlOk || !altOk)
            throw KeyReleaseFailed("释放 Shift/Ctrl/Alt", "Shift、Ctrl、Alt");
        await Task.Delay(50, token);
    }

    /// <summary>
    /// 释放鼠标按键（仅在 Loop finally 安全兜底时调用）。
    /// 分开管理：正常运行中不释放鼠标（避免干扰游戏状态），仅在引擎彻底停止后释放。
    /// </summary>
    public void ReleaseMouseButtons()
    {
        SendMouse(MOUSEEVENTF_LEFTUP);
        SendMouse(MOUSEEVENTF_RIGHTUP);
    }

    // ── 键盘 ──

    /// <summary>发送高级物品复制组合键，保持调用方的 Shift 状态。剪贴板由调用方轮询。</summary>
    internal async Task<uint> CopyItemTextAsync(int beforeMs, int afterMs, bool withAlt,
        bool captureClipboardSequence, CancellationToken token, CraftInputWindow? window = null)
    {
        await EnsureForegroundForInputAsync(token, window);
        uint sequenceBeforeCopy = 0;
        var pressDescription = withAlt ? "Ctrl+Alt+C 的按键按下" : "Ctrl+C 的按键按下";
        var releaseDescription = withAlt ? "Ctrl+Alt+C 的按键释放" : "Ctrl+C 的按键释放";
        var keys = withAlt ? "Ctrl、Alt、C" : "Ctrl、C";
        await InputSendBoundary.WaitThenSendAsync(Task.Delay(beforeMs, token),
            () => IsTargetForeground(window), CheckEmergencyStop, () =>
            {
                if (captureClipboardSequence)
                {
                    sequenceBeforeCopy = ClipboardHelper.ReadSequenceNumber();
                    if (sequenceBeforeCopy == 0) return;
                    token.ThrowIfCancellationRequested();
                }
                CraftCopyShortcut.Send(
                    key => PressCraftKey(key, pressDescription, token, window, copying: true),
                    key => ReleaseKeyOrThrow(key, releaseDescription, keys, copying: true),
                    key => SendKey(key, up: true), withAlt);
            }, token);
        if (captureClipboardSequence && sequenceBeforeCopy == 0) return 0;
        await Task.Delay(afterMs, token);
        return sequenceBeforeCopy;
    }

    private void PressCraftKey(ushort key, string description, CancellationToken token, CraftInputWindow? window, bool copying = false)
    {
        if (window is { StopOnForegroundLoss: true })
            InputSendBoundary.SendWhenForeground(() => IsTargetForeground(window), CheckEmergencyStop,
                () => PressKeyOrThrow(key, description, copying), token);
        else
            PressKeyOrThrow(key, description, copying);
    }

    public void KeyDown(string key) => PressKeyOrThrow(KeyCode.Parse(key), $"按下 {key}");
    public void KeyUp(string key) => ReleaseKeyOrThrow(KeyCode.Parse(key), $"释放 {key}", key);

    /// <summary>
    /// 逐字符输入文本（KEYEVENTF_UNICODE，不依赖键盘布局；对齐 Python keyboard.write）。
    /// 每字符 5ms 间隔，防游戏丢字符；失焦立即取消，不等待返回后续写。
    /// </summary>
    public Task TypeTextAsync(string text, CancellationToken token)
        => ForegroundCommandInput.TypeTextAsync(text, _foreground.IsTargetForeground,
            CheckEmergencyStop, SendKeyUnicodeOrThrow, Task.Delay, token);

    /// <summary>聊天命令的两次 Enter 与每个字符共用失焦即取消的保护。</summary>
    public Task SendChatCommandAsync(string command, CancellationToken token)
        => ForegroundCommandInput.SendAsync(command, _foreground.IsTargetForeground, CheckEmergencyStop,
            () => PressKeyOrThrow(0x0D, "打开或发送聊天命令"),
            () => ReleaseKeyOrThrow(0x0D, "释放聊天命令的 Enter", "Enter"),
            SendKeyUnicodeOrThrow, Task.Delay, token);

    private static void SendKeyUnicodeOrThrow(char ch, bool down)
    {
        Updates.UpdateAcceptanceContext.ForbidNativeOperation("SendInput(unicode)");
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            union = new INPUT_UNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = down ? KEYEVENTF_UNICODE : KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                    dwExtraInfo = 0,
                }
            }
        };
        if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 0)
        {
            var error = Marshal.GetLastWin32Error();
            Diag.Win32Error($"SendInput(unicode=0x{(int)ch:X4},down={down})", error);
            throw InputFailed($"回城命令字符输入 (down={down})", "回城命令输入失败。请核对游戏与拾刻的运行权限。");
        }
    }

    /// <summary>按下并释放一个键（对齐 Python keyboard.press_and_release）。</summary>
    public void PressAndRelease(string key)
    {
        var vk = KeyCode.Parse(key);
        PressKeyOrThrow(vk, $"按下 {key}");
        Thread.Sleep(10); // 小延迟确保游戏能收到按下事件
        ReleaseKeyOrThrow(vk, $"释放 {key}", key);
    }

    /// <summary>
    /// 异步按下并释放一个键。发送前检查游戏前台和左上角紧急停止；
    /// down/up 之间不可取消，保证停止或退出发生在中途时仍会释放按键。
    /// </summary>
    public Task PressAndReleaseAsync(string key, CancellationToken token)
        => PressAndReleaseAsync(key, waitForForeground: true, token);

    /// <summary>一次性操作失焦时返回 false，调用方结束本轮。</summary>
    internal async Task<bool> PressAndReleaseAsync(string key, bool waitForForeground, CancellationToken token)
    {
        var mouseButton = MouseButtonKey.TryParse(key, out var vk);
        if (!mouseButton)
        {
            vk = KeyCode.Parse(key);
            if (vk == 0) throw InputFailed($"解析按键 {key}", $"无法识别按键「{key}」。请重新录制。");
        }

        token.ThrowIfCancellationRequested();
        if (waitForForeground) await EnsureForegroundForInputAsync(token);
        else if (!_foreground.IsTargetForeground()) return false;
        CheckEmergencyStop();
        token.ThrowIfCancellationRequested();

        var mouseData = mouseButton ? MouseButtonKey.ToInputMouseData(vk) : 0;
        if (mouseButton) SendMouseOrThrow(MOUSEEVENTF_XDOWN, mouseData, $"按下 {key}");
        else PressKeyOrThrow(vk, $"按下 {key}");
        try
        {
            await Task.Delay(PressHoldMs, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (mouseButton) SendMouseOrThrow(MOUSEEVENTF_XUP, mouseData, $"释放 {key}");
            else ReleaseKeyOrThrow(vk, $"释放 {key}", key);
        }
        return true;
    }

    /// <summary>每次 Craft 任务启动时清除上次运行的点击节拍。</summary>
    public void ResetCraftClickInterval()
    {
        lock (_craftTimingGate) _lastCraftClickTimestamp = 0;
    }

    private async Task WaitForCraftClickIntervalAsync(int configuredMs, CancellationToken token)
    {
        long lastTimestamp;
        lock (_craftTimingGate) lastTimestamp = _lastCraftClickTimestamp;
        if (lastTimestamp == 0) return;

        var elapsedMs = (long)Stopwatch.GetElapsedTime(lastTimestamp).TotalMilliseconds;
        var remainingMs = CalculateRemainingClickDelay(configuredMs, elapsedMs);
        if (remainingMs > 0)
            await Task.Delay(remainingMs, token);
    }

    private void MarkCraftClick()
    {
        lock (_craftTimingGate) _lastCraftClickTimestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>纯函数，供内部回归测试验证“delay=点击间隔”语义。</summary>
    public static int CalculateRemainingClickDelay(int configuredMs, long elapsedMs)
        => Math.Max(0, configuredMs - (int)Math.Max(0, elapsedMs));
}

public sealed class InputSimulationException : InvalidOperationException
{
    public InputSimulationException(string message) : base(message) { }

    internal InputSimulationException(string message, Exception innerException) : base(message, innerException) { }
}

public readonly record struct ForegroundWaitResult(bool Waited, bool ShiftWasHeld);

/// <summary>键名 → 虚拟键码。</summary>
public static class KeyCode
{
    public const ushort Shift = 0x10;
    public const ushort Control = 0x11;
    public const ushort Alt = 0x12;
    public const ushort C = 0x43;

    private static readonly Dictionary<string, ushort> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["shift"] = 0x10, ["ctrl"] = 0x11, ["control"] = 0x11, ["alt"] = 0x12, ["win"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["space"] = 0x20,
        ["tab"] = 0x09, ["backspace"] = 0x08, ["delete"] = 0x2E, ["insert"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91,
        ["oem3"] = 0xC0, ["`"] = 0xC0,
        ["-"] = 0xBD, ["="] = 0xBB, ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC,
        [";"] = 0xBA, ["'"] = 0xDE, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF,
    };

    /// <summary>解析键名。未知键返回 0。</summary>
    public static ushort Parse(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        key = key.Trim();
        if (Map.TryGetValue(key, out var vk)) return vk;
        if (key.Length == 7 && key.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) &&
            key[6] is >= '0' and <= '9')
            return (ushort)(0x60 + key[6] - '0');
        if (key.Length == 1)
        {
            char c = char.ToUpperInvariant(key[0]);
            if (c is >= 'A' and <= 'Z') return (ushort)c;
            if (c is >= '0' and <= '9') return (ushort)c;
            return 0;
        }
        if (key.Length >= 2 && (key[0] == 'F' || key[0] == 'f') &&
            int.TryParse(key[1..], out var n) && n is >= 1 and <= 24)
            return (ushort)(0x70 + n - 1);
        return 0;
    }
}
