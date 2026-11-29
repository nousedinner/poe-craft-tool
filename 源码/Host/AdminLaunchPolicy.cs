using System.Diagnostics;
using System.Security.Principal;
using ShiKe.Services;

namespace ShiKe.Host;

internal enum StartupElevation { Administrator, StandardUser, Unknown }

internal readonly record struct ElevationHandoff(int ProcessId, long StartTimeUtcTicks);

/// <summary>启动权限判断、一次性提示持久化与提权重启交接。</summary>
internal static class AdminLaunchPolicy
{
    internal const string RestartArgument = "--elevated-restart";
    private const string PromptKey = "admin_prompt_shown";

    internal static StartupElevation Query()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var administratorSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            return new WindowsPrincipal(identity).IsInRole(administratorSid)
                ? StartupElevation.Administrator : StartupElevation.StandardUser;
        }
        catch (Exception)
        {
            // 查询失败按未知处理：既不改标题为普通权限，也不主动提权。
            return StartupElevation.Unknown;
        }
    }

    internal static bool ShouldPrompt(StartupElevation elevation, bool promptShown, bool updateHandoff, bool startupProfile)
        => elevation == StartupElevation.StandardUser && !promptShown && !updateHandoff && !startupProfile;

    internal static bool IsPromptShown(StorageService storage)
    {
        try { return storage.LoadSettings()["host"]?[PromptKey]?.GetValue<bool>() == true; }
        catch (Exception) { return false; }
    }

    internal static void MarkPromptShown(StorageService storage)
    {
        try
        {
            storage.UpdateSettings(root =>
            {
                if (root["host"] is not System.Text.Json.Nodes.JsonObject host)
                {
                    host = new System.Text.Json.Nodes.JsonObject();
                    root["host"] = host;
                }
                host[PromptKey] = true;
            });
        }
        catch (Exception error)
        {
            // 写入失败只影响下次是否再提示，不能挡住本次启动。
            Diag.Log($"[启动] 无法保存权限提示状态: {error.Message}");
        }
    }

    internal static ProcessStartInfo BuildRelaunch(string executablePath, int processId, long startTimeUtcTicks)
    {
        var start = new ProcessStartInfo(executablePath) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(RestartArgument);
        start.ArgumentList.Add($"{processId}:{startTimeUtcTicks}");
        return start;
    }

    internal static bool TryReadHandoff(string[] args, out ElevationHandoff handoff)
    {
        handoff = default;
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (args[index] != RestartArgument) continue;
            var parts = args[index + 1].Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var processId) || processId <= 0 ||
                !long.TryParse(parts[1], out var ticks) || ticks <= 0) return false;
            handoff = new ElevationHandoff(processId, ticks);
            return true;
        }
        return false;
    }

    /// <summary>高权限实例等待旧实例退出后再抢单实例锁，避免父进程仍持有锁导致新实例误判“已在运行”。</summary>
    internal static void WaitForPreviousExit(ElevationHandoff handoff, TimeSpan timeout)
    {
        try
        {
            using var previous = Process.GetProcessById(handoff.ProcessId);
            if (previous.StartTime.ToUniversalTime().Ticks != handoff.StartTimeUtcTicks) return;
            previous.WaitForExit((int)Math.Max(0, timeout.TotalMilliseconds));
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }
}
