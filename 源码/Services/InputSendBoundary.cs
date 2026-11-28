namespace ShiKe.Services;

/// <summary>所有准备等待结束后，再确认本次按下仍可发送。</summary>
internal static class InputSendBoundary
{
    internal const string ForegroundCheckFailureMessage = "发送输入前无法确认游戏窗口在前台。请切回游戏后重试。";

    internal static async Task WaitThenSendAsync(Task preparation, Func<bool> isTargetForeground,
        Action checkEmergencyStop, Action send, CancellationToken token)
    {
        await preparation.ConfigureAwait(false);
        SendWhenForeground(isTargetForeground, checkEmergencyStop, send, token);
    }

    internal static void SendWhenForeground(Func<bool> isTargetForeground,
        Action checkEmergencyStop, Action send, CancellationToken token)
    {
        if (!TrySend(isTargetForeground, checkEmergencyStop, send, token))
        {
            Diag.Log("[输入] 发送前前台校验失败");
            throw new InputSimulationException(ForegroundCheckFailureMessage);
        }
    }

    /// <summary>连点失焦时暂停，取消时停止；已按下的鼠标键始终完成释放。</summary>
    internal static async Task ClickWhenForegroundAsync(Func<CancellationToken, Task> waitForForeground,
        Func<bool> isTargetForeground, Action checkEmergencyStop, Action press, Func<Task> holdPressed,
        Action release, CancellationToken token)
    {
        do
        {
            token.ThrowIfCancellationRequested();
            await waitForForeground(token).ConfigureAwait(false);
        } while (!TrySend(isTargetForeground, checkEmergencyStop, press, token));

        try { await holdPressed().ConfigureAwait(false); }
        finally { release(); }
    }

    private static bool TrySend(Func<bool> isTargetForeground, Action checkEmergencyStop,
        Action send, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!isTargetForeground()) return false;
        checkEmergencyStop();
        token.ThrowIfCancellationRequested();
        send();
        return true;
    }
}
