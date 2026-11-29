using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ShiKe.Host;

namespace ShiKe.Services;

/// <summary>
/// 统一热键管理（对齐 Python 版 main.py HotkeyManager，方案 §3.2）：
/// - 抽屉只声明 GetHotkeyRequests()，不自己注册
/// - Toggle 模式：RegisterHotKey + WM_HOTKEY（无需管理员权限）
/// - Hold 模式：WH_KEYBOARD_LL 低级钩子（按下 → Handler，抬起 → ReleaseHandler）
/// - 冲突检测：注册前查重，收集全部冲突返回（宿主弹窗）
/// - CheckForeground：启动类热键由公共层统一 fail-closed，停止/坐标类请求不检查
/// - 回调统一在 UI 线程执行（WM_HOTKEY 天然 UI 线程；LL 钩子回调经 Dispatcher.BeginInvoke）
/// - 两类 ID 分开清理（对应 Python 坑 #2）
/// </summary>
public sealed class HotkeyManager
{
    private const int WM_HOTKEY = 0x0312;
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_LOWER_IL_INJECTED = 0x02;
    private const uint LLKHF_INJECTED = 0x10;
    private const int WH_MOUSE_LL = 14;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    // 鼠标钩子与键盘钩子的注入标志位不同，不能复用 LLKHF_* 常量。
    private const uint LLMHF_INJECTED = 0x01;
    private const uint LLMHF_LOWER_IL_INJECTED = 0x02;

    private readonly Dictionary<int, HotkeyRequest> _registered = [];   // hotkeyId → Toggle 请求
    private sealed class HoldBinding
    {
        public required HotkeyRequest Request { get; init; }
        public required ParsedHotkey Hotkey { get; init; }
    }

    private readonly Dictionary<ushort, List<HoldBinding>> _holdByVk = []; // 主 vk → Hold 请求
    private readonly HashSet<HoldBinding> _activeHoldBindings = [];
    private readonly HashSet<HotkeyRequest> _startedHoldRequests = [];
    private readonly HashSet<ushort> _keysDown = [];
    // 鼠标侧键无法用 RegisterHotKey 注册，按主键分组后由 WH_MOUSE_LL 检测。
    // 鼠标侧键的按住释放必须与键盘按住分开记录：键盘抬起事件不能结束鼠标侧键的 Hold。
    private readonly Dictionary<ushort, List<HoldBinding>> _mouseByVk = [];
    private readonly HashSet<HoldBinding> _activeMouseBindings = [];
    private readonly HashSet<ushort> _pressedMouseButtons = [];
    private readonly LowLevelKeyboardProc _hookProc;
    private readonly LowLevelMouseProc _mouseHookProc;
    private readonly Func<bool> _isTargetForeground;
    private readonly Action<Action> _queueOnUi;

    private HwndSource? _source;
    private nint _hwnd;
    private HwndSourceHook? _wndProcHook;
    private int _nextId = 0xC001;
    private nint _hookHandle;
    private nint _mouseHookHandle;
    private int _registrationGeneration;

    /// <summary>
    /// 游戏内热键回调或前台检测发生未预料异常时上报。宿主统一接到置顶错误提示；
    /// 普通的“当前不是目标前台”仍按既有契约静默拦截。
    /// </summary>
    public event Action<string>? RuntimeErrorOccurred;

    public HotkeyManager(Func<bool> isTargetForeground) : this(isTargetForeground, QueueOnDispatcher) { }

    internal HotkeyManager(Func<bool> isTargetForeground, Action<Action> queueOnUi)
    {
        ArgumentNullException.ThrowIfNull(isTargetForeground);
        ArgumentNullException.ThrowIfNull(queueOnUi);
        _isTargetForeground = isTargetForeground;
        _queueOnUi = queueOnUi;
        _hookProc = HookCallback; // 实例方法委托，防止回调被 GC
        _mouseHookProc = MouseHookCallback;
    }

    // ── Win32 ──
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hWnd, int id);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsMouseHookEx(int idHook, LowLevelMouseProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern nint GetModuleHandleW(string? lpModuleName);

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);
    private delegate nint LowLevelMouseProc(int nCode, nint wParam, nint lParam);

    /// <summary>附着到主窗口（拿句柄 + WM_HOTKEY 消息）。窗口句柄未就绪时等 SourceInitialized。</summary>
    public void AttachToWindow(Window window)
    {
        ShiKe.Services.Updates.UpdateAcceptanceContext.ForbidNativeOperation("AttachHotkeys");
        var helper = new WindowInteropHelper(window);
        if (helper.Handle != 0)
        {
            SetupHook(helper.Handle);
        }
        else
        {
            window.SourceInitialized += (_, _) => SetupHook(new WindowInteropHelper(window).Handle);
        }
    }

    private void SetupHook(nint hwnd)
    {
        // 更新启动路径会重复调用 AttachToWindow；同一句柄只挂一次 WndProc，
        // 否则同一个 WM_HOTKEY 会派发两次，出现启动后立刻停止等假故障。
        if (_source is not null && _hwnd == hwnd && _wndProcHook is not null) return;
        if (_source is not null && _wndProcHook is not null)
            _source.RemoveHook(_wndProcHook);
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd);
        _wndProcHook = WndProc;
        _source?.AddHook(_wndProcHook);
    }

    /// <summary>
    /// 内部用例替换注册实现：只记录调用与返回，不安装钩子、不调用 RegisterHotKey。
    /// 正式路径始终为 null；置空即恢复真实注册。
    /// </summary>
    internal Func<IReadOnlyList<HotkeyRequest>, List<string>>? RegistrationOverride { get; set; }

    /// <summary>
    /// 注册全部热键。返回冲突/失败描述列表（空 = 全部成功）。
    /// 空绑定跳过；按修饰键和主键检测冲突，重复触发器跳过注册。
    /// </summary>
    public List<string> RegisterAll(IReadOnlyList<HotkeyRequest> requests)
    {
        if (RegistrationOverride is { } replacement) return replacement(requests);
        if (requests.Count > 0) ShiKe.Services.Updates.UpdateAcceptanceContext.ForbidNativeOperation("RegisterHotkeys");
        var conflicts = new List<string>();
        if (_hwnd == 0)
        {
            conflicts.Add("热键管理器尚未附着到主窗口，无法注册");
            return conflicts;
        }
        // RegisterAll 只应是“重建整套热键”的入口：残留旧注册会让已停用工具继续响应，
        // 例如停用洗装/回城后按 F5 仍命中旧处理器。这里先清空，再按清单重新注册。
        if (_registered.Count > 0)
        {
            Diag.Log($"[热键] 注册前发现 {_registered.Count} 项旧注册，先清理");
            UnregisterAll();
        }

        // 1. 语义级重复检测：Ctrl+Alt+F5 与 Alt+Ctrl+F5 也属于同一个热键。
        var parsedRequests = requests.Where(request => !string.IsNullOrWhiteSpace(request.Key)).Select(request =>
        {
            var parsed = HotkeyParser.ParseForMode(request.Key, request.Mode);
            return (Request: request, Parsed: parsed);
        }).ToList();

        foreach (var item in parsedRequests.Where(item => item.Parsed is null))
            conflicts.Add(HotkeyConflictRules.UnrecognizedKeyMessage(item.Request.DisplayName, item.Request.Key));

        var duplicateTriggers = parsedRequests
            .Where(item => item.Parsed is not null)
            .GroupBy(item => item.Parsed!.Value)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var duplicate in duplicateTriggers.Values)
        {
            var names = duplicate.Select(item => item.Request.DisplayName);
            conflicts.Add(HotkeyConflictRules.DuplicateHotkeyMessage(duplicate[0].Request.Key, names));
        }

        // 2. 逐个注册（重复键跳过）
        foreach (var item in parsedRequests)
        {
            var req = item.Request;
            if (item.Parsed is not ParsedHotkey parsed || duplicateTriggers.ContainsKey(parsed))
                continue;

            if (parsed.IsMouseButton)
            {
                RegisterMouseBinding(req, parsed, conflicts);
                continue;
            }

            if (req.Mode == HotkeyMode.Toggle)
            {
                int id = _nextId++;
                // MOD_NOREPEAT：按住不重复触发（对齐 Python add_hotkey 行为）
                if (RegisterHotKey(_hwnd, id, parsed.Modifiers | HotkeyParser.MOD_NOREPEAT, parsed.Vk))
                {
                    _registered[id] = req;
                    Diag.Log($"[热键] 注册 id=0x{id:X} vk=0x{parsed.Vk:X2} mod=0x{parsed.Modifiers:X} -> {req.DisplayName} ({req.Key})");
                }
                else
                {
                    var error = Marshal.GetLastWin32Error();
                    Diag.Log($"[热键] 注册失败 id=0x{id:X} vk=0x{parsed.Vk:X2} -> {req.DisplayName} ({req.Key}), error={error}");
                    conflicts.Add($"热键 '{req.Key}'（{req.DisplayName}）注册失败：可能被其他程序占用");
                }
            }
            else // Hold
            {
                if (!TryInstallKeyboardHook(req, conflicts)) continue;
                var binding = new HoldBinding { Request = req, Hotkey = parsed };
                if (!_holdByVk.TryGetValue(parsed.Vk, out var bindings))
                {
                    bindings = [];
                    _holdByVk[parsed.Vk] = bindings;
                }
                bindings.Add(binding);
            }
        }

        return conflicts;
    }

    /// <summary>
    /// 鼠标侧键没有 RegisterHotKey 等价接口，统一改由低级鼠标钩子检测：
    /// Toggle 在按下时触发一次，Hold 与键盘按住共用释放与注销清理。
    /// </summary>
    private void RegisterMouseBinding(HotkeyRequest req, ParsedHotkey parsed, List<string> conflicts)
    {
        // 组合键的修饰键状态由键盘钩子维护；没有修饰键的纯侧键不需要键盘钩子。
        if (parsed.Modifiers != 0 && !TryInstallKeyboardHook(req, conflicts)) return;

        var binding = new HoldBinding { Request = req, Hotkey = parsed };
        if (!_mouseByVk.TryGetValue(parsed.Vk, out var bindings))
        {
            bindings = [];
            _mouseByVk[parsed.Vk] = bindings;
        }
        bindings.Add(binding);

        if (_mouseHookHandle != 0) return;
        _mouseHookHandle = SetWindowsMouseHookEx(WH_MOUSE_LL, _mouseHookProc, GetModuleHandleW(null), 0);
        if (_mouseHookHandle != 0) return;
        var error = Marshal.GetLastWin32Error();
        Diag.Win32Error($"SetWindowsHookExW(WH_MOUSE_LL, key={req.Key}, name={req.DisplayName})", error);
        bindings.Remove(binding);
        if (bindings.Count == 0) _mouseByVk.Remove(parsed.Vk);
        conflicts.Add($"热键「{req.Key}」（{req.DisplayName}）的鼠标监听启动失败。请重新绑定热键，或重启拾刻后重试。");
    }

    // 键盘钩子同时负责 Hold 的按下/松开和组合热键的修饰键物理状态。
    private bool TryInstallKeyboardHook(HotkeyRequest req, List<string> conflicts)
    {
        if (_hookHandle != 0) return true;
        _hookHandle = SetWindowsHookExW(WH_KEYBOARD_LL, _hookProc, GetModuleHandleW(null), 0);
        if (_hookHandle != 0) return true;
        var error = Marshal.GetLastWin32Error();
        Diag.Win32Error($"SetWindowsHookExW(WH_KEYBOARD_LL, key={req.Key}, name={req.DisplayName})", error);
        conflicts.Add($"热键「{req.Key}」（{req.DisplayName}）的键盘监听启动失败。请重新绑定热键，或重启拾刻后重试。");
        return false;
    }

    /// <summary>注销全部（Toggle 与 Hold 两类分开清理，对应 Python 坑 #2）。</summary>
    public void UnregisterAll()
    {
        // 排队的旧按下/松开/拒绝提示同时失效，不能在设置捕获或重注册完成后再执行。
        Interlocked.Increment(ref _registrationGeneration);
        // 注销钩子前必须先执行释放回调，否则鼠标侧键或键盘按住会失去松开事件而继续保持运行。
        foreach (var request in _activeHoldBindings.Concat(_activeMouseBindings)
                     .Select(binding => binding.Request).Concat(_startedHoldRequests).Distinct().ToList())
        {
            try { request.ReleaseHandler?.Invoke(); }
            catch (Exception ex) { Diag.Log($"[热键] 注销 Hold 时释放失败: {ex.Message}"); }
        }

        foreach (var id in _registered.Keys.ToList())
        {
            var name = _registered.TryGetValue(id, out var request) ? request.DisplayName : "?";
            UnregisterHotKey(_hwnd, id);
            Diag.Log($"[热键] 注销 id=0x{id:X} {name}");
        }
        _registered.Clear();

        if (_hookHandle != 0)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = 0;
        }
        _holdByVk.Clear();
        _activeHoldBindings.Clear();
        _startedHoldRequests.Clear();
        _keysDown.Clear();

        if (_mouseHookHandle != 0)
        {
            UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = 0;
        }
        _mouseByVk.Clear();
        _activeMouseBindings.Clear();
        _pressedMouseButtons.Clear();
    }

    public List<string> ReRegister(IReadOnlyList<HotkeyRequest> requests)
    {
        Diag.Log($"[热键] 重注册 {requests.Count} 项: " +
            string.Join(" | ", requests.Select(request => $"{request.Key}->{request.DisplayName}")));
        UnregisterAll();
        return RegisterAll(requests);
    }

    // ── WM_HOTKEY（UI 线程，直接调用）──
    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _registered.TryGetValue(wParam.ToInt32(), out var req))
        {
            Diag.Log($"[热键] 派发 id=0x{wParam.ToInt32():X} -> {req.DisplayName}");
            TryInvoke(req);
            handled = true;
        }
        return 0;
    }

    /// <summary>执行热键请求前统一应用前台契约；检测异常按危险输入 fail-closed 处理。</summary>
    internal bool TryInvoke(HotkeyRequest request)
    {
        if (!CanDispatch(request, out var foregroundError))
        {
            if (foregroundError is not null)
                ReportRuntimeError(request, "前台检查", foregroundError);
            else
                InvokeSafely(request, request.ForegroundRejectedHandler, "前台拒绝提示");
            return false;
        }

        return InvokeSafely(request, request.Handler, "执行");
    }

    private bool CanDispatch(HotkeyRequest request, out Exception? error)
    {
        error = null;
        if (!request.CheckForeground) return true;
        try
        {
            return _isTargetForeground();
        }
        catch (Exception ex)
        {
            Diag.Log($"[热键] 前台检查异常，已拦截“{request.DisplayName}”: {ex.GetType().Name}: {ex.Message}");
            error = ex;
            return false;
        }
    }

    private bool InvokeSafely(HotkeyRequest request, Action? callback, string phase)
    {
        if (callback is null) return true;
        try
        {
            callback();
            return true;
        }
        catch (Exception ex)
        {
            ReportRuntimeError(request, phase, ex);
            return false;
        }
    }

    private void ReportRuntimeError(HotkeyRequest request, string phase, Exception error)
    {
        var message = $"{request.DisplayName}{phase}失败：{error.Message}";
        Diag.Log($"[热键] {message} ({error.GetType().Name})");
        try { RuntimeErrorOccurred?.Invoke(message); }
        catch (Exception notifyError)
        {
            Diag.Log($"[热键] 运行错误提示失败: {notifyError.GetType().Name}: {notifyError.Message}");
        }
    }

    // ── WH_KEYBOARD_LL（钩子线程，经 Dispatcher 回 UI 线程）──

    internal void QueueHookCallback(Action callback)
    {
        var generation = Volatile.Read(ref _registrationGeneration);
        try
        {
            _queueOnUi(() =>
            {
                if (generation == Volatile.Read(ref _registrationGeneration)) callback();
            });
        }
        catch (Exception error) { Diag.Log($"[热键] 钩子回调提交失败: {error}"); }
    }

    internal void QueueHoldCallback(HotkeyRequest request, bool start)
        => QueueHookCallback(() =>
        {
            if (start)
            {
                // 物理松开可能先移出 active 集合；直到释放回调真正执行前，注销仍须停止它。
                _startedHoldRequests.Add(request);
                InvokeSafely(request, request.Handler, "执行");
            }
            else if (InvokeSafely(request, request.ReleaseHandler, "释放"))
                _startedHoldRequests.Remove(request);
        });

    private static void QueueOnDispatcher(Action callback)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished) callback();
        }));
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var vk = (ushort)Marshal.ReadInt32(lParam); // KBDLLHOOKSTRUCT.vkCode
            var flags = unchecked((uint)Marshal.ReadInt32(lParam, 8)); // KBDLLHOOKSTRUCT.flags
            HandleKeyboardHookEvent(vk, wParam.ToInt32(), flags);
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    internal void HandleKeyboardHookEvent(ushort vk, int msg, uint flags)
    {
        // Hold 只跟踪物理按键。洗装/按键循环合成的按下和释放都不能改变物理状态，
        // 否则既会误启动连点，也可能把用户仍按住的 Hold 提前释放。
        if ((flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0) return;

        var down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var up = msg is WM_KEYUP or WM_SYSKEYUP;
        var normalizedVk = HotkeyParser.NormalizeModifierVk(vk);

        if (down) _keysDown.Add(vk);
        if (up) _keysDown.Remove(vk);

        if (down && _holdByVk.TryGetValue(normalizedVk, out var bindings))
        {
            foreach (var binding in bindings)
            {
                if (_activeHoldBindings.Contains(binding) ||
                    !HotkeyParser.AreModifiersPressed(binding.Hotkey.Modifiers, key => _keysDown.Contains(key)))
                    continue;

                // Hold 只在按下阶段检查前台。已经启动的 Hold 无论当前前台如何，
                // 松开时都必须调用 ReleaseHandler，防止残留鼠标/按键状态。
                if (!CanDispatch(binding.Request, out var foregroundError))
                {
                    QueueHookCallback(() =>
                    {
                        if (foregroundError is not null)
                            ReportRuntimeError(binding.Request, "前台检查", foregroundError);
                        else
                            InvokeSafely(binding.Request, binding.Request.ForegroundRejectedHandler, "前台拒绝提示");
                    });
                    continue;
                }
                _activeHoldBindings.Add(binding);
                QueueHoldCallback(binding.Request, start: true);
            }
        }

        if (up)
        {
            foreach (var binding in _activeHoldBindings.ToList())
            {
                if (binding.Hotkey.Vk != normalizedVk &&
                    HotkeyParser.AreModifiersPressed(binding.Hotkey.Modifiers, key => _keysDown.Contains(key)))
                    continue;
                _activeHoldBindings.Remove(binding);
                QueueHoldCallback(binding.Request, start: false);
            }

            // 组合侧键的按住也必须跟着修饰键松开，否则同一个组合键在两套输入上行为不一致：
            // 键盘 Ctrl+F11 松开 Ctrl 就停，侧键 Ctrl+Mouse4 却要等到松开侧键。
            foreach (var binding in _activeMouseBindings.ToList())
            {
                if (HotkeyParser.AreModifiersPressed(binding.Hotkey.Modifiers, key => _keysDown.Contains(key)))
                    continue;
                _activeMouseBindings.Remove(binding);
                QueueHoldCallback(binding.Request, start: false);
            }
        }
    }

    // ── WH_MOUSE_LL（钩子线程，经 Dispatcher 回 UI 线程）──

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            // MSLLHOOKSTRUCT：pt(0) / mouseData(8) / flags(12)；鼠标结构体没有 vkCode 字段，
            // 4/5 号键必须由消息类型和 mouseData 高字换算。
            var message = (int)wParam;
            var mouseData = unchecked((uint)Marshal.ReadInt32(lParam, 8));
            var flags = unchecked((uint)Marshal.ReadInt32(lParam, 12));
            HandleMouseHookEvent(message, mouseData, flags);
        }
        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    /// <summary>
    /// 鼠标侧键事件入口。合成事件（连点器、按键循环、其他宏软件）与键盘一样直接忽略，
    /// 否则程序自己发出的鼠标输入会反向触发热键。左右中键不参与热键。
    /// </summary>
    internal void HandleMouseHookEvent(int message, uint mouseData, uint flags)
    {
        if ((flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0) return;

        var down = message == WM_XBUTTONDOWN;
        var up = message == WM_XBUTTONUP;
        if (!down && !up) return;

        var vk = MouseButtonKey.FromHookMouseData(mouseData);
        if (vk == 0) return;

        if (down)
        {
            // 部分驱动会对同一次按下重复上报，按住不放不应重复切换。
            if (!_pressedMouseButtons.Add(vk)) return;
            if (!_mouseByVk.TryGetValue(vk, out var bindings)) return;

            foreach (var binding in bindings)
            {
                if (!HotkeyParser.AreModifiersPressed(binding.Hotkey.Modifiers, key => _keysDown.Contains(key)))
                    continue;

                if (binding.Request.Mode == HotkeyMode.Toggle)
                {
                    // 鼠标按键没有系统自动重复，按下边沿即等价于 MOD_NOREPEAT。
                    QueueHookCallback(() => TryInvoke(binding.Request));
                    continue;
                }

                if (_activeMouseBindings.Contains(binding)) continue;
                if (!CanDispatch(binding.Request, out var foregroundError))
                {
                    QueueHookCallback(() =>
                    {
                        if (foregroundError is not null)
                            ReportRuntimeError(binding.Request, "前台检查", foregroundError);
                        else
                            InvokeSafely(binding.Request, binding.Request.ForegroundRejectedHandler, "前台拒绝提示");
                    });
                    continue;
                }
                _activeMouseBindings.Add(binding);
                QueueHoldCallback(binding.Request, start: true);
            }
        }

        if (!up) return;
        _pressedMouseButtons.Remove(vk);
        // 与键盘相同：已启动的 Hold 无论当前前台如何，松开都必须释放，防止残留连点。
        foreach (var binding in _activeMouseBindings.ToList())
        {
            if (binding.Hotkey.Vk != vk) continue;
            _activeMouseBindings.Remove(binding);
            QueueHoldCallback(binding.Request, start: false);
        }
    }
}

public readonly record struct ParsedHotkey(uint Modifiers, ushort Vk)
{
    /// <summary>鼠标侧键不能走 RegisterHotKey，注册与派发需按此分流。</summary>
    public bool IsMouseButton => MouseButtonKey.IsSideButton(Vk);
}

/// <summary>热键字符串解析："F5" / "Ctrl+F5" → (修饰键, 虚拟键码)。</summary>
public static class HotkeyParser
{
    public const uint MOD_ALT = 0x1;
    public const uint MOD_CONTROL = 0x2;
    public const uint MOD_SHIFT = 0x4;
    public const uint MOD_WIN = 0x8;
    public const uint MOD_NOREPEAT = 0x4000;

    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkAlt = 0x12;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkLShift = 0xA0;
    private const ushort VkRShift = 0xA1;
    private const ushort VkLControl = 0xA2;
    private const ushort VkRControl = 0xA3;
    private const ushort VkLAlt = 0xA4;
    private const ushort VkRAlt = 0xA5;

    public static ParsedHotkey? Parse(string key) => ParseInternal(key, allowStandaloneModifier: false);

    public static ParsedHotkey? ParseHold(string key) => ParseInternal(key, allowStandaloneModifier: true);

    internal static ParsedHotkey? ParseForMode(string key, HotkeyMode mode)
        => mode == HotkeyMode.Hold ? ParseHold(key) : Parse(key);

    private static ParsedHotkey? ParseInternal(string key, bool allowStandaloneModifier)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var parts = key.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        uint mods = 0;
        ushort vk = 0;
        ushort standaloneModifierVk = 0;
        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    mods |= MOD_CONTROL;
                    standaloneModifierVk = VkControl;
                    break;
                case "alt":
                    mods |= MOD_ALT;
                    standaloneModifierVk = VkAlt;
                    break;
                case "shift":
                    mods |= MOD_SHIFT;
                    standaloneModifierVk = VkShift;
                    break;
                case "win":
                    mods |= MOD_WIN;
                    standaloneModifierVk = VkLWin;
                    break;
                default:
                    if (vk != 0) return null; // 不支持两个主键组成的 chord
                    // 鼠标侧键与键盘键共用同一 VK 空间做冲突比较，但解析入口保持分离：
                    // KeyCode 仍只认键盘键，避免按键循环把鼠标键当扫描码发送。
                    if (!MouseButtonKey.TryParse(part, out vk))
                    {
                        vk = KeyCode.Parse(part);
                        if (vk == 0) return null;
                    }
                    break;
            }
        }
        if (vk == 0)
        {
            if (!allowStandaloneModifier || parts.Length != 1 || standaloneModifierVk == 0) return null;
            return new ParsedHotkey(0, standaloneModifierVk);
        }
        return new ParsedHotkey(mods, vk);
    }

    public static ushort NormalizeModifierVk(ushort vk) => vk switch
    {
        VkLShift or VkRShift => VkShift,
        VkLControl or VkRControl => VkControl,
        VkLAlt or VkRAlt => VkAlt,
        VkRWin => VkLWin,
        _ => vk,
    };

    public static bool AreModifiersPressed(uint modifiers, Func<ushort, bool> isDown)
    {
        if ((modifiers & MOD_CONTROL) != 0 &&
            !AnyDown(isDown, VkControl, VkLControl, VkRControl)) return false;
        if ((modifiers & MOD_ALT) != 0 &&
            !AnyDown(isDown, VkAlt, VkLAlt, VkRAlt)) return false;
        if ((modifiers & MOD_SHIFT) != 0 &&
            !AnyDown(isDown, VkShift, VkLShift, VkRShift)) return false;
        if ((modifiers & MOD_WIN) != 0 &&
            !AnyDown(isDown, VkLWin, VkRWin)) return false;
        return true;
    }

    private static bool AnyDown(Func<ushort, bool> isDown, params ushort[] keys) => keys.Any(isDown);
}
