// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Libraries.CodeText;

namespace Meltype.Ime.Features;

/// <summary>先頭か空白の直後の /command・$skill・@ファイル名 は、変換せずにそのままアプリへ渡す (#193)。</summary>
internal sealed class SigilWords : StatelessMiddleware<Turn>
{
    public override TurnOutput Handle(Turn turn, Next<Turn> next)
    {
        if (!turn.Active || turn.Key is not { } key) return next(turn);
        var core = turn.Core;
        var (state, before) = (core.State, core.FieldBefore);
        var settings = core.Settings;
        var lineKind = CodeLines.KindForKey(state, before, settings);
        // コードの入力欄 (ターミナルの AI の入力行も) の @ は、メンションでなくファイル名・注釈 (@src/app.ts・@param) なので、設定によらず対象にする
        var atSigil = settings.EnglishMentions || lineKind is not null;
        var slashAtStart = SlashAtStart(state, key.Char, key.Modifier, before, lineKind, atSigil, settings);
        if (!slashAtStart && PassesSigilWord(state, key.Char, key.Modifier, before, lineKind, atSigil, settings)) return core.PassThrough();
        return slashAtStart ? core.ComposeKey(key, slashAtStart: true) : next(turn);
    }

    /// <summary>
    /// 打ち始めの / を中黒 (・) にするか。先頭か空白の直後の /command・$skill・@ファイル名 は、変換せずにそのままアプリへ渡す (#193) が、
    /// 文章の入力欄の / は、変換ボックスに ・ として入れる。Space で / にすると、続く名前はそのまま渡す。
    /// コードの中とターミナルの AI の入力行では /command を使うので、打ち始めの / を ・ にしない。
    /// </summary>
    private static bool SlashAtStart(ImeSessionState state, char? ch, bool modifier, string? before, LineKind? lineKind, bool atSigil, Settings settings)
    {
        var comment = lineKind == LineKind.Comment;
        var passesSlash = state.Code is not { JapaneseLine: true } && lineKind is LineKind.Code or LineKind.Prompt;
        return !modifier && !CompositionController.IsComposing(state.Composition) && ch is '/' && !passesSlash && !SigilWord.InNameAfter(before, comment, atSigil) && settings.SigilWordsDirect &&
            SigilWord.PassesAfter(before, '/', comment, atSigil);
    }

    /// <summary>先頭か空白の直後の記号と、続く名前の文字か。自分で確定したパスの後ろは、アプリへ直接入力中の補完名の続きではない。</summary>
    private static bool PassesSigilWord(ImeSessionState state, char? ch, bool modifier, string? before, LineKind? lineKind, bool atSigil, Settings settings) =>
        !modifier && !CompositionController.IsComposing(state.Composition) && ch is { } c && settings.SigilWordsDirect && before is not null &&
        SigilWord.PassesAfter(before, c, lineKind == LineKind.Comment, atSigil) && !CompositionContext.AfterCommittedPath(state.Composition, before);
}
