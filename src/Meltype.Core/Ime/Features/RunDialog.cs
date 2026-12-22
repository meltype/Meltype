// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Ime.Features;

/// <summary>
/// 「ファイル名を指定して実行」(<see cref="ImeFields.IsRunDialog"/>) の入力モード。入ったら英数にし、離れたら入る前のモードに戻す。
/// 英数ではキーを横取りせず自動判定もしない (<see cref="ImeFields.DetectsInDirect"/>) ので、打ったコマンドと Enter はそのままシェルに届く。
/// 日本語を含むパスは、ふつうの切り替え (半角/全角) で日本語にして打てる。
/// 入る前のモードを戻すのは、Meltype キーボードがすべての入力欄を 1 つの入力の本体で扱うため (戻さないと、元の入力欄でも英数のまま)。
/// 仕様と OS ごとの事実は docs/dev/TEXT_ENTRY.md。変更したら同じ PR で更新する。
/// </summary>
internal sealed class RunDialog : SessionMiddleware<RunDialog.State, SessionCore>
{
    /// <summary>実行ダイアログに入る前のモード (英数なら true)。実行ダイアログの外なら null。</summary>
    internal sealed record State(bool? DirectBefore);

    public override State Initial { get; } = new(DirectBefore: null);

    public override (State, TurnOutput) Handle(State state, Turn<SessionCore> turn, Next<SessionCore> next)
    {
        var core = turn.Core;
        var inDialog = turn.Active && ImeFields.IsRunDialog(core.State.Field);
        if (inDialog && state.DirectBefore is null)
        {
            state = new(core.Direct);
            core.CancelPending();
            core.SetDirect(true);
        }
        else if (!inDialog && state.DirectBefore is { } directBefore)
        {
            state = new(null);
            core.SetDirect(directBefore);
        }
        return (state, next(turn));
    }
}
