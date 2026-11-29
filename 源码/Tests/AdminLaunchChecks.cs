using ShiKe.Host;
using ShiKe.Services;

internal static class AdminLaunchChecks
{
    public static void PolicyMatrixAndHandoff()
    {
        Require(AdminLaunchPolicy.ShouldPrompt(StartupElevation.StandardUser, promptShown: false,
            updateHandoff: false, startupProfile: false), "普通权限首次启动应提示一次");
        Require(!AdminLaunchPolicy.ShouldPrompt(StartupElevation.Administrator, false, false, false),
            "管理员身份不提示");
        Require(!AdminLaunchPolicy.ShouldPrompt(StartupElevation.Unknown, false, false, false),
            "权限未知时不主动提权");
        Require(!AdminLaunchPolicy.ShouldPrompt(StartupElevation.StandardUser, true, false, false),
            "已提示过不再重复");
        Require(!AdminLaunchPolicy.ShouldPrompt(StartupElevation.StandardUser, false, true, false),
            "更新交接启动不提示");
        Require(!AdminLaunchPolicy.ShouldPrompt(StartupElevation.StandardUser, false, false, true),
            "隔离启动不提示");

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
        Require(!AdminLaunchPolicy.IsPromptShown(storage), "默认状态应为未提示");
        AdminLaunchPolicy.MarkPromptShown(storage);
        Require(AdminLaunchPolicy.IsPromptShown(storage), "提示后必须能读回已提示状态");
        Require(storage.LoadSettings()["host"]?["admin_prompt_shown"]?.GetValue<bool>() == true,
            "提示状态应写入 settings.json 的 host 段");
        var reopened = new StorageService(directory);
        Require(AdminLaunchPolicy.IsPromptShown(reopened), "重新启动读取同一配置仍为已提示");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
