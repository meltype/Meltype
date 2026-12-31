// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json;
using Meltype.Libraries.Chars;
using Meltype.Libraries.Lexicon;

namespace Meltype.Dictionary;

/// <summary>
/// 前の版の利用者のファイルを、ユーザー辞書の語に移す。起動したときに 1 回呼ぶ。
/// 移したらファイルの名前に .migrated を付け、次に起動したときに移し直さない。バックアップから元のファイルを戻したら、次に起動したときにまた移す。
/// userdict.txt を読めない・保存できない・元のファイルを読めないときは元のファイルをそのまま残し、次に起動したときにやり直す。
/// </summary>
internal static class UserDictionaryMigration
{
    // 前の版の定型文の記号の既定。設定で記号を変えていても、読みはこの記号で始める
    private const string Prefix = ";";

    // Mozc の品詞名 (ABBREVIATION)。前の版の定型文は ;名前 全体を打って出す語なので、略語の品詞にする
    private const string Shortened = "短縮よみ";

    /// <summary>定型文 (snippets.json。{"名前": "文"}) を、読み「;名前」の語に移す。</summary>
    public static void MoveSnippets(string path, UserDictionary dictionary)
    {
        List<string> multiLine = [];
        var moved = Move(path, "定型文", dictionary, text =>
        {
            List<UserWord> words = [];
            // 前の版は snippets.json を BOM 付きで保存していた。JsonDocument は BOM のあるバイト列を読めないので、文字列で渡す
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var snippet in json.RootElement.EnumerateObject())
            {
                if (snippet.Value.GetString() is not { Length: > 0 } value) continue;
                // userdict.txt は 1 行に 1 語なので、改行・タブの入った文は入らない。読みは小文字にする (変換は打った半角を小文字にして引く)
                if (TextChars.IsOneLine(value)) words.Add(new UserWord(Prefix + snippet.Name.ToLowerInvariant(), value, Shortened));
                else multiLine.Add(snippet.Name);
            }
            return words;
        });
        if (moved && multiLine.Count > 0)
            Diagnostics.Log.Warn($"改行・タブなどの制御文字の入った定型文はユーザー辞書に入らないので、移していません ({Path.GetFileName(path)}.migrated に残しています): {string.Join(", ", multiLine)}");
    }

    /// <summary>
    /// 「もしかして」の書き間違い (misspellings.txt。1 行に「誤り[Tab]正しい形」) を、読みが誤り・単語が正しい形の語に移す。
    /// 正しい形は読みなので、ひらがなだけの行 (たいく → たいいく) は移さない。単語にすると、漢字で書く語 (体育) がひらがなで最初の候補になる。
    /// もっと前の版の「正しい形」だけの行は、誤りの読みが無いので移さない。
    /// </summary>
    public static void MoveMisspellings(string path, UserDictionary dictionary)
    {
        var hiragana = 0;
        var moved = Move(path, "書き間違い", dictionary, text =>
        {
            var words = DictionarySource.LinesWithoutComments(text)
                .Select(line => line.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(parts => parts.Length >= 2)
                .Select(parts => new UserWord(KanaChars.ToHiragana(parts[0]), parts[1])).ToList();
            hiragana = words.RemoveAll(w => w.Word.All(KanaChars.IsHiraganaOrLongMark));
            return words;
        });
        if (moved && hiragana > 0)
            Diagnostics.Log.Warn($"正しい形がひらがなだけの書き間違い {hiragana} 件は、漢字の表記が分からないので、ユーザー辞書に移していません ({Path.GetFileName(path)}.migrated に残しています)。");
    }

    /// <summary>移したら true。what は、ログに出す中身の名前。</summary>
    private static bool Move(string path, string what, UserDictionary dictionary, Func<string, List<UserWord>> parse)
    {
        if (!File.Exists(path)) return false;
        try
        {
            var words = parse(File.ReadAllText(path));
            var added = dictionary.AddRange(words);
            File.Move(path, path + ".migrated", overwrite: true);
            Diagnostics.Log.Info($"{what} {added} 件をユーザー辞書に移しました (移さなかった登録済みの語・読みに使えない文字のある語: {words.Count - added} 件)。");
            return true;
        }
        catch (Exception ex)
        {
            // 利用者が書いた中身から出る例外は型で分けられない (Config.DataFile)
            var failed = $"{what} ({Path.GetFileName(path)}) をユーザー辞書に移せませんでした。次に起動したときにやり直します";
            if (Config.DataFile.IsFileError(ex) || Config.DataFile.IsBrokenContent(ex)) Diagnostics.Log.Warn($"{failed}: {ex.Message}");
            else Diagnostics.Log.Error($"{failed}: {ex}");
            return false;
        }
    }
}
