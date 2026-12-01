namespace ShiKe.Tools.Craft;

/// <summary>因已识别的洗词缀条件停止，异常消息可直接显示给用户。</summary>
internal sealed class CraftRunException(string message, bool itemIncompatible = false) : InvalidOperationException(message)
{
    internal bool ItemIncompatible { get; } = itemIncompatible;
}
