// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

// キーの位置から打鍵を置き換える (配列) だけを受け持つ。英字の列をかなに読むローマ字の表 (標準・AZIK・romaji.txt) は KeyReader が受け持ち、ここでは扱わない。
// 英語の自動判定がローマ字の表と同じ英字の列を読むので、ローマ字の表を判定より前のこの層に移すと、判定が打った英字を読めなくなる。
// かなの配列のかなは、英字のキーにせずに読みとして渡す (英語の自動判定はしない)。

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;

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
/// Sequences は前置シフトの並び (位置を , でつないだもの。単打は 1 つ)、Prefixes はその途中の並び、Chords は同時打鍵 (シフトのキー, 文字キー)、Shifted は Shift と打つキー。
/// </summary>
internal sealed record KeyTable(FrozenDictionary<string, Mapped> Sequences, FrozenSet<string> Prefixes, FrozenDictionary<(int Shift, int Key), Mapped> Chords,
    FrozenDictionary<int, Mapped> Shifted)
{
    /// <summary>同時打鍵のシフトのキー (親指キー・中指NICOLA の D・K)。</summary>
    public FrozenSet<int> Shifts { get; } = Chords.Keys.Select(chord => chord.Shift).ToFrozenSet();

    /// <summary>同時打鍵に使うキー。押しても相手のキーを待つので、すぐには決めない。</summary>
    public FrozenSet<int> ChordKeys { get; } = Chords.Keys.SelectMany(chord => new[] { chord.Shift, chord.Key }).ToFrozenSet();

    public Mapped? Single(int position) => Sequences.GetValueOrDefault(Id(position));

    public bool Contains(int position) => ChordKeys.Contains(position) || Shifted.ContainsKey(position) || Sequences.ContainsKey(Id(position)) || Prefixes.Contains(Id(position));

    public static string Id(int position) => position.ToString(CultureInfo.InvariantCulture);
}

/// <summary>キーの配列。設定 (<see cref="InputLayout"/>) から作る。</summary>
internal abstract record KeyLayout
{
    private KeyLayout() { }

    /// <summary>打鍵をそのまま使う (QWERTY のローマ字入力・英数・受け持たない入力欄)。</summary>
    public sealed record None : KeyLayout;

    public sealed record Table(KeyTable Keys) : KeyLayout;

    public static readonly KeyLayout NoLayout = new None();

    private static readonly KeyLayout SkyTable = new Table(new KeyTable(
        SkyLayout.Keys.ToFrozenDictionary(key => KeyTable.Id(key.Key), key => (Mapped)new Mapped.Keys(key.Value)), FrozenSet<string>.Empty,
        FrozenDictionary<(int, int), Mapped>.Empty, FrozenDictionary<int, Mapped>.Empty));

    private static readonly Lazy<FrozenDictionary<InputLayout, KeyLayout>> KanaTables = new(() => KanaLayouts.Load(KanaLayouts.ReadEmbedded()));

    public static KeyLayout Of(InputLayout layout) => layout switch
    {
        InputLayout.Qwerty => NoLayout,
        InputLayout.Sky => SkyTable,
        InputLayout.Jis or InputLayout.Tsuki or InputLayout.Tsuki2263 or InputLayout.Hana or InputLayout.Nicola or InputLayout.NakayubiNicola or InputLayout.Tron =>
            KanaTables.Value[layout],
        _ => throw new InvalidOperationException($"不明な InputLayout: {layout}"),
    };
}

/// <summary>かなの配列の表 (dictionaries/special/kana-layouts.txt) を読む。</summary>
internal static class KanaLayouts
{
    public static string ReadEmbedded()
    {
        using var stream = typeof(KanaLayouts).Assembly.GetManifestResourceStream("Meltype.dictionaries.special.kana-layouts.txt")
            ?? throw new InvalidOperationException("kana-layouts.txt が埋め込まれていません");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static FrozenDictionary<InputLayout, KeyLayout> Load(string text)
    {
        var tables = new Dictionary<InputLayout, (Dictionary<string, Mapped> Sequences, HashSet<string> Prefixes, Dictionary<(int, int), Mapped> Chords, Dictionary<int, Mapped> Shifted)>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cells = line.TrimEnd('\r').Split('\t');
            var layout = Enum.Parse<InputLayout>(cells[0]);
            if (!tables.TryGetValue(layout, out var table)) tables[layout] = table = (new(StringComparer.Ordinal), new(StringComparer.Ordinal), [], []);
            var kana = new Mapped.Kana(cells[2]);
            if (cells[1].StartsWith("S+", StringComparison.Ordinal)) table.Shifted[KeyOf(cells[1][2..])] = kana;
            else if (cells[1].Split('+') is [var shift, var key]) table.Chords[(KeyOf(shift), KeyOf(key))] = kana;
            else
            {
                var sequence = string.Join(',', cells[1].Split(' ').Select(name => KeyTable.Id(KeyOf(name))));
                table.Sequences[sequence] = kana;
                for (var end = sequence.IndexOf(','); end > 0; end = sequence.IndexOf(',', end + 1)) table.Prefixes.Add(sequence[..end]);
            }
        }
        return tables.ToFrozenDictionary(e => e.Key, e => (KeyLayout)new KeyLayout.Table(new KeyTable(
            e.Value.Sequences.ToFrozenDictionary(StringComparer.Ordinal), e.Value.Prefixes.ToFrozenSet(StringComparer.Ordinal),
            e.Value.Chords.ToFrozenDictionary(), e.Value.Shifted.ToFrozenDictionary())));
    }

    private static int KeyOf(string name) => name switch
    {
        "L" => VirtualKeys.NonConvert,
        "R" => VirtualKeys.Convert,
        _ when name.Length == 1 && JisKeys.Names.IndexOf(name[0], StringComparison.Ordinal) is >= 0 and var index => JisKeys.Vks[index],
        _ => throw new FormatException($"kana-layouts.txt: 知らないキー {name}"),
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
}

/// <summary>
/// キー入力層の状態。Pending は保留している文字キー (単打のときの値も持つ。配列が変わっても出せるように)、
/// HeldShift は押したままのシフトのキーと、文字に使ったか。Prefix は前置シフトの打ちかけ。
/// </summary>
internal sealed record KeyLayerState(KeyLayerState.PendingKey? Pending, KeyLayerState.Shift? HeldShift, string Prefix)
{
    public static readonly KeyLayerState Empty = new(null, null, "");

    public sealed record PendingKey(int Position, long Time, Mapped? Single);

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
            KeyLayout.None => Flush(state with { HeldShift = null }, strokes, through: true),
            KeyLayout.Table table => fact switch
            {
                KeyFact.Press press => Press(table.Keys, state, press, strokes),
                KeyFact.Release release => Release(table.Keys, state, release.Position, strokes),
                // フォーカスが移ると、押したままのキーの解放は届かないことがある (フロントが前の入力欄のキーを忘れる)。押したままのシフトも忘れる
                KeyFact.Flush => Flush(state with { HeldShift = null }, strokes, through: true),
                _ => throw new InvalidOperationException(),
            },
            _ => throw new InvalidOperationException(),
        };
        return (next, strokes.ToImmutable());
    }

    private static KeyLayerState Flush(KeyLayerState state, ImmutableArray<Stroke>.Builder strokes, bool through)
    {
        if (state.Pending?.Single is { } single) Add(strokes, single);
        if (through) strokes.Add(new Stroke.Through());
        return state with { Pending = null, Prefix = "" };
    }

    private static KeyLayerState Press(KeyTable table, KeyLayerState state, KeyFact.Press press, ImmutableArray<Stroke>.Builder strokes)
    {
        var next = Pressed(table, state, press, strokes);
        if (!press.Tapped) return next;
        var released = ImmutableArray.CreateBuilder<Stroke>();
        next = Release(table, next, press.Position, released);
        strokes.AddRange(released.Where(stroke => stroke is not Stroke.Through));
        return next;
    }

    private static KeyLayerState Pressed(KeyTable table, KeyLayerState state, KeyFact.Press press, ImmutableArray<Stroke>.Builder strokes)
    {
        var p = press.Position;
        // Ctrl などのショートカットと配列に無いキー (Enter・BackSpace など) は、保留していた文字を出してから流す。
        // 押したままのシフトのキーは、離すまで覚えておく
        if (!press.Plain || !table.Contains(p)) return Flush(state, strokes, through: true);
        // Shift と打つキー (JIS かなの小書き文字など)。表に無ければ英字・記号にする
        if (press.Shift)
        {
            state = Flush(state, strokes, through: false);
            if (table.Shifted.GetValueOrDefault(p) is { } shifted) Add(strokes, shifted);
            else strokes.Add(new Stroke.Through());
            return state;
        }
        if (state.Prefix.Length > 0)
        {
            var sequence = $"{state.Prefix},{KeyTable.Id(p)}";
            if (table.Prefixes.Contains(sequence)) return state with { Prefix = sequence };
            // 前置シフトの次の、表に無いキーは何も入れない
            if (table.Sequences.GetValueOrDefault(sequence) is { } completed) Add(strokes, completed);
            return state with { Prefix = "" };
        }
        if (press.Repeat)
        {
            // シフトのキーの繰り返しは何もしない。文字キーの長押しは、保留を出してから、押したままのシフトの面で繰り返す
            if (state.HeldShift?.Position == p) return state;
            state = Flush(state, strokes, through: false);
            var repeated = state.HeldShift is { } held ? table.Chords.GetValueOrDefault((held.Position, p)) : null;
            if ((repeated ?? table.Single(p)) is { } value) Add(strokes, value);
            return state;
        }
        if (state.HeldShift is { } shift && table.Chords.GetValueOrDefault((shift.Position, p)) is { } shiftedByHeld)
        {
            Add(strokes, shiftedByHeld);
            return state with { HeldShift = shift with { Used = true } };
        }
        if (state.Pending is { } pending)
        {
            if (press.Time - pending.Time <= ChordWindowMs)
            {
                if (table.Chords.GetValueOrDefault((pending.Position, p)) is { } byPending)
                {
                    Add(strokes, byPending);
                    return state with { Pending = null, HeldShift = new(pending.Position, Used: true) };
                }
                if (table.Chords.GetValueOrDefault((p, pending.Position)) is { } byPressed)
                {
                    Add(strokes, byPressed);
                    return state with { Pending = null, HeldShift = new(p, Used: true) };
                }
            }
            state = Flush(state, strokes, through: false);
        }
        var single = table.Single(p);
        // 単打の無いシフトのキー (親指キー): 押したままにする。文字に使わずに離したら、変換・無変換のキーとして流す
        if (single is null && table.Shifts.Contains(p)) return state with { HeldShift = new(p, Used: false) };
        if (table.ChordKeys.Contains(p)) return state with { Pending = new(p, press.Time, single) };
        if (table.Prefixes.Contains(KeyTable.Id(p))) return state with { Prefix = KeyTable.Id(p) };
        if (single is not null) Add(strokes, single);
        return state;
    }

    private static KeyLayerState Release(KeyTable table, KeyLayerState state, int position, ImmutableArray<Stroke>.Builder strokes)
    {
        if (state.Pending is { } pending && pending.Position == position) return Flush(state, strokes, through: false);
        if (state.HeldShift is { } shift && shift.Position == position)
        {
            if (!shift.Used) strokes.Add(new Stroke.Key(position, null));
            return state with { HeldShift = null };
        }
        // 配列のキーの解放は、配列が受け持った (押下をそのまま流したキーの解放だけを流す。左右の Alt の単独押しが見る)
        if (!table.Contains(position)) strokes.Add(new Stroke.Through());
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

    /// <summary>SKY 配列の表の英字・記号 (a〜z , .) のキー。</summary>
    private static int VirtualKeyOf(char c) => c switch
    {
        >= 'a' and <= 'z' => c - 0x20,
        ',' => VirtualKeys.OemComma,
        '.' => VirtualKeys.OemPeriod,
        _ => throw new InvalidOperationException($"SKY 配列の表に知らない文字 {c}"),
    };
}
