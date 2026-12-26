// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Composition;

namespace Meltype.Ime.Features;

/// <summary>変換ボックスに入れずに、未確定の内容を確定してからアプリに通す文字 (複数のスカラーの文字・結合文字・補助面の文字) と不正な文字。</summary>
internal sealed class CharacterPassThrough : StatelessMiddleware<SessionCore>
{
    public override TurnOutput Handle(Turn<SessionCore> turn, Next<SessionCore> next) =>
        turn.Active && turn.Key is { Key: var key } && Passes(turn.Core, key) is { } passed ? passed : next(turn);

    private static SessionResult? Passes(SessionCore core, ImeKey key)
    {
        // 複数のスカラーの文字 (アプリが元のイベントで入れる): 確定の仕方は先頭のスカラーで決まる
        if (key.Text is { Length: > 0 } text && Rune.DecodeFromUtf16(text, out var first, out _) == System.Buffers.OperationStatus.Done)
            return core.CommitAndPassThrough(first);
        // 不正な Unicode (負数・単独サロゲート・上限超過) は、状態を変えずにアプリへそのまま渡す
        if (key.Ch != 0 && !Rune.IsValid(key.Ch)) return core.PassThrough();
        // 結合文字は、未確定の表示に取り込まない。補助面の文字 (絵文字など) は char に入らない
        return key.Ch >= 0x10000 || CompositionController.IsCombining(new Rune(key.Ch)) ? core.CommitAndPassThrough(new Rune(key.Ch)) : null;
    }
}
