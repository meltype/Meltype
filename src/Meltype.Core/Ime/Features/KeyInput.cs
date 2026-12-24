// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Input;

namespace Meltype.Ime.Features;

/// <summary>
/// キー入力層 (<see cref="KeyLayer"/>) の状態 (保留している文字キー・押したままのシフトのキー・前置シフト) を持ち、出した打鍵を処理する。
/// 英字キーの打鍵 (SKY 配列・単独で離した親指キー) は、キーを押したことにして次のミドルウェアに渡し、ローマ字で打ったキーと同じ経路を通す。
/// かなは読みとして変換ボックスに入れる (<see cref="SessionCore.ComposeKana"/>)。
/// </summary>
internal sealed class KeyInput : SessionMiddleware<KeyLayerState, SessionCore>
{
    public override KeyLayerState Initial => KeyLayerState.Empty;

    public override (KeyLayerState State, TurnOutput Output) Handle(KeyLayerState state, Turn<SessionCore> turn, Next<SessionCore> next)
    {
        var core = turn.Core;
        KeyFact? fact = turn.Event switch
        {
            // 押下の Vk が 0 のキーは、フロントがキーを知らずに文字だけで送った (端末・Android の画面のキー)。離したことは届かない
            ImeEvent.KeyPressed { Key: var original } when turn.Key is { } key =>
                new KeyFact.Press(KeyLayer.Position(key.Vk, original.Physical), key.Key.Shift, !key.Modifier, original.Repeat, core.Env.NowMs, Tapped: original.Vk == 0),
            ImeEvent.KeyReleased { Key: var released } => new KeyFact.Release(KeyLayer.Position(ToggleShortcut.NormalizeKey(released.Vk), released.Physical)),
            ImeEvent.CommitRequested or ImeEvent.WithCaret { Caret: { FocusEntered: true } or { FocusLeft: true } } => new KeyFact.Flush(),
            _ => null,
        };
        if (fact is null) return (state, next(turn));
        // 英数と、英数で通るコードの行では配列を使わない (キーはそのまま CodeLineKeys などに渡す)
        var layout = turn.Active && core.ShowsJapanese() && core.Settings.Enabled ? KeyLayout.Of(core.Settings.InputLayout) : KeyLayout.NoLayout;
        var (after, strokes) = KeyLayer.Step(layout, state, fact);
        return (after, Run(turn, strokes, next));
    }

    private static TurnOutput Run(Turn<SessionCore> turn, IEnumerable<Stroke> strokes, Next<SessionCore> next)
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
                    var pressed = new ImeKey { Vk = vk, Ch = ch ?? 0, Repeat = turn.Event is ImeEvent.KeyPressed { Key.Repeat: true } };
                    var e = new ImeEvent.KeyPressed(pressed) { Instance = turn.Event.Instance, Field = turn.Event.Field, ImeOpen = turn.Event.ImeOpen };
                    output = next(turn with { Event = e, Key = new SessionKey(pressed, vk) });
                    // SKY 配列の英字キーを通した (コードの行・英語の自動判定で英字のまま通す所) なら、押したキーをそのままアプリに通す。通すかは最初の英字キーで決まる
                    if (!output.Result.Consumed && turn.Event is ImeEvent.KeyPressed)
                    {
                        commits.AddRange(output.Result.Commits);
                        return output with { Result = output.Result with { Commits = commits } };
                    }
                    break;
                case Stroke.Kana(var kana):
                    output = core.ComposeKana(kana);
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
