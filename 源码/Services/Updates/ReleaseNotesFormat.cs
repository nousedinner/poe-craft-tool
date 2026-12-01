#nullable enable
#if !NET
// RoslynCodeTaskFactory 直接编译此文件，无 SDK 的隐式 using 与框架常量。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
#endif
using System.Text.RegularExpressions;

namespace ShiKe.Services.Updates;

/// <summary>运行时与发布准备共用的版本说明格式；版本头不进入用户看到的正文。</summary>
internal static class ReleaseNotesFormat
{
    internal const int MaximumBodyCharacters = 12000;
    internal const int MaximumDocumentCharacters = MaximumBodyCharacters + 128;
    private const string VersionPrefix = "Version: ";
    private static readonly Regex VersionPattern = new(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z");
    // Also locate malformed headers and keep the original line endings for per-entry length checks.
    private static readonly Regex HistoryHeaders = new(
        @"(?:\A|(?<=[\r\n]))(?:[^\S\r\n]|\uFEFF)*Version\b[^\r\n]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string? Parse(string? text, string expectedVersion)
    {
        if (text is null || text.Length > MaximumDocumentCharacters || !VersionPattern.IsMatch(expectedVersion)) return null;
        var normalized = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        var newline = normalized.IndexOf('\n');
        if (newline < 0 || normalized.Substring(0, newline) != VersionPrefix + expectedVersion) return null;
        var body = normalized.Substring(newline + 1).Trim();
        if (body.Length == 0 || body.Length > MaximumBodyCharacters) return null;
        for (var index = 0; index < body.Length; index++)
        {
            var character = body[index];
            if (char.IsControl(character) && character is not ('\n' or '\t')) return null;
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= body.Length || !char.IsLowSurrogate(body[++index])) return null;
            }
            else if (char.IsLowSurrogate(character)) return null;
        }
        return body;
    }

    internal static IReadOnlyList<KeyValuePair<Version, string>> ParseHistory(string text)
    {
        var headers = HistoryHeaders.Matches(text);
        if (headers.Count == 0 || headers[0].Index != 0)
            throw new InvalidDataException("首行须为 Version: 三段版本号。");

        var notes = new Dictionary<Version, string>();
        for (var index = 0; index < headers.Count; index++)
        {
            var header = headers[index];
            var title = index == 0 ? header.Value.TrimStart('\uFEFF') : header.Value;
            var label = title.StartsWith(VersionPrefix, StringComparison.Ordinal)
                ? title.Substring(VersionPrefix.Length)
                : "";
            if (!VersionPattern.IsMatch(label) || !Version.TryParse(label, out var version))
                throw new InvalidDataException($"第 {index + 1} 条的版本标题无效，应为 Version: 三段版本号。");
            if (notes.ContainsKey(version))
                throw new InvalidDataException($"v{version} 重复，请只保留一条公告。");

            var end = index + 1 < headers.Count ? headers[index + 1].Index : text.Length;
            var body = Parse(text.Substring(header.Index, end - header.Index), label)
                ?? throw new InvalidDataException($"v{version} 的正文无效，请检查正文长度和控制字符。");
            notes.Add(version, body);
        }
        return notes.OrderByDescending(note => note.Key).ToArray();
    }

    internal static void ValidateHistory(string text, string currentVersion, string? currentBody)
    {
        var latest = ParseHistory(text)[0];
        var current = Version.Parse(currentVersion);
        if (latest.Key > current)
            throw new InvalidDataException($"v{latest.Key} 高于程序版本 v{current}，请更正版本号或移除此条公告。");
        if (latest.Key != current)
            throw new InvalidDataException($"缺少 v{current}，请将其标题和正文加入历史公告。");
        if (latest.Value != currentBody)
            throw new InvalidDataException($"v{current} 的正文须与本次 ReleaseNotes.txt 一致。");
    }
}

#if !NET
public sealed class ValidateReleaseNotesHistory : Microsoft.Build.Utilities.Task
{
    [Microsoft.Build.Framework.Required] public string HistoryFile { get; set; } = "";
    [Microsoft.Build.Framework.Required] public string NotesFile { get; set; } = "";
    [Microsoft.Build.Framework.Required] public string ExpectedVersion { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            var encoding = new UTF8Encoding(false, true);
            var history = encoding.GetString(File.ReadAllBytes(HistoryFile));
            var currentBody = ReleaseNotesFormat.Parse(encoding.GetString(File.ReadAllBytes(NotesFile)), ExpectedVersion);
            ReleaseNotesFormat.ValidateHistory(history, ExpectedVersion, currentBody);
            return true;
        }
        catch (Exception error)
        {
            Log.LogError("历史更新公告校验失败，请检查 ReleaseNotesHistory.txt：" + error.Message);
            return false;
        }
    }
}
#endif
