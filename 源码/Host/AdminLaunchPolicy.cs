using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShiKe.Host;

internal enum StartupElevation { Administrator, StandardUser, Unknown }

internal enum AdminStartupAction { None, Offer, Relaunch }

internal readonly record struct AdminStartupSettings(bool PromptShown, bool AlwaysRequestElevation);

internal readonly record struct ElevationHandoff(int ProcessId, long StartTimeUtcTicks);

/// <summary>启动权限判断、一次性提示持久化与提权重启交接。</summary>
internal static class AdminLaunchPolicy
{
    internal const string RestartArgument = "--elevated-restart";
    private const string PromptKey = "admin_prompt_shown";
    private const string AutoLaunchKey = "admin_launch_enabled";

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

    internal static AdminStartupAction GetStartupAction(StartupElevation elevation, AdminStartupSettings settings,
        bool ordinaryStartup)
    {
        if (!ordinaryStartup || elevation != StartupElevation.StandardUser) return AdminStartupAction.None;
        if (settings.AlwaysRequestElevation) return AdminStartupAction.Relaunch;
        return settings.PromptShown ? AdminStartupAction.None : AdminStartupAction.Offer;
    }

    internal static AdminStartupSettings ReadSettings(JsonElement section) => new(
        ReadFlag(section, PromptKey), ReadFlag(section, AutoLaunchKey));

    private static bool ReadFlag(JsonElement section, string key) => section.ValueKind == JsonValueKind.Object &&
        section.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    internal static void WriteSettings(JsonObject section, AdminStartupSettings settings)
    {
        section[PromptKey] = settings.PromptShown;
        section[AutoLaunchKey] = settings.AlwaysRequestElevation;
    }

    internal static ProcessStartInfo BuildRelaunch(string executablePath, int processId, long startTimeUtcTicks)
    {
        var start = new ProcessStartInfo(executablePath) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(RestartArgument);
        start.ArgumentList.Add($"{processId}:{startTimeUtcTicks}");
        return start;
    }

    /// <summary>启动成功时由调用方释放旧实例，失败时当前实例可按普通权限继续。</summary>
    internal static string? RelaunchAsAdministrator()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            using var elevated = Process.Start(BuildRelaunch(Environment.ProcessPath!, self.Id,
                self.StartTime.ToUniversalTime().Ticks));
            return elevated is null ? "无法以管理员身份重新启动。已按当前权限继续运行。" : null;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return "已取消提权，继续以普通权限运行";
        }
        catch (Exception error)
        {
            return $"无法以管理员身份重新启动。已按当前权限继续运行。{error.Message}";
        }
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
