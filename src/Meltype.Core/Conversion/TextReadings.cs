// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using Meltype.Detection;

namespace Meltype.Conversion;

/// <summary>読んだ結果を決める env の値。どれかが変わったら読み直す。</summary>
internal readonly record struct ReadingKey(CompositionDetector Detector, int UserWordsVersion, Config.Settings? Settings, FragmentOrigin? Fragment, TextContext Context, LanguageMemory? Memory, int MemoryVersion);

/// <summary>
/// 打ったものを読んだ結果のキャッシュ。1 キーごとに、表示・Space の扱いなどで何度も読む。笑いの w の判定などは英単語の辞書を引くので、
/// 同じ打ったものと env なら前の結果を使う。1 要素を足した打ったものは、足す前の読みの続きから読む (長い入力で 1 キーごとに全体を読み直さない)。
/// </summary>
internal static class TextReadings
{
    // 最近読んだ打ったものの並びだけ持つ。取りこぼしても読み直すだけで結果は同じ。
    // ConditionalWeakTable は値ごとに GC の dependent handle を作り、1 キーごとに値を作るので GC の停止が倍近くになった
    private const int RecentCount = 12;

    /// <summary>1 つの入力で直す打ち間違いの数。</summary>
    private const int MaxTypos = 3;

    // テストは並列に読むので、スレッドごとに持つ
    private static readonly ThreadLocal<Recent<ImmutableList<TypedKey>, KeysReading>> Caches = new(() => new(RecentCount, KeysComparer.Instance));

    /// <summary>
    /// 打ったものの並び (Keys) ごとの読んだ結果。表示の形だけが違う打ったものも、同じ並びの読みと区間分けを使う。
    /// Replayed は、打ったものを読んで英数字の間の - を決める前。Typed は決めた後。Reads は、表示の形・提案の受け入れ・打ち間違いを直すかごとの、仕上げた読み (<see cref="TypoFixes"/>・<see cref="KeyReader.FinishOrShare"/>)。
    /// Segments は、その並びを読んだ単位の区間分け (<see cref="TextSegments"/>)。
    /// </summary>
    public sealed class KeysReading(ReadingKey key, CompositionTextState template, TextReading replayed, TextReading typed)
    {
        public ReadingKey Key { get; } = key;
        public CompositionTextState Template { get; } = template;
        public TextReading Replayed { get; } = replayed;
        public TextReading Typed { get; } = typed;
        public Recent<(DisplayMode Mode, bool SuggestionAccepted, bool FixTypos), TextReading> Reads { get; } = new(3, EqualityComparer<(DisplayMode, bool, bool)>.Default);
        // 打ったものを読んだだけの単位・仕上げた単位・確定・変換に進んだ範囲を含む単位で、区切り方が 3 つ以上になることがある
        public Recent<SegmentsCacheKey, SegmentsReading> Segments { get; } = new(4, EqualityComparer<SegmentsCacheKey>.Default);
    }

    /// <summary>カーソルの無い打ったもの state を、読んだだけの読みと仕上げた読みにしたもの。</summary>
    public static (TextReading Typed, TextReading Read, KeysReading Keys) Read(CompositionTextState state, TextEnv env) => Read(state, env, fixTypos: !state.TyposKept && !env.IsTypedRight(state.TypedRaw));

    private static (TextReading Typed, TextReading Read, KeysReading Keys) Read(CompositionTextState state, TextEnv env, bool fixTypos)
    {
        var keys = KeysReadingOf(state, env, ReadingKeyOf(env));
        var mode = (state.Mode, state.SuggestionAccepted, fixTypos);
        if (!keys.Reads.TryGetValue(mode, out var read))
        {
            var typos = 0;
            var meant = state;
            for (var typed = keys.Typed; fixTypos && TypoFixes.FixOne(meant, typed, env) is { } next && ++typos <= MaxTypos; typed = KeysReadingOf(meant, env, keys.Key).Typed) meant = next;
            if (typos > 0)
            {
                read = Read(meant, env, fixTypos: false).Read;
            }
            else
            {
                read = KeyReader.FinishOrShare(keys.Typed, state, env);
                read.Freeze();
            }
            keys.Reads.Set(mode, read);
        }
        return (keys.Typed, read, keys);
    }

    // 断片 (TextEnv.ForFragment) は、作るたびに新しくする既定の設定で読むので、設定を鍵に入れない
    private static ReadingKey ReadingKeyOf(TextEnv env) =>
        new(env.Detector, env.Detector.Engine.UserWords.Version, env.Fragment is null ? env.Settings : null, env.Fragment, env.Context(), env.LearnedLanguages, env.LearnedLanguages?.Version ?? -1);

    /// <summary>
    /// 確定・変換に進んだ範囲 settled を読んだ単位。その範囲を、進んだときの表示の形で、入力途中の子音で終わる並びも直して読む。
    /// 入力途中の子音は確定させない (続けて打った文字とつなげて読む: kan + Space + a は かな)。
    /// </summary>
    public static TextReading SettledReading(CompositionTextState state, Settlement settled, TextEnv env)
    {
        var prefix = state with { Keys = settled.Count == state.Keys.Count ? state.Keys : state.Keys.GetRange(0, settled.Count), Mode = settled.Mode, Settled = settled.Previous };
        var read = Read(prefix, env).Read.Clone(prefix);
        read.SettledUnits = read.Units.Count;
        return read;
    }

    private static KeysReading KeysReadingOf(CompositionTextState state, TextEnv env, ReadingKey key)
    {
        var cache = Caches.Value!;
        if (cache.TryGetValue(state.Keys, out var cached) && cached.Key == key && SameInput(cached.Template, state)) return cached;
        TextReading replayed;
        if (state.Keys.Count > (state.Settled?.Count ?? 0) && cache.TryGetValue(state.Keys.RemoveAt(state.Keys.Count - 1), out var previous) &&
            previous.Key == key && SameInput(previous.Template, state))
        {
            replayed = previous.Replayed.Clone(state);
            state.Keys[^1].ReadInto(replayed, env);
        }
        else
        {
            // 確定・変換に進んだ範囲は、進んだときの読みから続ける
            var settled = state.Settled?.Count ?? 0;
            replayed = state.Settled is { } settledReading ? SettledReading(state, settledReading, env).Clone(state) : new TextReading(state);
            for (var i = settled; i < state.Keys.Count; i++) state.Keys[i].ReadInto(replayed, env);
        }
        var typed = KeyReader.JoinHyphensOrShare(replayed, env);
        // 書き換え終えた読みは、作った文字 (入力途中の子音・打った英字) を残して、キーごとに何度も読む表示に使い回す
        replayed.Freeze();
        typed.Freeze();
        var reading = new KeysReading(key, state, replayed, typed);
        cache.Set(state.Keys, reading);
        return reading;
    }

    /// <summary>打ったものを読んだ単位が同じになる値か (入力の始めに決まる flag が同じ)。</summary>
    private static bool SameInput(CompositionTextState a, CompositionTextState b) =>
        (a.Options.SlashAtStart, a.Options.Symbols, a.SuggestionAccepted) == (b.Options.SlashAtStart, b.Options.Symbols, b.SuggestionAccepted) &&
        a.Settled == b.Settled && (a.Settled is null || a.TyposKept == b.TyposKept);

    /// <summary>打ったものの並びを値で比べる。同じ参照なら並びを見ない。</summary>
    private sealed class KeysComparer : IEqualityComparer<ImmutableList<TypedKey>>
    {
        public static readonly KeysComparer Instance = new();

        // 打ったものの並びは 1 キーで何度も引くので、SequenceEqual (列挙子を箱に入れる) を使わずに自前で回す
        public bool Equals(ImmutableList<TypedKey>? x, ImmutableList<TypedKey>? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null || x.Count != y.Count) return false;
            using var left = x.GetEnumerator();
            using var right = y.GetEnumerator();
            var comparer = EqualityComparer<TypedKey>.Default;
            while (left.MoveNext())
            {
                if (!right.MoveNext() || !comparer.Equals(left.Current, right.Current)) return false;
            }
            return true;
        }

        public int GetHashCode(ImmutableList<TypedKey> keys) => keys.Count;
    }
}

/// <summary>最近入れた count 個だけを持つキャッシュ。古いものから捨てる。</summary>
internal sealed class Recent<TKey, TValue>(int count, IEqualityComparer<TKey> comparer) where TKey : notnull where TValue : class
{
    // 1 つしか入れないことが多いので、2 つ目を入れるまで count 個の配列を作らない
    private TKey?[] keys = [];
    private TValue?[] values = [];
    private int next;

    private int IndexOf(TKey key)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (values[i] is not null && comparer.Equals(keys[i]!, key)) return i;
        }
        return -1;
    }

    public bool TryGetValue(TKey key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TValue? value)
    {
        var i = IndexOf(key);
        value = i >= 0 ? values[i] : null;
        return value is not null;
    }

    public void Set(TKey key, TValue value)
    {
        var i = IndexOf(key);
        if (i < 0)
        {
            i = next;
            if (i == keys.Length)
            {
                var length = i == 0 ? 1 : count;
                Array.Resize(ref keys, length);
                Array.Resize(ref values, length);
            }
            next = (next + 1) % count;
        }
        (keys[i], values[i]) = (key, value);
    }
}
