// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using System.Text.Json.Serialization;

namespace Meltype.ClipboardHistory;

internal enum ClipboardKind
{
    [JsonStringEnumMemberName("text")] Text,
    [JsonStringEnumMemberName("link")] Link,
    [JsonStringEnumMemberName("rich")] Rich,
    [JsonStringEnumMemberName("image")] Image,
    // 画像として扱えない取り込んだ実体 (PDF など)。種類の絞り込みには含めず「すべて」にだけ出す。
    [JsonStringEnumMemberName("file")] File,
}
internal enum ClipboardFilter { All, Text, Link, Rich, Image }
internal enum ClipboardFieldAccess { NoField, Allowed, Blocked }
internal enum ClipboardAccessState
{
    [JsonStringEnumMemberName("appDisabled")] AppDisabled,
    [JsonStringEnumMemberName("osDenied")] OsDenied,
    [JsonStringEnumMemberName("allowed")] Allowed,
}

internal static class ClipboardLimits
{
    public const long RetentionMs = 30L * 24 * 60 * 60 * 1000;
    public const int MaxText = 200_000;
    public const int MaxMediaBytes = 16 * 1024 * 1024;
    public const int MaxItemsPerCapture = 8;
    public const long PillMaxOfferAgeMs = 5L * 60 * 1000;
}

internal sealed record ClipboardRuntimeState(long Generation = 0, long EnabledAtMs = 0, string? ConsumedCopyToken = null);

internal sealed record ClipboardState(bool Enabled, long Generation, long EnabledAtMs)
{
    // キーボードは、表示中の履歴を貼り付ける直前にもこの値で期限を確かめる。
    public long RetentionMs { get; } = ClipboardLimits.RetentionMs;
}

internal sealed record ClipboardField(bool IsNoField = false, bool IsPassword = false, bool IsPrivate = false,
    string? PackageName = null, long? EditorId = null)
{
    [JsonIgnore]
    public ClipboardFieldAccess Access => IsPassword || IsPrivate ? ClipboardFieldAccess.Blocked
        : IsNoField ? ClipboardFieldAccess.NoField : ClipboardFieldAccess.Allowed;
}

internal sealed record HistoryClip(
    long Id, ClipboardKind Kind, [property: JsonRequired] string Text, string? Html,
    [property: JsonRequired] string Mime, string? FileName, string? StoredName, long CreatedAtMs, string? SourcePackage = null)
{
    public bool IsMedia => Kind is ClipboardKind.Image or ClipboardKind.File;
    public bool CanCleanUrl => Kind == ClipboardKind.Link && ClipboardUrl.StripParameters(Text) != Text;

    public bool IsRetained(long nowMs) => CreatedAtMs >= nowMs - ClipboardLimits.RetentionMs;
    public string CopyToken() => CopyToken(Id, CreatedAtMs);
    public static string CopyToken(long id, long createdAt) => string.Create(CultureInfo.InvariantCulture, $"{id}:{createdAt}");
}

internal sealed record ClipboardCaptureItem(
    string? Text = null, string? Html = null, string? Uri = null, string? Mime = null,
    string? FileName = null, string? StoredName = null, string? ProviderPackage = null);

internal sealed record ClipboardEntry(
    [property: JsonRequired] HistoryClip Clip, string? MediaHash = null);

internal sealed record ClipboardHistoryData(
    long NextId, [property: JsonRequired, JsonPropertyName("clips")] ClipboardEntry[] Entries);
