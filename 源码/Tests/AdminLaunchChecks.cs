using System.Text.Json;
using ShiKe.Host;
using ShiKe.Services;
using ShiKe.Tools.Clicker;
using ShiKe.Tools.Craft;
using ShiKe.Tools.Hideout;
using ShiKe.Tools.KeyLoop;
using ShiKe.Tools.Settings;

internal static class AdminLaunchChecks
{
    public static void PolicyMatrixAndHandoff()
    {
        var accepted = new AdminStartupSettings(PromptShown: true, AlwaysRequestElevation: true);
        Require(AdminLaunchPolicy.GetStartupAction(StartupElevation.StandardUser, default, ordinaryStartup: true) ==
                AdminStartupAction.Offer, "普通权限首次启动应提示一次");
        Require(AdminLaunchPolicy.GetStartupAction(StartupElevation.StandardUser, new(true, false), ordinaryStartup: true) ==
                AdminStartupAction.None, "只记录已提示的旧用户不能推定为同意提权");
        Require(AdminLaunchPolicy.GetStartupAction(StartupElevation.StandardUser, accepted, ordinaryStartup: true) ==
                AdminStartupAction.Relaunch, "同意后普通启动应直接请求提权");
        Require(AdminLaunchPolicy.GetStartupAction(StartupElevation.Administrator, accepted, ordinaryStartup: true) ==
                AdminStartupAction.None, "管理员实例不重复提权");
        Require(AdminLaunchPolicy.GetStartupAction(StartupElevation.Unknown, accepted, ordinaryStartup: true) ==
                AdminStartupAction.None, "权限未知时不主动提权");
        Require(AdminLaunchPolicy.GetStartupAction(StartupElevation.StandardUser, accepted, ordinaryStartup: false) ==
                AdminStartupAction.None, "更新、诊断及提权交接启动均不重复提权");

        const int processId = 4321;
        const long ticks = 638000000000000000;
        var start = AdminLaunchPolicy.BuildRelaunch(@"C:\app\拾刻.exe", processId, ticks);
        Require(start.FileName == @"C:\app\拾刻.exe" && start.UseShellExecute && start.Verb == "runas",
            "提权重启必须使用 runas 并由系统弹 UAC");
        Require(start.ArgumentList.SequenceEqual([AdminLaunchPolicy.RestartArgument, $"{processId}:{ticks}"]),
            "交接参数必须携带父进程身份");
        Require(AdminLaunchPolicy.TryReadHandoff(start.ArgumentList.ToArray(), out var handoff) &&
                handoff.ProcessId == processId && handoff.StartTimeUtcTicks == ticks,
            "启动参数必须能还原父进程身份");
        Require(!AdminLaunchPolicy.TryReadHandoff([AdminLaunchPolicy.RestartArgument], out _),
            "缺少身份的交接参数不能被接受");
        Require(!AdminLaunchPolicy.TryReadHandoff([AdminLaunchPolicy.RestartArgument, "0:1"], out _) &&
                !AdminLaunchPolicy.TryReadHandoff([AdminLaunchPolicy.RestartArgument, "12:noticks"], out _) &&
                !AdminLaunchPolicy.TryReadHandoff(["x"], out _),
            "非法交接参数不能被接受");
    }

    public static void PromptStatePersistsOnce(string directory)
    {
        var storage = new StorageService(directory);
        var registry = new ToolRegistry();
        var tool = new SettingsTool(new CraftTool(), new ClickerTool(), new KeyLoopTool(), new HideoutTool());
        registry.Register(tool);
        var host = new ToolHost(registry, storage);
        try
        {
            tool.Initialize(host);
            Require(host.AdminStartup == default, "首次默认状态");
            host.Foreground.TargetProcess = "configuration-test.exe";
            host.SaveAdminStartup(new(true, false));
            ToolSettingsPersistence.SaveSections(storage, [tool]);
            Require(ReadFromDisk() == new AdminStartupSettings(true, false), "退出保存不能丢失已提示状态");

            host.SaveAdminStartup(new(true, true));
            ToolSettingsPersistence.SaveSections(storage, [tool]);
            Require(ReadFromDisk() == new AdminStartupSettings(true, true), "退出保存必须保留同意记录");
            Require(storage.LoadSettings()["host"]?["target_process"]?.GetValue<string>() == "configuration-test.exe",
                "提权偏好不能覆盖其他宿主设置");

            tool.LoadSettings(JsonSerializer.SerializeToElement(storage.LoadSettings()["host"]));
            Require(tool.AlwaysRequestElevation, "重新开机可读回提权偏好");
            storage.ReadOnlyForUpdateValidation = true;
            try
            {
                tool.SetAlwaysRequestElevation(false);
                throw new InvalidOperationException("只读阶段不应保存管理员启动偏好");
            }
            catch (StorageException) { }
            Require(tool.AlwaysRequestElevation && ReadFromDisk().AlwaysRequestElevation, "保存失败应保留此前偏好");
            storage.ReadOnlyForUpdateValidation = false;

            tool.SetAlwaysRequestElevation(false);
            ToolSettingsPersistence.SaveSections(storage, [tool]);
            Require(ReadFromDisk() == new AdminStartupSettings(true, false), "关闭后保持普通启动");
        }
        finally
        {
            host.Foreground.Dispose();
            host.Network.Dispose();
            host.Sound.Dispose();
            host.Notification.Dispose();
        }

        AdminStartupSettings ReadFromDisk()
            => AdminLaunchPolicy.ReadSettings(JsonSerializer.SerializeToElement(new StorageService(directory).LoadSettings()["host"]));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
