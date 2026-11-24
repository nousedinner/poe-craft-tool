namespace ShiKe.Services;

/// <summary>保持调用方的 Shift 状态，发送选定的物品复制组合键。</summary>
internal static class CraftCopyShortcut
{
    internal static void Send(Action<ushort> press, Action<ushort> release, Action<ushort> bestEffortRelease,
        bool withAlt = false)
    {
        var releaseAlt = false;
        try
        {
            press(KeyCode.Control);
            if (withAlt)
            {
                releaseAlt = true;
                press(KeyCode.Alt);
            }
            press(KeyCode.C);
            release(KeyCode.C);
            if (releaseAlt)
            {
                release(KeyCode.Alt);
                releaseAlt = false;
            }
            release(KeyCode.Control);
        }
        catch
        {
            bestEffortRelease(KeyCode.C);
            if (releaseAlt) bestEffortRelease(KeyCode.Alt);
            bestEffortRelease(KeyCode.Control);
            throw;
        }
    }
}

/// <summary>保持 Shift 时优先用本轮已验证的组合。无头基线和 Shift 下的复制失败可尝试一次备用组合。</summary>
internal sealed class CraftCopyPreference
{
    private enum NextAttempt { Preferred, Alternate, PreferredOnly }

    private bool _preferAlt;
    private NextAttempt _next;

    internal bool IsTryingAlternate(bool shiftHeld, bool isBaseline = false)
        => (shiftHeld || isBaseline) && _next == NextAttempt.Alternate;

    internal bool UseAlt(bool shiftHeld, bool isBaseline = false)
    {
        var preferAlt = shiftHeld && _preferAlt;
        return IsTryingAlternate(shiftHeld, isBaseline) ? !preferAlt : preferAlt;
    }

    internal void BeginItemRead() => _next = NextAttempt.Preferred;

    // 返回是否因一次成功的备用复制而更换了本轮首选。
    internal bool RecordAttempt(bool receivedFreshItem, bool shiftHeld,
        bool isBaseline = false, bool receivedHeaderlessItem = false)
    {
        if (IsTryingAlternate(shiftHeld, isBaseline))
        {
            _next = NextAttempt.PreferredOnly;
            if (!receivedFreshItem || !shiftHeld) return false;
            _preferAlt = !_preferAlt;
            return true;
        }
        if (!receivedFreshItem && _next == NextAttempt.Preferred && (shiftHeld || (isBaseline && receivedHeaderlessItem)))
            _next = NextAttempt.Alternate;
        return false;
    }
}
