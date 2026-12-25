// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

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
        // after は、出来事をそのまま渡す打鍵の、後ろの段の出来事
        return (stepped, Run(strokes, after.Key is not null, stroke => next(stroke is Stroke.Through ? after : after with { Event = EventOf(stroke, after.Key) }),
            () => core.Unchanged()));
    }

    /// <summary>
    /// 打鍵を順に後ろの段に渡し (send)、確定をつなげた結果を返す。打鍵が無ければ unchanged の結果。
    /// 出来事のキーをアプリに通すか (consumed) は、出来事をそのまま渡した打鍵の結果で決め、そのまま渡す打鍵が無ければ配列が受け持った (通さない)。
    /// 押したキー (fromPress は出来事がキーの押下か) から作った英字キー (SKY 配列) を後ろの段が通したら (英語の自動判定で英字のまま通す所)、
    /// 押したキーをそのままアプリに通し、残りの打鍵は渡さない。
    /// </summary>
    internal static TurnOutput Run(IEnumerable<Stroke> strokes, bool fromPress, Func<Stroke, TurnOutput> send, Func<TurnOutput> unchanged)
    {
        var outputs = new List<TurnOutput>();
        var consumed = true;
        foreach (var stroke in strokes)
        {
            var output = send(stroke);
            outputs.Add(output);
            if (stroke is Stroke.Through) consumed = output.Result.Consumed;
            else if (stroke is Stroke.Key && fromPress && !output.Result.Consumed)
            {
                consumed = false;
                break;
            }
        }
        var last = outputs.Count > 0 ? outputs[^1] : unchanged();
        return last with { Result = last.Result with { Consumed = consumed, Commits = [.. outputs.SelectMany(output => output.Result.Commits)] } };
    }

    /// <summary>配列が出した打鍵 (そのまま渡す打鍵を除く) の出来事。英字キーは、押したキー (pressed。押下の出来事でなければ null) の繰り返しを受け継ぐ。</summary>
    private static SessionEvent EventOf(Stroke stroke, PressedKey? pressed) => stroke switch
    {
        Stroke.Key(var vk, var ch) => new SessionEvent.Key(new PressedKey(vk, ch ?? 0, null, false, false, false, false, pressed?.Repeat == true)),
        Stroke.Kana(var kana) => new SessionEvent.Kana(kana),
        Stroke.ReplaceLast(var previous, var next, var otherwise) => new SessionEvent.ReplaceLast(previous, next, otherwise),
        _ => throw new InvalidOperationException(),
    };
}
