// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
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
    private static readonly KeyFact.Flush FlushFact = new();

    public static (KeyLayerState State, TurnOutput Output) Handle(KeyLayerState state, RawTurn turn, Next<Turn> next)
    {
        var core = turn.Core;
        var e = turn.Event;
        SessionEvent through;
        bool hasFact;
        switch (e)
        {
            case ImeEvent.KeyPressed:
                if (turn.Key is not { } key) throw new InvalidOperationException("押したキーが KeyNormalization を通っていない");
                through = new SessionEvent.Key(new PressedKey(key.Vk, key.Key.Ch, key.Key.Text, key.Key.Shift, key.Key.Ctrl, key.Key.Alt, key.Key.Command, key.Key.Repeat));
                hasFact = true;
                break;
            case ImeEvent.KeyReleased released:
                through = new SessionEvent.Released(released.Key.Vk, released.Key.Interrupted);
                hasFact = true;
                break;
            case ImeEvent.NonKey other:
                through = new SessionEvent.Other(other);
                hasFact = other is ImeEvent.CommitRequested or ImeEvent.WithCaret { Caret: { FocusEntered: true } or { FocusLeft: true } };
                break;
            default:
                throw new InvalidOperationException();
        }
        var after = new Turn(through, core) { Active = turn.Active, Field = e.Field };
        if (!hasFact) return (state, next(after));
        // 英数と、英数で通るコードの行では配列を使わない (キーはそのまま CodeLineKeys などに渡す)
        var layout = turn.Active && core.ShowsJapanese() && core.Settings.Enabled ? KeyLayout.Of(core.Settings.InputLayout) : KeyLayout.NoLayout;
        if (layout is KeyLayout.None && state.Typing is not KeyLayerState.Partial.Chord) return (KeyLayerState.Empty, next(after));
        KeyFact fact = e switch
        {
            // 押下の Vk が 0 のキーは、フロントがキーを知らずに文字だけで送った (端末・Android の画面のキー)。離したことは届かない
            ImeEvent.KeyPressed pressed => new KeyFact.Press(KeyLayer.Position(turn.Key!.Vk, pressed.Key.Physical), turn.Key.Key.Shift, !turn.Key.Modifier, pressed.Key.Repeat, pressed.Key.PressedMs ?? core.Env.NowMs, Tapped: pressed.Key.Vk == 0),
            ImeEvent.KeyReleased released => new KeyFact.Release(KeyLayer.Position(ToggleShortcut.NormalizeKey(released.Key.Vk), released.Key.Physical)),
            _ => FlushFact,
        };
        var (stepped, strokes) = KeyLayer.Step(layout, state, fact);
        // after は、出来事をそのまま渡す打鍵の、後ろの段の出来事
        return (stepped, Run(strokes, after, next, core));
    }

    private static TurnOutput Run(ImmutableArray<Stroke> strokes, Turn after, Next<Turn> next, SessionCore core)
    {
        if (strokes.Length == 0) return core.ConsumeKey();
        if (strokes.Length == 1)
        {
            var single = strokes[0];
            var output = next(single is Stroke.Through ? after : after with { Event = EventOf(single, after.Key) });
            var consumed = single is Stroke.Through || (single is Stroke.Key && after.Key is not null) ? output.Result.Consumed : true;
            return output.Result.Consumed == consumed ? output : output with { Result = output.Result with { Consumed = consumed } };
        }
        var fromPress = after.Key is not null;
        TurnOutput? last = null;
        IReadOnlyList<TextEdit>? firstCommits = null;
        List<TextEdit>? allCommits = null;
        var multiConsumed = true;
        for (var i = 0; i < strokes.Length; i++)
        {
            var stroke = strokes[i];
            var output = next(stroke is Stroke.Through ? after : after with { Event = EventOf(stroke, after.Key) });
            last = output;
            AppendCommits(output.Result.Commits, ref firstCommits, ref allCommits);
            if (stroke is Stroke.Through) multiConsumed = output.Result.Consumed;
            else if (stroke is Stroke.Key && fromPress && !output.Result.Consumed)
            {
                multiConsumed = false;
                break;
            }
        }
        var commits = (IReadOnlyList<TextEdit>?)allCommits ?? firstCommits ?? [];
        return last! with { Result = last.Result with { Consumed = multiConsumed, Commits = commits } };
    }

    /// <summary>
    /// 打鍵を順に後ろの段に渡し (send)、確定をつなげた結果を返す。打鍵が無ければ unchanged の結果。
    /// 出来事のキーをアプリに通すか (consumed) は、出来事をそのまま渡した打鍵の結果で決め、そのまま渡す打鍵が無ければ配列が受け持った (通さない)。
    /// 押したキー (fromPress は出来事がキーの押下か) から作った英字キー (SKY 配列) を後ろの段が通したら (英語の自動判定で英字のまま通す所)、
    /// 押したキーをそのままアプリに通し、残りの打鍵は渡さない。
    /// </summary>
    internal static TurnOutput Run(IEnumerable<Stroke> strokes, bool fromPress, Func<Stroke, TurnOutput> send, Func<TurnOutput> unchanged)
    {
        TurnOutput? last = null;
        IReadOnlyList<TextEdit>? firstCommits = null;
        List<TextEdit>? allCommits = null;
        var consumed = true;
        foreach (var stroke in strokes)
        {
            var output = send(stroke);
            last = output;
            AppendCommits(output.Result.Commits, ref firstCommits, ref allCommits);
            if (stroke is Stroke.Through) consumed = output.Result.Consumed;
            else if (stroke is Stroke.Key && fromPress && !output.Result.Consumed)
            {
                consumed = false;
                break;
            }
        }
        if (last is null)
        {
            var u = unchanged();
            return u.Result.Consumed && u.Result.Commits.Count == 0 ? u : u with { Result = u.Result with { Consumed = true, Commits = [] } };
        }
        var commits = (IReadOnlyList<TextEdit>?)allCommits ?? firstCommits ?? [];
        return last with { Result = last.Result with { Consumed = consumed, Commits = commits } };
    }

    private static void AppendCommits(IReadOnlyList<TextEdit> stepCommits, ref IReadOnlyList<TextEdit>? firstCommits, ref List<TextEdit>? allCommits)
    {
        if (stepCommits.Count == 0) return;
        if (firstCommits is null)
        {
            firstCommits = stepCommits;
            return;
        }
        allCommits ??= [.. firstCommits];
        allCommits.AddRange(stepCommits);
    }

    /// <summary>配列が出した打鍵 (そのまま渡す打鍵を除く) の出来事。英字キーは、押したキー (pressed。押下の出来事でなければ null) の繰り返しを受け継ぐ。</summary>
    private static SessionEvent EventOf(Stroke stroke, PressedKey? pressed) => stroke switch
    {
        Stroke.Key(var vk, var ch) => new SessionEvent.Key(new PressedKey(vk, ch ?? 0, null, false, false, false, false, pressed?.Repeat == true)),
        Stroke.Kana(var rewrite) => new SessionEvent.Kana(rewrite),
        _ => throw new InvalidOperationException(),
    };
}
