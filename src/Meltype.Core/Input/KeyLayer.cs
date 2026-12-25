// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

// キーの位置から打鍵を置き換える (配列) だけを受け持つ。英字の列をかなに読むローマ字の表 (標準・AZIK・romaji.txt) は KeyReader が受け持ち、ここでは扱わない。
// 英語の自動判定がローマ字の表と同じ英字の列を読むので、ローマ字の表を判定より前のこの層に移すと、判定が打った英字を読めなくなる。
// かなの配列のかなは、英字のキーにせずに読みとして渡す (英語の自動判定はしない)。

using System.Collections.Frozen;
using System.Collections.Immutable;
using Meltype.Libraries.Chars;

namespace Meltype.Input;

/// <summary>表の値。英字キーの列 (SKY 配列) か、かな。</summary>
internal abstract record Mapped
{
    private Mapped() { }

    public sealed record Keys(string Letters) : Mapped;

    public sealed record Kana(string Text) : Mapped;
}

/// <summary>
/// 配列の表。キーはキーの位置 (<see cref="KeyLayer.Position"/>)。
/// Singles は単打、Prefixed は前置シフト (前置のキー, 次のキー)、Chords は同時打鍵 (シフトのキー, 文字キー)、Shifted は Shift と打つキー。
/// </summary>
internal sealed record KeyTable(FrozenDictionary<int, Mapped> Singles, FrozenDictionary<(int Prefix, int Key), Mapped> Prefixed,
    FrozenDictionary<(int Shift, int Key), Mapped> Chords, FrozenDictionary<int, Mapped> Shifted)
{
    /// <summary>前置シフトのキー。押しても次のキーを待つ。</summary>
    public FrozenSet<int> Prefixes { get; } = Prefixed.Keys.Select(sequence => sequence.Prefix).ToFrozenSet();

    /// <summary>同時打鍵のシフトのキー (親指キー・中指NICOLA の D・K)。</summary>
    public FrozenSet<int> Shifts { get; } = Chords.Keys.Select(chord => chord.Shift).ToFrozenSet();

    /// <summary>同時打鍵に使うキー。押しても相手のキーを待つので、すぐには決めない。</summary>
    public FrozenSet<int> ChordKeys { get; } = Chords.Keys.SelectMany(chord => new[] { chord.Shift, chord.Key }).ToFrozenSet();

    public bool Contains(int position) => ChordKeys.Contains(position) || Shifted.ContainsKey(position) || Singles.ContainsKey(position) || Prefixes.Contains(position);
}

/// <summary>キーの配列。設定 (<see cref="InputLayout"/>) から作る。</summary>
internal abstract record KeyLayout
{
    private KeyLayout() { }

    /// <summary>打鍵をそのまま使う (QWERTY のローマ字入力・英数・受け持たない入力欄)。</summary>
    public sealed record None : KeyLayout;

    public sealed record Table(KeyTable Keys) : KeyLayout;

    public static readonly KeyLayout NoLayout = new None();

    private static readonly Lazy<FrozenDictionary<InputLayout, KeyLayout>> Tables = new(() => InputLayouts.Load(InputLayouts.ReadEmbedded()));

    public static KeyLayout Of(InputLayout layout) => layout == InputLayout.Qwerty ? NoLayout
        : Tables.Value.GetValueOrDefault(layout) ?? throw new InvalidOperationException($"input-layouts.txt に {layout} の表が無い");
}

/// <summary>配列の表 (dictionaries/special/input-layouts.txt) を読む。</summary>
internal static class InputLayouts
{
    public static string ReadEmbedded()
    {
        using var stream = typeof(InputLayouts).Assembly.GetManifestResourceStream("Meltype.dictionaries.special.input-layouts.txt")
            ?? throw new InvalidOperationException("input-layouts.txt が埋め込まれていません");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static FrozenDictionary<InputLayout, KeyLayout> Load(string text)
    {
        var tables = new Dictionary<InputLayout, (Dictionary<int, Mapped> Singles, Dictionary<(int, int), Mapped> Prefixed, Dictionary<(int, int), Mapped> Chords, Dictionary<int, Mapped> Shifted)>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cells = line.TrimEnd('\r').Split('\t');
            var layout = Enum.Parse<InputLayout>(cells[0]);
            if (!tables.TryGetValue(layout, out var table)) tables[layout] = table = ([], [], [], []);
            var value = ValueOf(cells[2]);
            if (cells[1].StartsWith("S+", StringComparison.Ordinal)) table.Shifted[KeyOf(cells[1][2..])] = value;
            else if (cells[1].Split('+') is [var shift, var key]) table.Chords[(KeyOf(shift), KeyOf(key))] = value;
            else if (cells[1].Split(' ') is [var prefix, var next]) table.Prefixed[(KeyOf(prefix), KeyOf(next))] = value;
            else if (cells[1].Split(' ') is [var single]) table.Singles[KeyOf(single)] = value;
            else throw new FormatException($"input-layouts.txt: 前置シフトは 2 キーまで ({cells[1]})");
        }
        return tables.ToFrozenDictionary(e => e.Key, e => (KeyLayout)new KeyLayout.Table(new KeyTable(
            e.Value.Singles.ToFrozenDictionary(), e.Value.Prefixed.ToFrozenDictionary(), e.Value.Chords.ToFrozenDictionary(), e.Value.Shifted.ToFrozenDictionary())));
    }

    /// <summary>a〜z , . だけなら英字キーの列 (SKY 配列)、ASCII を含まなければかな。</summary>
    private static Mapped ValueOf(string value) =>
        value.All(c => c is >= 'a' and <= 'z' or ',' or '.') ? new Mapped.Keys(value)
        : !value.Any(char.IsAscii) ? new Mapped.Kana(value)
        : throw new FormatException($"input-layouts.txt: 値 {value} が英字キーの列でもかなでもない");

    private static int KeyOf(string name) => name switch
    {
        "L" => VirtualKeys.NonConvert,
        "R" => VirtualKeys.Convert,
        _ when name.Length == 1 && JisKeys.Names.IndexOf(name[0], StringComparison.Ordinal) is >= 0 and var index => JisKeys.Vks[index],
        _ => throw new FormatException($"input-layouts.txt: 知らないキー {name}"),
    };
}

/// <summary>キー入力層に入れる出来事。</summary>
internal abstract record KeyFact
{
    private KeyFact() { }

    /// <summary>
    /// キーを押した。Plain は Ctrl・Alt・Command を押していないか。
    /// Tapped は、離したことが届かないキー (キーを知らないフロントが文字だけで送ったもの: 端末・Android の画面のキー) で、押してすぐ離したとみなす。
    /// </summary>
    public sealed record Press(int Position, bool Shift, bool Plain, bool Repeat, long Time, bool Tapped = false) : KeyFact;

    public sealed record Release(int Position) : KeyFact;

    /// <summary>フォーカスが移った・確定を求められた。保留しているキーを出す。</summary>
    public sealed record Flush : KeyFact;
}

/// <summary>キー入力層が出す打鍵。1 つの出来事から 0 個以上。</summary>
internal abstract record Stroke
{
    private Stroke() { }

    /// <summary>出来事 (押した・離したキー) をそのまま使う。</summary>
    public sealed record Through : Stroke;

    /// <summary>キーを押したことにする (SKY 配列の英字キー・単独で離した親指キー)。</summary>
    public sealed record Key(int Vk, char? Ch) : Stroke;

    /// <summary>かなを読みとして入れる。</summary>
    public sealed record Kana(string Text) : Stroke;

    /// <summary>前に出したかな Previous を Next に打ち直す。受け取った側の最後の読みが Previous でなければ、Next でなく Otherwise を入れる。</summary>
    public sealed record ReplaceLast(string Previous, string Next, string Otherwise) : Stroke;
}

/// <summary>
/// キー入力層の状態。Typing は文字キーの打ちかけ、HeldShift は押したままのシフトのキーと、文字に使ったか。
/// LastKana は最後に出したかな (その後にかな以外の打鍵を出したら null)。
/// </summary>
internal sealed record KeyLayerState(KeyLayerState.Partial Typing, KeyLayerState.Shift? HeldShift, string? LastKana)
{
    public static readonly KeyLayerState Empty = new(new Partial.None(), null, null);

    /// <summary>文字キーの打ちかけ。</summary>
    public abstract record Partial
    {
        private Partial() { }

        public sealed record None : Partial;

        /// <summary>同時打鍵の相手を待って保留している文字キー。Single は単打のときの値 (配列が変わっても出せるように持つ)。</summary>
        public sealed record Chord(int Position, long Time, Mapped? Single) : Partial;

        /// <summary>前置シフトのキーを打った。</summary>
        public sealed record Prefix(int Position) : Partial;
    }

    public sealed record Shift(int Position, bool Used);
}

/// <summary>キー入力層。状態を持たない関数で、状態はパイプラインの段の境目 (Ime の KeyInput) が持つ。</summary>
internal static class KeyLayer
{
    /// <summary>
    /// 同時打鍵とみなす時間 (ミリ秒)。保留した文字キーの後にこの時間の中でシフトのキーを押したら (逆の順も) 組み合わせにする。
    /// 押したままのシフトのキーとは、時間によらず組み合わせる。
    /// </summary>
    public const int ChordWindowMs = 100;

    /// <summary>
    /// キーの位置 (日本語 106/109 キーボードでその位置にあるキーの仮想キーコード)。物理キーが分からないフロント (端末・Android) と文字の無いキーは、
    /// 仮想キーコードの位置のキーとみなす (Vk を文字から決めたなら、QWERTY のキーボードでその文字を打つキー)。
    /// </summary>
    public static int Position(int vk, PhysicalKey? physical) => physical?.JisPosition() ?? vk;

    /// <summary>配列で使う文字のキーの、Windows のスキャンコード (ImeCapture.LayoutKeys)。</summary>
    public static IReadOnlyList<int> WindowsScans(KeyLayout layout) => layout switch
    {
        KeyLayout.None => [],
        KeyLayout.Table table => [.. JisKeys.Vks.Select((vk, i) => (vk, i)).Where(key => table.Keys.Contains(key.vk)).Select(key => JisKeys.WindowsScans[key.i])],
        _ => throw new InvalidOperationException(),
    };

    public static (KeyLayerState State, ImmutableArray<Stroke> Strokes) Step(KeyLayout layout, KeyLayerState state, KeyFact fact)
    {
        var strokes = ImmutableArray.CreateBuilder<Stroke>();
        var next = layout switch
        {
            // 配列を使わない (英数になった・受け持たなくなったときも)。保留していたキーは出し、押したままのシフトは忘れる (離したことは配列に届かない)
            KeyLayout.None => Through(state with { HeldShift = null }, strokes),
            KeyLayout.Table table => fact switch
            {
                KeyFact.Press press => Press(table.Keys, state, press, strokes),
                KeyFact.Release release => Release(table.Keys, state, release.Position, strokes),
                // フォーカスが移ると、押したままのキーの解放は届かないことがある (フロントが前の入力欄のキーを忘れる)。押したままのシフトも忘れる
                KeyFact.Flush => Through(state with { HeldShift = null }, strokes),
                _ => throw new InvalidOperationException(),
            },
            _ => throw new InvalidOperationException(),
        };
        var last = state.LastKana;
        for (var i = 0; i < strokes.Count; i++) strokes[i] = CombineSoundMark(strokes[i], ref last);
        return (next with { LastKana = last }, strokes.ToImmutable());
    }

    /// <summary>
    /// ゛ ゜ のかなを、最後に出したかな last の最後の音に付ける置き換え (<see cref="Stroke.ReplaceLast"/>) にする。付かなければ ゛ ゜ のまま出す。
    /// 濁点のキー (JIS かなの @・NICOLA など) は直前の音に付くので、それを知っているのは打鍵の並びを見るこの層だけ。
    /// かな以外の打鍵 (流した打鍵・英字キー) の後は、変換ボックスで何が起きたか分からないので last を忘れる。
    /// </summary>
    private static Stroke CombineSoundMark(Stroke stroke, ref string? last)
    {
        switch (stroke)
        {
            case Stroke.Kana { Text: [var mark and ('゛' or '゜')] } when last is [.., var previous] && KanaChars.Combine(previous, mark) is { } joined:
                var replace = new Stroke.ReplaceLast(last, last[..^1] + joined, mark.ToString());
                last = replace.Next;
                return replace;
            case Stroke.Kana kana:
                last = kana.Text;
                return stroke;
            default:
                last = null;
                return stroke;
        }
    }

    /// <summary>保留していた文字キーを単打で出し、打ちかけを捨てる。</summary>
    private static KeyLayerState Flush(KeyLayerState state, ImmutableArray<Stroke>.Builder strokes)
    {
        if (state.Typing is KeyLayerState.Partial.Chord { Single: { } single }) Add(strokes, single);
        return state with { Typing = new KeyLayerState.Partial.None() };
    }

    /// <summary>保留していた文字キーを出してから、出来事をそのまま流す。</summary>
    private static KeyLayerState Through(KeyLayerState state, ImmutableArray<Stroke>.Builder strokes)
    {
        state = Flush(state, strokes);
        strokes.Add(new Stroke.Through());
        return state;
    }

    private static KeyLayerState Press(KeyTable table, KeyLayerState state, KeyFact.Press press, ImmutableArray<Stroke>.Builder strokes)
    {
        var next = Pressed(table, state, press, strokes);
        // 押してすぐ離したとみなす。配列に無いキーは押下をそのまま流したので、解放は流さない
        return press.Tapped ? Released(next, press.Position, strokes) : next;
    }

    private static KeyLayerState Pressed(KeyTable table, KeyLayerState state, KeyFact.Press press, ImmutableArray<Stroke>.Builder strokes)
    {
        var p = press.Position;
        // Ctrl などのショートカットと配列に無いキー (Enter・BackSpace など) は、保留していた文字を出してから流す。
        // 押したままのシフトのキーは、離すまで覚えておく
        if (!press.Plain || !table.Contains(p)) return Through(state, strokes);
        // Shift と打つキー (JIS かなの小書き文字など)。表に無ければ英字・記号にする
        if (press.Shift)
        {
            state = Flush(state, strokes);
            if (table.Shifted.GetValueOrDefault(p) is { } shifted) Add(strokes, shifted);
            else strokes.Add(new Stroke.Through());
            return state;
        }
        if (state.Typing is KeyLayerState.Partial.Prefix prefix)
        {
            // 前置シフトの次の、表に無いキーは何も入れない
            if (table.Prefixed.GetValueOrDefault((prefix.Position, p)) is { } completed) Add(strokes, completed);
            return state with { Typing = new KeyLayerState.Partial.None() };
        }
        if (press.Repeat)
        {
            // シフトのキーの繰り返しは何もしない。文字キーの長押しは、保留を出してから、押したままのシフトの面で繰り返す
            if (state.HeldShift?.Position == p) return state;
            state = Flush(state, strokes);
            var repeated = state.HeldShift is { } held ? table.Chords.GetValueOrDefault((held.Position, p)) : null;
            if ((repeated ?? table.Singles.GetValueOrDefault(p)) is { } value) Add(strokes, value);
            return state;
        }
        if (state.HeldShift is { } shift && table.Chords.GetValueOrDefault((shift.Position, p)) is { } shiftedByHeld)
        {
            Add(strokes, shiftedByHeld);
            return state with { HeldShift = shift with { Used = true } };
        }
        if (state.Typing is KeyLayerState.Partial.Chord pending)
        {
            if (press.Time - pending.Time <= ChordWindowMs)
            {
                if (table.Chords.GetValueOrDefault((pending.Position, p)) is { } byPending)
                {
                    Add(strokes, byPending);
                    return state with { Typing = new KeyLayerState.Partial.None(), HeldShift = new(pending.Position, Used: true) };
                }
                if (table.Chords.GetValueOrDefault((p, pending.Position)) is { } byPressed)
                {
                    Add(strokes, byPressed);
                    return state with { Typing = new KeyLayerState.Partial.None(), HeldShift = new(p, Used: true) };
                }
            }
            state = Flush(state, strokes);
        }
        var single = table.Singles.GetValueOrDefault(p);
        // 単打の無いシフトのキー (親指キー): 押したままにする。文字に使わずに離したら、変換・無変換のキーとして流す
        if (single is null && table.Shifts.Contains(p)) return state with { HeldShift = new(p, Used: false) };
        if (table.ChordKeys.Contains(p)) return state with { Typing = new KeyLayerState.Partial.Chord(p, press.Time, single) };
        if (table.Prefixes.Contains(p)) return state with { Typing = new KeyLayerState.Partial.Prefix(p) };
        if (single is not null) Add(strokes, single);
        return state;
    }

    private static KeyLayerState Release(KeyTable table, KeyLayerState state, int position, ImmutableArray<Stroke>.Builder strokes)
    {
        // 配列のキーの解放は、配列が受け持つ (押下をそのまま流したキーの解放だけを流す。左右の Alt の単独押しが見る)
        if (table.Contains(position)) return Released(state, position, strokes);
        strokes.Add(new Stroke.Through());
        return state;
    }

    /// <summary>配列のキーを離した。保留していた文字キーなら単打で出し、押したままのシフトのキーなら、文字に使っていなければそのキーを押したことにする。</summary>
    private static KeyLayerState Released(KeyLayerState state, int position, ImmutableArray<Stroke>.Builder strokes)
    {
        if (state.Typing is KeyLayerState.Partial.Chord pending && pending.Position == position) return Flush(state, strokes);
        if (state.HeldShift is { } shift && shift.Position == position)
        {
            if (!shift.Used) strokes.Add(new Stroke.Key(position, null));
            return state with { HeldShift = null };
        }
        return state;
    }

    private static void Add(ImmutableArray<Stroke>.Builder strokes, Mapped mapped)
    {
        switch (mapped)
        {
            case Mapped.Keys keys:
                foreach (var c in keys.Letters) strokes.Add(new Stroke.Key(VirtualKeyOf(c), c));
                break;
            case Mapped.Kana kana:
                strokes.Add(new Stroke.Kana(kana.Text));
                break;
            default:
                throw new InvalidOperationException();
        }
    }

    /// <summary>英字キーの列の英字・記号 (a〜z , .) のキー。</summary>
    private static int VirtualKeyOf(char c) => c switch
    {
        >= 'a' and <= 'z' => c - 0x20,
        ',' => VirtualKeys.OemComma,
        '.' => VirtualKeys.OemPeriod,
        _ => throw new InvalidOperationException($"英字キーの列に知らない文字 {c}"),
    };
}
