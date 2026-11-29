using ShiKe.Services;

internal static class ExitWarningChecks
{
    public static void ExitSaveErrorsUseNativeDialog()
    {
        var shown = new List<(string Message, string Caption)>();
        Require(!NotificationService.ShowExitConfigurationError(Array.Empty<string>(),
                (message, caption) => shown.Add((message, caption))), "没有保存错误时不应提示");
        Require(shown.Count == 0, "没有保存错误不能调用显示");

        Require(NotificationService.ShowExitConfigurationError(
                ["规则保存失败", "规则保存失败", "清理失败"],
                (message, caption) => shown.Add((message, caption))), "有保存错误必须提示");
        Require(shown.Count == 1 && shown[0].Caption == "配置文件错误" &&
                shown[0].Message.Contains("退出时部分配置未能保存或清理", StringComparison.Ordinal) &&
                shown[0].Message.Contains("data/debug.log", StringComparison.Ordinal) &&
                shown[0].Message.Contains("规则保存失败", StringComparison.Ordinal) &&
                shown[0].Message.Contains("清理失败", StringComparison.Ordinal) &&
                !shown[0].Message.Contains("规则保存失败\n\n规则保存失败", StringComparison.Ordinal),
            "提示必须合并去重并保留 debug.log 指引");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
