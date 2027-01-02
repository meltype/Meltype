// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;
using Meltype.Notation;

namespace Meltype.Conversion;

/// <summary>
/// 打ったもの (<see cref="State"/>) を env で読んだもの: かな 1 音ずつの単位と、まだ音にならない子音 (k, ky, n …)。
/// 区間分けは <see cref="TextSegments"/>、表示・文節・変換に渡す読みは <see cref="TextComposer"/> がこの値から作る。
/// </summary>
internal sealed class TypedText
{
    private readonly TextReading reading;

    private string? raw;
    // 凍結済みで文脈に閉じたインスタンスにだけ作る。呼ぶ側は state.Last を書いた後で同じ TypedText を使い回さない。
    private IReadOnlyList<CompositionUnit>? _markedUnits;
    private Prepared? _markedPrepared;

    private TypedText(CompositionTextState state, TextEnv env, TextReading reading, Recent<SegmentsCacheKey, SegmentsReading>? segmentsCache)
    {
        State = state;
        Env = env;
        Units = reading.Units;
        Pending = reading.PendingString();
        SettledUnits = reading.SettledUnits;
        SegmentsCache = segmentsCache;
        this.reading = reading;
    }

    /// <summary>打ったものを、確定に使う読みにしたもの。表示・変換・確定はこれを読む。読みの途中を直している間は、カーソルより前だけを読む。</summary>
    public static TypedText Of(CompositionTextState state, TextEnv env) => env.TypedTextOf(state, typedOnly: false);

    /// <summary>打ったものを 1 要素ずつ読んだだけのもの (数字の後ろの単位・笑いの w の前)。単位の打った文字の位置が、打ったものの要素の位置と一致する。</summary>
    public static TypedText TypedOf(CompositionTextState state, TextEnv env) => env.TypedTextOf(state, typedOnly: true);

    /// <summary>
    /// 読み直して作る (<see cref="TextEnv.TypedTextOf"/> のキャッシュを通さない)。
    /// typedOnly なら、打ったものを 1 要素ずつ読んだだけのもの。
    /// </summary>
    internal static TypedText Build(CompositionTextState state, TextEnv env, bool typedOnly)
    {
        var before = state.BeforeCaret();
        var (typed, read, keys) = TextReadings.Read(before, env);
        return new(before, env, typedOnly ? typed : read, keys.Segments);
    }

    /// <summary>仕上げている途中の読み reading (<see cref="KeyReader.FinishOrShare"/>)。</summary>
    public static TypedText Of(TextReading reading, TextEnv env) => new(reading.State, env, reading, null);

    /// <summary>打った英字の一部 raw を、断片の env (<see cref="TextEnv.ForFragment"/>) で読んだだけのもの。</summary>
    public static TypedText Fragment(string raw, TextEnv env)
    {
        var fragmentEnv = env.ForFragment();
        var state = TextEdits.OfLetters(raw);
        var reading = KeyReader.Typed(state, fragmentEnv);
        reading.Freeze();
        return new(state, fragmentEnv, reading, null);
    }

    public CompositionTextState State { get; }

    public TextEnv Env { get; }

    public IReadOnlyList<CompositionUnit> Units { get; }

    /// <summary>まだ音にならない子音。</summary>
    public string Pending { get; }

    /// <summary>確定・変換に進んだ範囲 (<see cref="CompositionTextState.Settled"/>) を読んだ単位の数。</summary>
    public int SettledUnits { get; }

    /// <summary>区間分けのキャッシュ (打ったものの並びごと)。断片には無い。</summary>
    internal Recent<SegmentsCacheKey, SegmentsReading>? SegmentsCache { get; }

    internal IReadOnlyList<CompositionUnit>? CachedMarkedUnits => reading.IsFrozen ? _markedUnits : null;

    internal void CacheMarkedUnits(IReadOnlyList<CompositionUnit> units)
    {
        if (reading.IsFrozen) _markedUnits = units;
    }

    internal Prepared PreparedOf(IReadOnlyList<CompositionUnit> units) =>
        ReferenceEquals(units, reading.Units) ? reading.PreparedUnits()
        : reading.IsFrozen && ReferenceEquals(units, _markedUnits) ? _markedPrepared ??= Prepared.Of(units)
        : Prepared.Of(units);

    public DisplayMode Mode => State.Mode;
    public LetterCase Case => State.Case;
    public bool SuggestionAccepted => State.SuggestionAccepted;
    public bool EnglishMentions => State.Options.EnglishMentions;
    public bool SlashAtStart => State.Options.SlashAtStart;
    public SymbolStyle Symbols => State.Options.Symbols;
    public OpenQuotes OpenQuotes => State.Options.OpenQuotes;

    /// <summary>読みの英字。</summary>
    public string Raw => raw ??= reading.RawString();

    public bool IsEmpty => Units.Count == 0 && Pending.Length == 0;

    /// <summary>自動判定を使わないか (設定で自動判定を OFF にしていて、この入力で提案を受け入れていない)。</summary>
    public bool EffectiveManual => !SuggestionAccepted && !Env.Settings.AutoDetection;

    /// <summary>文章の打ち始めの / だけを入れているか。</summary>
    public bool IsSlashAtStart => SlashAtStart && Pending.Length == 0 && Units is [{ Raw: "/" }];

    /// <summary>数字だけ (と . , : - /) の入力か。数字は半角のまま、読点で終わらなければ Space で確定して空白を入れる (英語と同じ扱い)。</summary>
    public bool IsNumeric
    {
        get
        {
            if (Pending.Length != 0 || Units.Count == 0) return false;
            var digit = false;
            for (var i = 0; i < Units.Count; i++)
            {
                var unit = Units[i].Raw;
                for (var j = 0; j < unit.Length; j++)
                {
                    var c = unit[j];
                    if (char.IsAsciiDigit(c)) digit = true;
                    else if (c is not ('.' or ',' or ':' or '-' or '/')) return false;
                }
            }
            return digit;
        }
    }

    /// <summary>水平線・front matter の区切り (3 個以上の -) だけの入力か。打った半角のまま表示・確定する。</summary>
    public bool IsHorizontalRule => Raw.Length >= 3 && Raw.AsSpan().IndexOfAnyExcept('-') < 0;
}
