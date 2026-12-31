// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;

namespace Meltype.Conversion.Engines;

/// <summary>
/// ユーザー辞書の品詞名 → Mozc の品詞名と品詞。Mozc の品詞名 (user_pos.def) と、ほかの日本語入力 (Microsoft IME・ATOK など) の品詞名
/// (third_party_pos_map.def) を、Mozc の辞書の取り込み (dictionary/user_dictionary_importer.cc の ConvertEntry) と同じ規則で読み替える。
/// 表は native/mozc/src/data/rules の、Mozc の版 (MOZC_COMMIT) の写し。
/// </summary>
internal static class MozcPos
{
    /// <summary>品詞名 (Mozc とほかの日本語入力) → Mozc の品詞名。Mozc で使わない品詞は null。</summary>
    private static readonly Lazy<FrozenDictionary<string, string?>> s_names = new(() =>
    {
        // user_pos.def は 1 行に「品詞名 enum の名前 活用…」(活用形ごとに同じ品詞名の行が続く)
        var names = Rows("user_pos.def").Select(columns => columns[0]).Distinct().ToDictionary(name => name, name => (string?)name, StringComparer.Ordinal);
        // third_party_pos_map.def は 1 行に「ほかの日本語入力の品詞名 Mozc の品詞名」(Mozc の品詞名が無い行は、その品詞の語を捨てる)
        foreach (var columns in Rows("third_party_pos_map.def")) names.TryAdd(columns[0], columns.Length > 1 ? columns[1] : null);
        return names.ToFrozenDictionary(StringComparer.Ordinal);
    });

    /// <summary>品詞名の Mozc の品詞名。Mozc で使わない品詞 (表で捨てる品詞) は null、知らない品詞名は名詞 (語を落とさない)。</summary>
    public static string? NameOf(string pos)
    {
        // ConvertEntry と同じく全角英数を半角・半角カナを全角にし、「:」の後ろ (ロケール) と ATOK の自動登録の印 ($・*) を除く
        var name = pos.Normalize(System.Text.NormalizationForm.FormKC).Split(':', 2)[0];
        if (name.EndsWith('$')) name = name[..^1];
        if (name.EndsWith('*')) name = name[..^1];
        return s_names.Value.TryGetValue(name, out var known) ? known : Meltype.Dictionary.UserWord.Noun;
    }

    private static IEnumerable<string[]> Rows(string name) => Lines(name).Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Mozc の表 (native/mozc/src/data/rules) の、コメントでない行。</summary>
    internal static IEnumerable<string> Lines(string name)
    {
        using var stream = typeof(MozcPos).Assembly.GetManifestResourceStream("Meltype.mozc." + name)
            ?? throw new InvalidOperationException($"Mozc の品詞の表 {name} が埋め込まれていません");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && !line.StartsWith('#')) yield return line;
        }
    }
}
