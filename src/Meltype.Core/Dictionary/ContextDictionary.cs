// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Lexicon;

namespace Meltype.Dictionary;

/// <summary>文脈の手がかり辞書 (同梱の dictionaries/special/contexts.txt とユーザーの contexts.txt)。規則は変換エンジンが当てる (MozcZenzaiEngine.ContextRules)。</summary>
internal static class ContextDictionary
{
    /// <summary>コメントを除いた行。</summary>
    public static List<string> Lines(string? userDirectory)
    {
        List<string> lines = [.. DictionarySource.LinesWithoutComments(DictionarySource.ReadEmbedded("contexts.txt"))];
        Config.DataFile.LoadUserText(userDirectory, "contexts.txt", "ユーザーの文脈辞書", text => lines.AddRange(DictionarySource.LinesWithoutComments(text)));
        return lines;
    }
}
