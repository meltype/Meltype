// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Input;

namespace Meltype.Ime.Features;

/// <summary>
/// キー入力層 (<see cref="KeyLayer"/>)。配列のキーを、置き換えた英字のキーを 1 つずつ押したことにして次のミドルウェアに渡す。
/// 置き換えた英字は、ローマ字で打った英字と同じ経路 (コードの行・英語の判定・ローマ字の表) を通る。
/// </summary>
internal sealed class KeyInput : StatelessMiddleware<SessionCore>
{
    public override TurnOutput Handle(Turn<SessionCore> turn, Next<SessionCore> next)
    {
        if (turn.Key is not { } key) return next(turn);
        var layout = KeyLayout.Of(turn.Core.Settings.RomajiLayout);
        if (KeyLayer.Step(layout, key.Vk, key.Key.Physical, plain: !key.Key.Shift && !key.Modifier) is not { } letters) return next(turn);
        var commits = new List<TextEdit>();
        TurnOutput? output = null;
        foreach (var c in letters)
        {
            output = next(turn with { Key = new SessionKey(key.Key with { Vk = 0, Ch = c, Physical = null }, InputModes.VirtualKeyOf(c)) });
            commits.AddRange(output.Result.Commits);
            // 通した (英数・受け持たない入力欄・コードの行) 打鍵で止め、押したキーをそのままアプリに通す。通すかは最初の打鍵で決まる
            if (!output.Result.Consumed) break;
        }
        return output! with { Result = output.Result with { Commits = commits } };
    }
}
