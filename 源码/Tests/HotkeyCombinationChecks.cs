using System.Collections;
using System.Reflection;
using System.Text.Json;
using ShiKe.Host;
using ShiKe.Services;
using ShiKe.Tools.Clicker;
using ShiKe.Tools.Craft;
using ShiKe.Tools.Hideout;
using ShiKe.Tools.KeyLoop;
using ShiKe.Tools.Settings;

/// <summary>
/// 组合状态回归：启用集合变化后，热键清单必须只含已启用工具；
/// 旧 hotkey id 不得在重注册后继续派发到任何工具。
/// </summary>
internal static class HotkeyCombinationChecks
{
    public static void OnlyEnabledToolsSurviveCombinationChanges()
    {
        RunInSta(() => WithTempDirectory(directory =>
        {
            var craft = new CraftTool();
            var clicker = new ClickerTool();
            var keyLoop = new KeyLoopTool();
            var hideout = new HideoutTool();
            var settings = new SettingsTool(craft, clicker, keyLoop, hideout);
            var registry = new ToolRegistry();
            foreach (var tool in new ITool[] { craft, clicker, keyLoop, hideout, settings })
                registry.Register(tool);

            var host = new ToolHost(registry, new StorageService(directory));
            foreach (var tool in registry.Tools)
            {
                tool.Initialize(host);
                tool.LoadSettings(JsonSerializer.SerializeToElement(new { }));
            }

            var registrations = 0;
            host.Hotkeys.RegistrationOverride = _ => { registrations++; return []; };

            Require(craft.SetEnabled(true).Success, "Craft 应启用成功");
            Require(hideout.SetEnabled(true).Success, "Hideout 应启用成功");
            KeysAre(host, "F5", "F6", "F2", "F7");

            Require(craft.SetEnabled(false).Success, "Craft 应停用成功");
            KeysAre(host, "F2");

            Require(hideout.SetEnabled(false).Success, "Hideout 应停用成功");
            KeysAre(host);

            Require(craft.SetEnabled(true).Success, "Craft 应能重新启用");
            KeysAre(host, "F5", "F6", "F7");

            Require(hideout.SetEnabled(true).Success, "Hideout 应能重新启用");
            KeysAre(host, "F5", "F6", "F2", "F7");

            Require(registrations >= 6, "每次启用状态变化都必须重建热键注册");
            host.Hotkeys.UnregisterAll();
            foreach (var tool in registry.Tools) tool.OnShutdown();
            host.Sound.Dispose();
            host.Notification.Dispose();
            host.Network.Dispose();
        }));
    }

    public static void StaleHotkeyIdsCannotDispatchAfterReRegister()
    {
        RunInSta(() =>
        {
            var manager = new HotkeyManager(() => true);
            var field = typeof(HotkeyManager).GetField("_registered",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var registered = (IDictionary)field.GetValue(manager)!;
            var craftHits = 0;
            var hideoutHits = 0;

            registered[0xC001] = Request("F5", "启动洗装", () => craftHits++);
            registered[0xC003] = Request("F2", "一键回城", () => hideoutHits++);

            Dispatch(manager, 0xC003);
            Equal(0, craftHits, "旧 F5 id 不得派发 Craft");
            Equal(1, hideoutHits, "登记的 F2 id 必须派发 Hideout");

            manager.RegistrationOverride = _ => [];
            manager.ReRegister([]);

            Dispatch(manager, 0xC001);
            Dispatch(manager, 0xC003);
            Equal(1, hideoutHits, "重注册清空后旧 id 不能再触发一键回城");
            Equal(0, craftHits, "重注册清空后旧 id 不能再触发洗装");
        });
    }

    public static void RepeatedToggleReconcilesWithoutChangingState()
    {
        var hideout = new HideoutTool();
        var rebuilds = 0;
        var result = ToolEnablement.TryApply(
            hideout,
            false,
            _ => { },
            () => { },
            () => { },
            () => null,
            () => { rebuilds++; return []; });
        Require(result.Success, "状态未变时重复拨动开关应成功并触发一次重建");
        Equal(1, rebuilds, "状态未变也必须重建热键，修复旧注册残留");
    }

    private static HotkeyRequest Request(string key, string name, Action handler) => new()
    {
        Key = key,
        DisplayName = name,
        CheckForeground = false,
        Mode = HotkeyMode.Toggle,
        Handler = handler,
    };

    private static void Dispatch(HotkeyManager manager, int id)
    {
        var method = typeof(HotkeyManager).GetMethod("WndProc",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var args = new object[] { (nint)0, 0x0312, (nint)id, (nint)0, false };
        method.Invoke(manager, args);
    }

    private static void KeysAre(ToolHost host, params string[] expected)
    {
        var keys = host.BuildHotkeyRequests().Select(request => request.Key).ToArray();
        Equal(string.Join(",", expected), string.Join(",", keys), "热键清单与启用集合不一致");
    }

    private static void RunInSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Require(thread.Join(TimeSpan.FromSeconds(30)), "热键组合检查线程未在限定时间退出");
        if (failure is not null) throw failure;
    }

    private static void WithTempDirectory(Action<string> action)
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "ShiKe.InternalTests");
        var directory = Path.Combine(baseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            var fullDirectory = Path.GetFullPath(directory);
            var fullBase = Path.GetFullPath(baseDirectory) + Path.DirectorySeparatorChar;
            if (!fullDirectory.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("拒绝清理测试根目录之外的路径");
            if (Directory.Exists(fullDirectory)) Directory.Delete(fullDirectory, recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message}：预期 {expected}，实际 {actual}");
    }
}
