using ShiKe.Host;

namespace ShiKe.Services;

/// <summary>
/// 热键与自动化输入槽位键的冲突判定，与 HotkeyParser 同层，供各工具复用。
/// </summary>
public static class HotkeyConflictRules
{
    internal static string UnrecognizedKeyMessage(string slot, string key)
        => $"无法识别「{slot}」的按键「{key}」。请重新录制。";

    internal static string DuplicateHotkeyMessage(string key, IEnumerable<string> functions)
        => $"热键「{key}」与多个功能冲突，涉及{string.Join("、", functions.Select(name => $"「{name}」"))}。请更换重复的热键。";

    internal static (string Name, string Key)[] GetEnabledSlots(ToolHost host, ITool? except = null)
        => host.RegisteredTools
            .Where(tool => !ReferenceEquals(tool, except) && (tool is not IEnableableTool enableable || enableable.IsEnabled))
            .OfType<IHotkeySlotConflictProvider>()
            .SelectMany(provider => provider.GetEnabledHotkeySlots())
            .ToArray();

    // 校验一个工具或正在编辑的槽位。其他槽位参与比较，已有的无关冲突仍可逐个修正。
    internal static string? FindToolSlotConflict(ToolHost? host, ITool owner,
        IReadOnlyList<(string Name, string Key)> slots, IEnumerable<(string Name, string Key)>? siblingSlots = null)
    {
        IEnumerable<HotkeyRequest> requests = host?.BuildHotkeyRequests() ?? [];
        if (host is not null && owner is IEnableableTool { IsEnabled: false })
            requests = requests.Concat(owner.GetHotkeyRequests());
        var hotkeys = requests.Select(request => (request.DisplayName, request.Key, request.Mode)).ToArray();
        var otherTools = host is null ? [] : GetEnabledSlots(host, owner);
        return ValidateSlotKeyConflicts(hotkeys, slots, otherTools.Concat(siblingSlots ?? [])).FirstOrDefault();
    }

    /// <summary>
    /// 输入槽位键与全局热键、其他槽位之间的冲突检测。
    /// 键盘槽位发送的合成按键仍可能触发 RegisterHotKey Toggle，所以同一虚拟键要忽略修饰键比较；
    /// 鼠标侧键则由低级钩子过滤合成事件，可按完整组合键区分。
    /// </summary>
    public static IReadOnlyList<string> ValidateSlotKeyConflicts(
        IReadOnlyList<(string Name, string Key, HotkeyMode Mode)> hotkeys,
        IReadOnlyList<(string Name, string Key)> slots)
        => ValidateSlotKeyConflicts(hotkeys, slots, []);

    private static IReadOnlyList<string> ValidateSlotKeyConflicts(
        IReadOnlyList<(string Name, string Key, HotkeyMode Mode)> hotkeys,
        IReadOnlyList<(string Name, string Key)> slots,
        IEnumerable<(string Name, string Key)> otherSlots)
    {
        var errors = new List<string>();
        var parsedSlots = new List<(string Name, string Key, ParsedHotkey Trigger)>();
        foreach (var slot in slots)
        {
            if (string.IsNullOrWhiteSpace(slot.Key)) continue;
            var trigger = HotkeyParser.ParseHold(slot.Key);
            if (trigger is null)
            {
                errors.Add(UnrecognizedKeyMessage(slot.Name, slot.Key));
                continue;
            }
            parsedSlots.Add((slot.Name, slot.Key, trigger.Value));
        }

        foreach (var slot in parsedSlots)
        {
            foreach (var hotkey in hotkeys)
            {
                if (string.IsNullOrWhiteSpace(hotkey.Key)) continue;
                var trigger = HotkeyParser.ParseForMode(hotkey.Key, hotkey.Mode);
                if (trigger is not ParsedHotkey hotkeyTrigger) continue;
                var sameTrigger = hotkeyTrigger == slot.Trigger;
                var injectedKeyboardCanTriggerToggle = !slot.Trigger.IsMouseButton &&
                    hotkey.Mode == HotkeyMode.Toggle && hotkeyTrigger.Vk == slot.Trigger.Vk;
                if (!sameTrigger && !injectedKeyboardCanTriggerToggle) continue;
                errors.Add($"「{slot.Name}」的按键「{slot.Key}」与「{hotkey.Name}」热键冲突。请更换其中一个按键。");
            }
        }

        foreach (var slot in otherSlots)
        {
            if (HotkeyParser.ParseHold(slot.Key) is { } trigger && parsedSlots.Any(candidate => candidate.Trigger == trigger))
                parsedSlots.Add((slot.Name, slot.Key, trigger));
        }

        foreach (var group in parsedSlots.GroupBy(slot => slot.Trigger).Where(group => group.Count() > 1))
        {
            var names = string.Join("、", group.Select(slot => $"「{slot.Name}」"));
            errors.Add($"{names}使用了相同的按键「{group.First().Key}」。请为各槽位设置不同的按键。");
        }

        return errors;
    }
}
