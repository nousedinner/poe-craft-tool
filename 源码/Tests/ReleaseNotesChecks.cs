using System.Text;
using ShiKe;
using ShiKe.Services.Updates;

internal static class ReleaseNotesChecks
{
    public static void ContentIsBoundedNormalizedPlainText()
    {
        Require(ReleaseNotesContent.Parse("\uFEFF" + Document("  修复一\r\n\r\n改进二\r\t说明🙂  ")) == "修复一\n\n改进二\n\t说明🙂",
            "BOM、换行和首尾空白应规范化，正文段落和Unicode应保留");
        Require(ReleaseNotesContent.Parse(Document("<b>只是纯文本</b>")) == "<b>只是纯文本</b>",
            "说明不应解析或转换为标记内容");
        foreach (var empty in new string?[] { null, "", " \t\r\n", "\uFEFF \r\n" })
            Require(ReleaseNotesContent.Parse(empty) is null, "空说明应跳过");
        Require(ReleaseNotesContent.Parse(Document(new string('字', ReleaseNotesContent.MaximumCharacters)))?.Length ==
            ReleaseNotesContent.MaximumCharacters, "长度边界内应保留完整正文");
        Require(ReleaseNotesContent.Parse(Document(new string('字', ReleaseNotesContent.MaximumCharacters + 1))) is null,
            "超长正文应跳过，不能截断关键信息");
        foreach (var invalid in new[] { "正文\0后续", "正文\u0001后续", "正文\ud800", "正文\udc00" })
            Require(ReleaseNotesContent.Parse(Document(invalid)) is null, "控制字符和不完整Unicode应拒绝");
    }

    public static void ReadFailuresAreNonFatalAndStreamsAreDisposed()
    {
        var messages = new List<string>();
        var stream = new ObservedStream(Encoding.UTF8.GetBytes("\uFEFF" + Document("说明\r\n第二行")));
        Require(ReleaseNotesContent.Read(() => stream, messages.Add) == "说明\n第二行" && stream.WasDisposed,
            "正常读取应返回正文并释放资源流");
        Require(messages.Count == 0, "正常正文不应产生失败日志");
        Require(ReleaseNotesContent.Read(() => null, messages.Add) is null, "缺失资源应只跳过说明");
        Require(ReleaseNotesContent.Read(() => throw new IOException("模拟资源读取失败"), messages.Add) is null,
            "资源读取异常不能向已提交更新传播");
        var invalidUtf8 = new ObservedStream([0xC3, 0x28]);
        Require(ReleaseNotesContent.Read(() => invalidUtf8, messages.Add) is null && invalidUtf8.WasDisposed,
            "无效UTF-8应跳过并释放流");
        var tooLong = new ObservedStream(Encoding.UTF8.GetBytes(Document(new string('x', ReleaseNotesContent.MaximumCharacters + 1))));
        Require(ReleaseNotesContent.Read(() => tooLong, messages.Add) is null && tooLong.WasDisposed,
            "读取长度也必须受限");
        Require(messages.Count == 4, "每次读取失败应记录简短诊断");
        Require(ReleaseNotesContent.Read(() => null, _ => throw new InvalidOperationException("日志失败")) is null,
            "说明日志失败同样不能影响成功更新");
    }

    public static void DisplayGateRequiresCommittedAutomaticUpdate()
    {
        for (var mask = 0; mask < 16; mask++)
        {
            var automatic = (mask & 1) != 0;
            var healthy = (mask & 2) != 0;
            var closing = (mask & 4) != 0;
            var shown = (mask & 8) != 0;
            Require(ReleaseNotesContent.ShouldShow(automatic, healthy, closing, shown, "说明") ==
                (automatic && healthy && !closing && !shown), "显示门禁必须同时满足自动升级已提交且尚未显示/关闭");
        }
        foreach (var text in new string?[] { null, "", " \r\n\t" })
            Require(!ReleaseNotesContent.ShouldShow(true, true, false, false, text), "空说明不能弹空窗口");
        Require(ReleaseNotesContent.CurrentVersion == AppIdentity.Version.ToString(3),
            "版本标题必须跟随应用入口版本，不能读取Core默认版本");
    }

    public static void ContentVersionMustMatchExecutable()
    {
        Require(ReleaseNotesContent.Parse(Document("当前正文")) == "当前正文", "有效版本头应剥除后显示正文");
        foreach (var document in new[] { "无版本的旧正文", "Version: 0.0.0\n旧正文",
                     " Version: " + ReleaseNotesContent.CurrentVersion + "\n正文",
                     "Version: " + ReleaseNotesContent.CurrentVersion, Document(" \r\n\t") })
            Require(ReleaseNotesContent.Parse(document) is null, "缺失、不匹配或无正文的版本声明必须拒绝");
        var reports = new List<string>();
        using var old = new MemoryStream(Encoding.UTF8.GetBytes("Version: 0.0.0\n旧正文"));
        Require(ReleaseNotesContent.Read(() => old, reports.Add) is null && reports.Count == 1,
            "不匹配的说明只记录并跳过，不能影响已提交更新");
        var manyCrLf = Document(string.Concat(Enumerable.Repeat("字\r\n", 6000)));
        Require(ReleaseNotesContent.Parse(manyCrLf) is null,
            "归一后正文不过长，但原始CRLF文本超过总长度时仍须拒绝");
        var prefix = Document("正文");
        var rawBoundary = prefix + new string(' ', ReleaseNotesFormat.MaximumDocumentCharacters - prefix.Length);
        Require(ReleaseNotesContent.Parse(rawBoundary) == "正文" &&
                ReleaseNotesContent.Parse("\uFEFF" + rawBoundary) is null,
            "原始总长度边界包含BOM，必须与发布预检一致");
    }

    public static void HistorySortsNumericallyAndPreservesBody()
    {
        var notes = ReleaseNotesFormat.ParseHistory(
            "\uFEFFVersion: 1.0.2\r\n\r\n第一段\r\n\r\n第二段 🙂\r\n\r\n" +
            "Version: 1.0.10\r补丁更新\r\rVersion: 1.1.0\n小版本更新\n");
        Require(notes.Select(note => note.Key.ToString()).SequenceEqual(new[] { "1.1.0", "1.0.10", "1.0.2" }),
            "应用应按三段数字倒序展示，历史文件的条目顺序不影响列表");
        Require(notes[2].Value == "第一段\n\n第二段 🙂", "正文应沿用单版公告的规范化规则");
    }

    public static void HistoryRejectsInvalidEntries()
    {
        const string valid = "Version: 1.0.2\n正文\n\n";
        HistoryFails(() => ReleaseNotesFormat.ParseHistory("前言\n" + valid), "首行");
        HistoryFails(() => ReleaseNotesFormat.ParseHistory(valid + valid), "v1.0.2 重复");
        foreach (var header in new[] { "Version: 1.0", "Version: 1.00.3", "Version: 1.0.3.0",
                     "Version: 1.0.2147483648", "version: 1.0.3", " Version: 1.0.3", "Version 1.0.3", "\uFEFFVersion: 1.0.3" })
            HistoryFails(() => ReleaseNotesFormat.ParseHistory(valid + header + "\n正文"), "第 2 条的版本标题");
        foreach (var body in new[] { " \r\n\t", "正文\0后续", "正文\ud800",
                     new string('字', ReleaseNotesFormat.MaximumBodyCharacters + 1),
                     string.Concat(Enumerable.Repeat("字\r\n", 6000)) })
            HistoryFails(() => ReleaseNotesFormat.ParseHistory(valid + "Version: 1.0.3\n" + body), "v1.0.3 的正文");
    }

    public static void HistoryRequiresCurrentVersionAndBody()
    {
        const string current = "Version: 1.0.10\r\n\r\n修复一\r\n修复二\r\n";
        const string older = "Version: 1.0.9\n旧版说明\n\n";
        const string currentBody = "修复一\n修复二";
        ReleaseNotesFormat.ValidateHistory(older + current, "1.0.10", currentBody);
        HistoryFails(() => ReleaseNotesFormat.ValidateHistory(current + "Version: 1.0.11\n未来说明", "1.0.10", currentBody),
            "高于程序版本");
        HistoryFails(() => ReleaseNotesFormat.ValidateHistory(older, "1.0.10", currentBody), "缺少 v1.0.10");
        HistoryFails(() => ReleaseNotesFormat.ValidateHistory(older + current, "1.0.10", "修复二"), "正文须与");
    }

    private static void HistoryFails(Action parse, string expectedMessage)
    {
        try { parse(); }
        catch (InvalidDataException error)
        {
            Require(error.Message.Contains(expectedMessage, StringComparison.Ordinal), $"历史公告错误提示不符：{error.Message}");
            return;
        }
        throw new InvalidOperationException($"应拒绝无效历史公告：{expectedMessage}");
    }

    private static string Document(string body) => "Version: " + ReleaseNotesContent.CurrentVersion + "\n\n" + body;

    public static void DisplayStatePreventsReentryAndConsumesOnlyRenderedWindow()
    {
        var state = new ReleaseNotesDisplayState();
        Require(!state.TryBegin(false, true, false, "说明") && !state.AlreadyShown,
            "普通启动不应消耗自动升级的展示状态");
        Require(state.TryBegin(true, true, false, "说明"), "首次满足门禁应允许展示");
        Require(!state.TryBegin(true, true, false, "说明") && !state.AlreadyShown,
            "显示中的重入不能创建第二个窗口");
        state.Complete(renderedOnce: false);
        Require(!state.AlreadyShown && state.TryBegin(true, true, false, "说明"),
            "构造或显示失败不能伪记为已经显示");
        state.Complete(renderedOnce: true);
        state.Complete(renderedOnce: false);
        Require(state.AlreadyShown && !state.TryBegin(true, true, false, "说明"),
            "实际显示后本进程只显示一次，重复完成不能清除状态");
    }

    public static void ConcurrentDisplayRequestsHaveOnlyOneWinner()
    {
        var state = new ReleaseNotesDisplayState();
        var winners = 0;
        Parallel.For(0, 32, _ =>
        {
            if (state.TryBegin(true, true, false, "说明")) Interlocked.Increment(ref winners);
        });
        Require(winners == 1, "并发显示请求只能有一个获得展示机会");
        state.Complete(renderedOnce: true);
        Require(state.AlreadyShown, "唯一显示完成后应保留已展示状态");
    }

    private sealed class ObservedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public bool WasDisposed { get; private set; }
        protected override void Dispose(bool disposing) { WasDisposed = true; base.Dispose(disposing); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
