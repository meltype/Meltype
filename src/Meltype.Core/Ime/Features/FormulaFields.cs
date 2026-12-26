// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;

namespace Meltype.Ime.Features;

/// <summary>
/// 数式の入力欄 (<see cref="ImeFields.IsFormula"/>。TSF の IS_FORMULA・IS_FORMULA_NUMBER) の入力モード。
/// 入ったら英数にして、関数名 (sin) や変数 (a) をローマ字にしない。受け持ったままなので、数式の中でも 半角/全角 で日本語を打てる
/// (数字の欄のように受け持たないと、日本語に切り替える手段が無くなる)。
/// 出たら、入る前に日本語だったときだけ日本語に戻す。Word の数式は本文の中にあり、本文と数式を行き来するたびに切り替えずに済むように。
/// 仕様は docs/dev/TEXT_ENTRY.md。変更したら同じ PR で更新する。
/// </summary>
internal sealed class FormulaFields : SessionMiddleware<FormulaFields.State, SessionCore>
{
    /// <summary>前の出来事の入力欄が数式だったか・数式に入る前に日本語だったか。</summary>
    internal sealed record State(bool Formula, bool JapaneseBefore);

    public override State Initial { get; } = new(Formula: false, JapaneseBefore: false);

    public override (State, TurnOutput) Handle(State state, Turn<SessionCore> turn, Next<SessionCore> next)
    {
        var composition = turn.Core.State.Composition;
        var formula = ImeFields.IsFormula(turn.Core.State.Field);
        var japaneseBefore = state.JapaneseBefore;
        if (formula && !state.Formula)
        {
            japaneseBefore = !CompositionController.IsDirect(composition);
            CompositionController.SetDirect(composition, true);
        }
        else if (!formula && state.Formula && japaneseBefore) CompositionController.SetDirect(composition, false);
        return (new(formula, formula && japaneseBefore), next(turn));
    }
}
