// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Input;

namespace Meltype.Ime;

/// <summary>
/// キー入力層。前の段の出来事 (<see cref="RawTurn"/>) を、後ろの段の出来事 (<see cref="Turn"/>) にする段の境目。層の形は Turn.cs の先頭のコメント。
/// 配列 (<see cref="KeyLayer"/>) の状態 (保留している文字キー・押したままのシフトのキー・前置シフト) は <see cref="SessionStates.Layer"/> に置く。
/// 英字キーの打鍵 (SKY 配列・単独で離した親指キー) は、キーを押したことにして後ろの段に渡し、ローマ字で打ったキーと同じ経路を通す。
/// </summary>
internal static class KeyInput
{
    public static (KeyLayerState State, TurnOutput Output) Handle(KeyLayerState state, RawTurn turn, Next<Turn> next)
    {
        var core = turn.Core;
        var (fact, through) = turn.Event.Match(new ImeEvent.Cases<(KeyFact?, SessionEvent)>
        {
            // 押下の Vk が 0 のキーは、フロントがキーを知らずに文字だけで送った (端末・Android の画面のキー)。離したことは届かない
            KeyPressed = pressed => turn.Key is { } key
                ? (new KeyFact.Press(KeyLayer.Position(key.Vk, pressed.Key.Physical), key.Key.Shift, !key.Modifier, pressed.Key.Repeat, core.Env.NowMs, Tapped: pressed.Key.Vk == 0),
                    new SessionEvent.Key(new PressedKey(key.Vk, key.Key.Ch, key.Key.Text, key.Key.Shift, key.Key.Ctrl, key.Key.Alt, key.Key.Command, key.Key.Repeat)))
                : throw new InvalidOperationException("押したキーが KeyNormalization を通っていない"),
            KeyReleased = released => (new KeyFact.Release(KeyLayer.Position(ToggleShortcut.NormalizeKey(released.Key.Vk), released.Key.Physical)),
                new SessionEvent.Released(released.Key.Vk, released.Key.Interrupted)),
            NonKey = other => (other is ImeEvent.CommitRequested or ImeEvent.WithCaret { Caret: { FocusEntered: true } or { FocusLeft: true } } ? new KeyFact.Flush() : null,
                new SessionEvent.Other(other)),
        });
        var after = new Turn(through, core) { Active = turn.Active, Field = turn.Event.Field };
        if (fact is null) return (state, next(after));
        // 英数と、英数で通るコードの行では配列を使わない (キーはそのまま CodeLineKeys などに渡す)
        var layout = turn.Active && core.ShowsJapanese() && core.Settings.Enabled ? KeyLayout.Of(core.Settings.InputLayout) : KeyLayout.NoLayout;
        var (stepped, strokes) = KeyLayer.Step(layout, state, fact);
        return (stepped, Run(after, turn.Event is ImeEvent.KeyPressed { Key.Repeat: true }, turn.Event is ImeEvent.KeyPressed, strokes, next));
    }

    /// <param name="turn">出来事をそのまま渡す打鍵 (<see cref="Stroke.Through"/>) の、後ろの段の出来事。</param>
    /// <param name="repeat">キーを押したままの繰り返しか。</param>
    /// <param name="press">出来事がキーの押下か。</param>
    private static TurnOutput Run(Turn turn, bool repeat, bool press, IEnumerable<Stroke> strokes, Next<Turn> next)
    {
        var core = turn.Core;
        var commits = new List<TextEdit>();
        TurnOutput? output = null;
        // 出来事をそのまま使う打鍵が無ければ、配列が受け持った (押したキーをアプリに通さない)
        var consumed = true;
        foreach (var stroke in strokes)
        {
            switch (stroke)
            {
                case Stroke.Through:
                    output = next(turn);
                    consumed = output.Result.Consumed;
                    break;
                case Stroke.Key(var vk, var ch):
                    output = next(turn with { Event = new SessionEvent.Key(new PressedKey(vk, ch ?? 0, null, false, false, false, false, repeat)) });
                    // SKY 配列の英字キーを通した (コードの行・英語の自動判定で英字のまま通す所) なら、押したキーをそのままアプリに通す。通すかは最初の英字キーで決まる
                    if (!output.Result.Consumed && press)
                    {
                        commits.AddRange(output.Result.Commits);
                        return output with { Result = output.Result with { Commits = commits } };
                    }
                    break;
                case Stroke.Kana(var kana):
                    output = next(turn with { Event = new SessionEvent.Kana(kana) });
                    break;
                default:
                    throw new InvalidOperationException();
            }
            commits.AddRange(output.Result.Commits);
        }
        var last = output ?? new TurnOutput(core.Unchanged());
        return last with { Result = last.Result with { Consumed = consumed, Commits = commits } };
    }
}
