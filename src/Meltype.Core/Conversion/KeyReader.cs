// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Text;
using Meltype.Detection;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion;

/// <summary>
/// 打ったもの (<see cref="State"/>) を読んでいる途中の読み: かな 1 音ずつの単位と、まだ音にならない子音 (k, ky, n …)。
/// <see cref="KeyReader"/> が書き換え、読み終えたら <see cref="TypedText"/> にする。キャッシュ (<see cref="TextReadings"/>) に入れた後は書き換えない。
/// </summary>
internal sealed class TextReading(CompositionTextState state)
{
    public CompositionTextState State { get; } = state;

    public readonly List<CompositionUnit> Units = [];

    public readonly StringBuilder Pending = new();

    /// <summary>確定・変換に進んだ範囲 (<see cref="CompositionTextState.Settled"/>) を読んだ単位の数。この単位は、後ろのキーを読むときも仕上げるときも変えない。</summary>
    public int SettledUnits { get; set; }

    /// <summary>残した音 (<see cref="TypedKey.Kept"/>) までの単位の数。この単位は、後ろに打った英字と合わせて読み直さない。</summary>
    public int KeptUnits { get; set; }

    public DisplayMode Mode => State.Mode;
    public bool SlashAtStart => State.Options.SlashAtStart;

    // 読み終えたら作る。打った文字と入力途中の子音は、打っている間 (表示・文節・変換) に何度も読むので、
    // 読み終えたら (書き換えないので) 作った文字を残す
    private bool _frozen;
    private string? _pending;
    private string? _raw;
    private Prepared? _prepared;

    internal bool IsFrozen => _frozen;

    /// <summary>読み終えたら呼ぶ。以後は <see cref="Pending"/> も <see cref="Units"/> も書き換えない。</summary>
    internal void Freeze() => _frozen = true;

    /// <summary>入力途中の子音。読み終えた読みなら、作った文字を返す。</summary>
    internal string PendingString() => _frozen ? _pending ??= Pending.ToString() : Pending.ToString();

    /// <summary>読みの英字 (単位の打った文字 + 入力途中の子音)。読み終えた読みなら、作った文字を返す。</summary>
    internal string RawString() => _frozen ? _raw ??= BuildRaw() : BuildRaw();

    /// <summary>単位の連結と位置。読み終えた読みなら、作った値を残す。</summary>
    internal Prepared PreparedUnits() => _frozen ? _prepared ??= Prepared.Of(Units) : Prepared.Of(Units);

    private string BuildRaw()
    {
        var length = Pending.Length;
        foreach (var unit in Units) length += unit.Raw.Length;
        return string.Create(length, this, static (chars, reading) =>
        {
            var at = 0;
            foreach (var unit in reading.Units)
            {
                unit.Raw.CopyTo(chars[at..]);
                at += unit.Raw.Length;
            }
            reading.Pending.CopyTo(0, chars[at..], reading.Pending.Length);
        });
    }

    public TextReading Clone(CompositionTextState state)
    {
        var copy = new TextReading(state) { SettledUnits = SettledUnits, KeptUnits = KeptUnits };
        copy.Units.AddRange(Units);
        copy.Pending.Append(Pending);
        return copy;
    }
}

/// <summary>
/// 打ったもの (<see cref="TypedKey"/>) を 1 要素ずつ読みに足す処理と、確定・変換に使う読みの仕上げ (数字の後ろの単位・笑いの w)。
/// 作っている途中の読み (<see cref="TextReading"/>) を書き換えるだけで、キャッシュは持たない。
/// キーの位置による配列 (SKY 配列・かなの配列) は <see cref="Input.KeyLayer"/> が受け持つ。
/// </summary>
internal static class KeyReader
{
    /// <summary>打ったもの state をすべて読んで、英数字の間の - を決めた読み (仕上げ <see cref="FinishOrShare"/> の前)。</summary>
    public static TextReading Typed(CompositionTextState state, TextEnv env)
    {
        var reading = new TextReading(state);
        foreach (var key in state.Keys) key.ReadInto(reading, env);
        JoinHyphens(reading, env);
        return reading;
    }

    /// <summary>キー以外から入った読みの 1 文字。</summary>
    public static void ReadReading(TextReading state, char kana) => state.Units.Add(new CompositionUnit(kana.ToString(), kana.ToString()));

    public static void ReadKept(TextReading state, TextEnv env, char raw, string kana)
    {
        Normalize(state, env, final: true);
        state.Units.Add(new CompositionUnit(kana, raw.ToString()));
        // 残した音は、後ろに打った英字と合わせて読み直さない (残した w の後ろの w を っ にしない)
        state.KeptUnits = state.Units.Count;
    }

    public static void ReadLetter(TextReading state, TextEnv env, char c)
    {
        if (c == '/' && ReadEllipsis(state)) return;
        if (char.IsAsciiLetter(c)) ReadAsciiLetter(state, env, c);
        else ReadSymbolOrDigit(state, env, c);
    }

    /// <summary>/ を続けて打った三点リーダー (…) なら、単位に足して true。</summary>
    private static bool ReadEllipsis(TextReading state)
    {
        // … になった / の続きの / は、同じ … に足す (4〜6 個で ……、7〜9 個で ………: 3 個ごとに … を 1 つ増やす。issue #495)
        if (state.Pending.Length == 0 && state.Units.Count >= 1 && state.Units[^1] is { Kana: [.., '…'] } ellipsis && ellipsis.Raw.Length >= 3 &&
            AllSame(ellipsis.Raw, '/') && AllSame(ellipsis.Kana, '…'))
        {
            var raw = ellipsis.Raw + "/";
            state.Units[^1] = new CompositionUnit(new string('…', (raw.Length + 2) / 3), raw);
            return true;
        }
        // / を 3 つ続けて打ったら … (三点リーダー)。URL (file:///) の : の後ろは除く。
        if (state.Pending.Length != 0 || state.Units.Count < 2 || state.Units[^1].Raw != "/" || state.Units[^2].Raw != "/" ||
            state.Units.Count >= 3 && state.Units[^3].Raw == ":") return false;
        state.Units.RemoveRange(state.Units.Count - 2, 2);
        state.Units.Add(new CompositionUnit("…", "///"));
        return true;
    }

    /// <summary>
    /// 続けて打った / の三点リーダー (<see cref="ReadEllipsis"/> の … ……) を、/ を 1 つずつ読んだ中点 (・) に戻した text。打った / の数だけ中点にする (//// → ・・・・)。
    /// 中点を並べたい文のために変換の候補に出す。raw の / の並びと text の … の並びの数が合わなければ、どれを戻すか決まらないので null。
    /// </summary>
    public static string? SlashesAsDots(string text, string raw)
    {
        // ReadEllipsis と同じく、: の後ろの / (file:///) は … にしていない
        var slashes = System.Text.RegularExpressions.Regex.Matches(raw, "(?<!:)/{3,}");
        var ellipses = System.Text.RegularExpressions.Regex.Matches(text, "…+");
        if (slashes.Count == 0 || slashes.Count != ellipses.Count) return null;
        var dots = new StringBuilder(text);
        for (var i = ellipses.Count - 1; i >= 0; i--)
        {
            dots.Remove(ellipses[i].Index, ellipses[i].Length).Insert(ellipses[i].Index, new string('・', slashes[i].Length));
        }
        return dots.ToString();
    }

    private static void ReadAsciiLetter(TextReading state, TextEnv env, char c)
    {
        // 大文字に続けて打った大文字 (TS, IME の S, M) は略語の 1 文字。後ろのローマ字 (yu) とつなげて かな (しゅ) にしない。
        var lastTyped = state.Pending.Length > 0 ? state.Pending[^1] : state.Units.Count > 0 && state.Units[^1].Raw.Length > 0 ? state.Units[^1].Raw[^1] : '\0';
        if (char.IsAsciiLetterUpper(c) && char.IsAsciiLetterUpper(lastTyped))
        {
            Normalize(state, env, final: true);
            state.Units.Add(new CompositionUnit(c.ToString(), c.ToString()));
            return;
        }
        // 直前の「ローマ字として読めなかった英字」は、次の文字と合わせると読めることがある
        // (test の t を消して u を打つ → s + u = す)。入力途中の子音に戻して読み直す。略語の大文字 (TS の S) は戻さない。
        // 英単語との区切り (commit|suru の t|s) は、単位の途中でも区切りの側 (ReadingLattice.cs) で選ぶ。
        var pulled = new StringBuilder();
        while (state.Units.Count > Math.Max(state.SettledUnits, state.KeptUnits) && state.Units[^1] is { Raw.Length: 1 } last && last.Kana == last.Raw && char.IsAsciiLetter(last.Raw[0]) &&
               !(char.IsAsciiLetterUpper(last.Raw[0]) && state.Units.Count >= 2 && state.Units[^2].Raw is { Length: > 0 } before && char.IsAsciiLetterUpper(before[^1])))
        {
            pulled.Insert(0, last.Raw);
            state.Units.RemoveAt(state.Units.Count - 1);
        }
        state.Pending.Insert(0, pulled.ToString());
        // zh / zj / zk / zl → ← ↓ ↑ →。z が 1 文字のときだけ (puzzle の zz の次の l は英単語)。
        // 大文字の Z は英字 (Zjiku → Z軸。#2704)。
        if (state.Pending.Length == 1 && state.Pending[0] == 'z' && env.Settings.ZSymbols && ZSymbol(c) is { } arrow)
        {
            var raw = state.Pending[0].ToString() + c;
            state.Pending.Clear();
            Normalize(state, env, final: true);
            state.Units.Add(new CompositionUnit(arrow.ToString(), raw));
            return;
        }
        state.Pending.Append(c);
        SplitUnitAfterNumber(state, env, final: false);
        Normalize(state, env, final: false);
    }

    private static void ReadSymbolOrDigit(TextReading state, TextEnv env, char c)
    {
        if (c is ';' or ':' && env.Detector.Romaji.CustomSymbol(c.ToString()) is { } mapped)
        {
            ReadKept(state, env, c, mapped);
            return;
        }
        if (state.Pending.Length > 0 && state.Pending[^1] == 'z' &&
            (env.Detector.Romaji.CustomSymbol("z" + c) ?? (env.Settings.ZSymbols ? ZSymbol(c)?.ToString() : null)) is { } z)
        {
            var raw = state.Pending[^1].ToString() + c;
            state.Pending.Length--;
            Normalize(state, env, final: true);
            state.Units.Add(new CompositionUnit(z, raw));
            return;
        }
        // 記号・数字の前で、途中の n は ん に、読めない子音は英字のまま確定させる。
        Normalize(state, env, final: true);
        // 「記号の形」が自動なら、文章の打ち始めの / は ・。Space で / にできる。
        if (c == '/' && state.Units.Count == 0 && state.SlashAtStart)
        {
            var form = state.State.Options.Symbols.Fixed(c, closing: false) ?? '・';
            state.Units.Add(new CompositionUnit(form.ToString(), "/"));
            return;
        }
        // 記号は打った半角のまま読みにし、日本語の中の形は表示・確定するときに決める (NotationRules.Show)。- は JoinHyphens、, . は TypedMarks が決める。
        state.Units.Add(new CompositionUnit(c == '-' ? HyphenKana(state, env, state.Units.Count, joins: false) : c.ToString(), c.ToString()));
    }

    /// <summary>z + 記号: z&gt; → ．、 z/ → ・、z. → …、z, → ‥、z- → ～、z[ → 『、z] → 』。zh zj zk zl → ← ↓ ↑ →。</summary>
    private static char? ZSymbol(char c) => char.ToLowerInvariant(c) switch
    {
        '/' => '・',
        '.' => '…',
        '>' => '．',
        ',' => '‥',
        '-' => '～',
        '[' => '『',
        ']' => '』',
        'h' => '←',
        'j' => '↓',
        'k' => '↑',
        'l' => '→',
        _ => null,
    };

    /// <summary>
    /// 打った - を、かなの後ろ (入力の始めならキャレットの前のかなの後ろ) だけ長音 (さーばー・らーめん・n-to の ん の後) にし、ほかは半角の - (箇条書き・-v・-10・10-20) にする。
    /// かなの後ろでも、英数字の間で名前・略語をつなぐ - (J-core・e-mail) は半角。打った時点では後ろが分からないので、読みを作った後に決める。
    /// </summary>
    public static void JoinHyphens(TextReading state, TextEnv env) => JoinHyphensCore(state, env, copyOnWrite: false);

    /// <summary>
    /// <see cref="JoinHyphens"/> の読み取り専用版。どの - も書き換えないなら複製せずに <paramref name="replayed"/> をそのまま返す。
    /// </summary>
    public static TextReading JoinHyphensOrShare(TextReading replayed, TextEnv env) => JoinHyphensCore(replayed, env, copyOnWrite: true);

    private static TextReading JoinHyphensCore(TextReading state, TextEnv env, bool copyOnWrite)
    {
        var current = state;
        for (var i = 0; i < current.Units.Count; i++)
        {
            if (current.Units[i] is not { Raw: "-", Kana: "ー" or "-" } hyphen) continue;
            // すぐ後ろに打ったのが英数字
            var next = i + 1 < current.Units.Count
                ? current.Units[i + 1] is { Raw: [var c, ..] } ? c : (char?)null
                : current.Pending.Length > 0 ? current.Pending[0] : null;
            var joins = i > 0 && current.Units[i - 1].Raw is [.., var before] && char.IsAsciiLetterOrDigit(before) &&
                next is { } after && char.IsAsciiLetterOrDigit(after) && TypedMarks.JoinsName(current.Units, i, env);
            var kana = HyphenKana(current, env, i, joins);
            if (kana == hyphen.Kana) continue;
            if (copyOnWrite && ReferenceEquals(current, state)) current = state.Clone(state.State);
            current.Units[i] = hyphen with { Kana = kana };
        }
        return current;
    }

    // 読みのキャッシュ (TextReadings) は env.Context() を鍵に含むので、キャレットの前の文字が変われば読み直す
    private static string HyphenKana(TextReading state, TextEnv env, int i, bool joins) =>
        !joins && (i == 0 ? env.Context().PrecedingText : state.Units[i - 1].Kana) is [.., var last] && KanaChars.IsKana(last) ? "ー" : "-";

    /// <summary>
    /// 凍結済み <paramref name="typed"/> に確定・変換用の仕上げ (数字の後ろの単位・確定した子音・笑いの w・n 1 つの ん) をかけた読みを返す。
    /// 書き換えが不要で <see cref="TextReading.State"/> の読まれる値も <paramref name="state"/> と同じなら、複製せずに <paramref name="typed"/> をそのまま返す。
    /// </summary>
    public static TextReading FinishOrShare(TextReading typed, CompositionTextState state, TextEnv env)
    {
        var current = CanShareState(typed.State, state) ? typed : typed.Clone(state);
        FinishCore(ref current, typed, state, env);
        return current;
    }

    private static bool CanShareState(CompositionTextState a, CompositionTextState b) =>
        a.Mode == b.Mode && a.SuggestionAccepted == b.SuggestionAccepted && a.Options == b.Options && a.Settled == b.Settled;

    private static void FinishCore(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env)
    {
        SplitUnitAfterNumber(ref current, shared, targetState, env, final: true);
        Normalize(ref current, shared, targetState, env, final: false);
        KeepLaughter(ref current, shared, targetState, env);
        SplitLoneNs(ref current, shared, targetState, env);
    }

    private static TextReading EnsureMutable(ref TextReading current, TextReading? shared, CompositionTextState targetState)
    {
        if (ReferenceEquals(current, shared)) current = shared.Clone(targetState);
        return current;
    }

    /// <summary>
    /// ん を n 1 つで打って、後ろのかなと合わせて読まれた所を分ける: ん(nn)|お(o) → ん(n)|の(no) (nihonno: 日本の)、にゅ(nyu) → ん(n)|ゆ(yu) (kinyuu: 金融)。
    /// 分けるかは綴りだけでは決まらない (kinen は きねん、kinnen は きんえん・きんねん) ので、語の並びから決める (<see cref="CompositionDetector.LoneNs"/>)。
    /// </summary>
    private static void SplitLoneNs(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env)
    {
        // SKY 配列は ん のキーがあるので、打ったとおりに読む (うんあ を うんな にしない)
        if (env.Settings.InputLayout == Input.InputLayout.Sky) return;
        var typed = TypedText.Of(current, env);
        var loneNs = env.Detector.LoneNs(typed.Raw, typed.Conditions(), allJapanese: current.Mode != DisplayMode.Auto);
        if (loneNs.Count == 0) return;
        // 後ろの単位から見る (分けると後ろの番号がずれるので)
        var at = current.Units.Sum(u => u.Raw.Length);
        for (var i = current.Units.Count - 1; i >= Math.Max(current.SettledUnits, current.KeptUnits); i--)
        {
            at -= current.Units[i].Raw.Length;
            if (!loneNs.Contains(at) || current.Units[i].Raw is not [_, _, ..] raw) continue;
            // nn の 2 つ目の n は、次の単位の頭になる
            var joined = raw.Length == 2 && i + 1 < current.Units.Count ? 2 : 1;
            var rest = raw[1..] + (joined == 2 ? current.Units[i + 1].Raw : "");
            if (env.Detector.Romaji.AnalyzeFragment(rest.ToLowerInvariant()) is not { IsValid: true, Partial: "" } read) continue;
            var m = EnsureMutable(ref current, shared, targetState);
            m.Units.RemoveRange(i, joined);
            m.Units.Insert(i, new CompositionUnit("ん", raw[..1]));
            var position = 0;
            foreach (var token in read.Tokens)
            {
                m.Units.Insert(++i, new CompositionUnit(token.Kana, rest.Substring(position, token.Romaji.Length)));
                position += token.Romaji.Length;
            }
            i -= read.Tokens.Count;
        }
    }

    /// <summary>
    /// 英字の並びの最後の w の連続は、チャットの笑い (きたw・だねww・www・ほんと？w)。ww を っw と読まずに、
    /// 1 文字ずつ w のまま残す (確定・変換・記号の直前に呼ぶ)。英単語の最後の w (new・aww) はそのまま。
    /// </summary>
    private static void KeepLaughter(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env)
    {
        if (current.Mode != DisplayMode.Auto) return;
        // 後ろの英字の並びから順に見る (前を入れ替えると後ろの位置がずれるので)
        var end = current.Units.Count;
        var withPending = current.Pending.Length > 0;
        while (end > current.SettledUnits || withPending)
        {
            if (!withPending && !IsLetters(current.Units[end - 1]))
            {
                end--;
                continue;
            }
            var runStart = end;
            while (runStart > current.SettledUnits && IsLetters(current.Units[runStart - 1])) runStart--;
            KeepLaughterAt(ref current, shared, targetState, env, end, withPending);
            withPending = false;
            end = runStart;
        }
    }

    /// <summary>end の手前で終わる英字の並び (withPending なら入力途中の子音も) の最後の w の連続を、笑いなら w の単位にする。笑いの始まりを返す。</summary>
    private static int KeepLaughterAt(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env, int end, bool withPending)
    {
        var pendingLength = withPending ? current.Pending.Length : 0;
        for (var i = 0; i < pendingLength; i++) if (current.Pending[i] is not ('w' or 'W')) return end;
        var start = end;
        while (start > current.SettledUnits && current.Units[start - 1].Raw is [var c] && c is 'w' or 'W' && current.Units[start - 1].Kana is "っ" or "w" or "W") start--;
        var count = end - start + pendingLength;
        if (count == 0) return end;
        // 1 つだけの w は、日本語のかなの後ろ (きた + w) のときだけ笑いとみなす
        if (count == 1 && !(start > 0 && current.Units[start - 1].Kana is [var kana, ..] && kana is >= 'ぁ' and <= 'ヺ')) return end;
        // 前から続く英単語の終わり (aww・new・show) なら笑いではない。英単語とみなすのは、英字の並びの頭から始まる語か、同梱の辞書の語だけ
        // (english-words.generated.txt の短い語が音の途中から見つかる kiyagat|taw の taw で、笑いの w を英字にしていた)
        var pending = withPending ? current.PendingString() : "";
        var letters = string.Concat(current.Units.Skip(start).Take(end - start).Select(u => u.Raw)) + pending;
        var laugh = letters;
        for (var i = start - 1; i >= 0 && IsLetters(current.Units[i]); i--)
        {
            letters = current.Units[i].Raw + letters;
            var runStart = i == 0 || !IsLetters(current.Units[i - 1]);
            if (letters.Length >= 3 && (runStart ? env.Detector.Words.IsKnownEnglishWord(env.LearnedLanguages, letters) : env.Detector.Words.IsListedEnglishWord(env.LearnedLanguages, letters.ToLowerInvariant()))) return end;
        }
        var m = EnsureMutable(ref current, shared, targetState);
        m.Units.RemoveRange(start, end - start);
        if (withPending) m.Pending.Clear();
        m.Units.InsertRange(start, laugh.Select(w => new CompositionUnit(w.ToString(), w.ToString())));
        return start;
    }

    /// <summary>
    /// 英字を打って、英字かかなを見せている単位か。英字から作った記号 (zl → →) は含めない (英字の並びに入れると、単位・笑いの判定に混ざる)。
    /// </summary>
    private static bool IsLetters(CompositionUnit unit)
    {
        var raw = unit.Raw;
        if (raw.Length == 0) return false;
        for (var i = 0; i < raw.Length; i++) if (!char.IsAsciiLetter(raw[i])) return false;
        var kana = unit.Kana;
        for (var i = 0; i < kana.Length; i++) if (!char.IsLetter(kana[i])) return false;
        return true;
    }

    /// <summary>text の文字がすべて c か。</summary>
    private static bool AllSame(string text, char c)
    {
        for (var i = 0; i < text.Length; i++) if (text[i] != c) return false;
        return true;
    }

    /// <summary>
    /// 数字のすぐ後ろの単位 (10mm、5min、3mol)。ローマ字として読める綴りでも英字のままにする
    /// (10mmで が 10っまで、5min が 5みん、50ccで が 50っcで になっていた: issue #130)。
    /// ローマ字として読めない単位 (kg、cm、px) は今までどおり英字になる。
    /// 数字の後ろでよく打つ日本語 (人 nin、個 ko、回 kai、万 man、度 do、時 ji) と同じ綴りの単位は入れない。
    /// </summary>
    private static readonly ImmutableArray<string> UnitWords =
    [
        "mmol", "kcal", "mhz", "ghz", "khz", "kwh", "mah", "mol", "min", "sec", "rem", "dpi", "ppi", "fps", "bpm", "rpm", "mph", "kph", "ppm", "ppb", "ppt",
        "mm", "cm", "km", "nm", "um", "mg", "kg", "ml", "dl", "ms", "ns", "hz", "kb", "mb", "gb", "tb", "px", "pt", "em", "wh", "cc",
    ];

    private static void SplitUnitAfterNumber(TextReading state, TextEnv env, bool final)
    {
        var current = state;
        SplitUnitAfterNumber(ref current, null, state.State, env, final);
    }

    /// <summary>
    /// 数字の後ろに打った英字 (と打ちかけ) が単位で始まるなら、その単位を英字のままの単位 (1 文字ずつ) にする。
    /// 単位の後ろにまだ文字が続くとき (10mm + で) か、確定するとき (final) だけ。より長い単位の打ちかけ (mm + o → mmol) なら待つ。
    /// </summary>
    private static void SplitUnitAfterNumber(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env, bool final)
    {
        // 最後の数字の位置 (その後ろが英字だけのとき)
        var digit = current.Units.Count - 1;
        while (digit >= 0 && IsLetters(current.Units[digit])) digit--;
        // 確定・変換に進んだ範囲の単位は変えない
        if (digit < 0 || digit + 1 < current.SettledUnits || current.Units[digit].Raw is not [var d] || !char.IsAsciiDigit(d)) return;
        var run = string.Concat(current.Units.Skip(digit + 1).Select(u => u.Raw)) + current.Pending;
        var lower = run.ToLowerInvariant();
        // 確定のとき、数字の後ろに母音 1 文字だけ (GPT-4o の 4o) は型番。4お にしない (issue #1417)。
        // 単位 (5min) と同じく、確定するときに決める (打っている間は 4お。続けて打つ 4oku は 4億)。
        // i だけ除くのは、数字の直後の い 1 文字が 位 (1位・2位) として日本語でよく打たれるから。
        // a・u・e・o は、数字の直後で 1 文字だけで終わる日本語の語にならない (を は wo、へ は he と打つ。円 en・億 oku などは
        // 2 文字以上続くので、この決まりに当たらない)
        var digitsStart = digit;
        while (digitsStart > 0 && current.Units[digitsStart - 1].Raw is [var earlier] && char.IsAsciiDigit(earlier)) digitsStart--;
        // 数字のすぐ前がかなとして読んだ英字 (kono|4o の no) なら、日本語の後ろの数字なので、ここでは決めない (前のかなを英字に戻さない)。
        // 数字の前の英字が 1 文字だけ (m3e) なら、英字 1 文字 + 数字 + 英字 1 文字の略語の形 (i18n・m3e) なので、ここでも決めない。
        // かなにならなかった 2 文字以上の英字 (gpt4o) は型番の名前なので対象にする
        var (letters, afterKana) = LettersBefore(current, digitsStart);
        if (final && lower is "a" or "u" or "e" or "o" && letters != 1 && !afterKana)
        {
            var m = EnsureMutable(ref current, shared, targetState);
            m.Units.RemoveRange(digit + 1, m.Units.Count - digit - 1);
            m.Units.Add(new CompositionUnit(run, run));
            m.Pending.Clear();
            return;
        }
        SplitUnitWord(ref current, shared, targetState, env, digit, run, final);
    }

    /// <summary>index より前に続く、英字の単位の英字の数と、その前がかなとして読んだ英字か (かなとして読んだ英字で止める)。</summary>
    private static (int Letters, bool AfterKana) LettersBefore(TextReading state, int index)
    {
        var letters = 0;
        for (var k = index - 1; k >= 0 && state.Units[k].Raw is { Length: > 0 } raw && raw.All(char.IsAsciiLetter); k--)
        {
            if (state.Units[k].Kana != raw) return (letters, true);
            letters += raw.Length;
        }
        return (letters, false);
    }

    /// <summary>数字 (digit の単位) の後ろに打った英字 run が単位 (<see cref="UnitWords"/>) で始まるなら、その単位を英字のままの単位にする。</summary>
    private static void SplitUnitWord(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env, int digit, string run, bool final)
    {
        var lower = run.ToLowerInvariant();
        foreach (var unit in UnitWords)
        {
            if (!lower.StartsWith(unit, StringComparison.Ordinal)) continue;
            // まだ続きを打つかもしれない。ただし同じ子音を重ねた単位 (cc) は、日本語なら っ + 次の音 で続きが要るので、
            // 打った時点で単位として見せる (50cc を打っている途中に 50っc と出ていた: issue #130)。
            if (lower.Length == unit.Length && !final && !(unit is [var c1, var c2] && c1 == c2 && UnitWords.All(u => u == unit || !u.StartsWith(unit, StringComparison.Ordinal)))) return;
            if (lower.Length > unit.Length && UnitWords.Any(u => u.Length > unit.Length && u.StartsWith(lower[..(unit.Length + 1)], StringComparison.Ordinal))) return;
            // 小文字の母音が続くなら、ローマ字の語の途中 (10mina → 10みな) かもしれないので単位にしない
            // ただし単位の最後の文字の前までがローマ字として読めない (51km|ijou の k) なら、母音とつなげても読めないので単位 (51km以上)
            if (lower.Length > unit.Length && lower[unit.Length] is 'a' or 'i' or 'u' or 'e' or 'o' &&
                env.Detector.Romaji.Analyze(lower[..(unit.Length - 1)]) is { IsValid: true, Partial: "" }) return;
            var m = EnsureMutable(ref current, shared, targetState);
            m.Units.RemoveRange(digit + 1, m.Units.Count - digit - 1);
            foreach (var letter in run[..unit.Length]) m.Units.Add(new CompositionUnit(letter.ToString(), letter.ToString()));
            m.Pending.Clear();
            m.Pending.Append(run[unit.Length..]);
            return;
        }
    }

    private static void Normalize(TextReading state, TextEnv env, bool final)
    {
        var current = state;
        Normalize(ref current, null, state.State, env, final);
    }

    /// <summary>Pending のうち、音として確定した部分を単位に移す。</summary>
    private static void Normalize(ref TextReading current, TextReading? shared, CompositionTextState targetState, TextEnv env, bool final)
    {
        if (final) SplitUnitAfterNumber(ref current, shared, targetState, env, final: true);
        if (current.Pending.Length == 0) return;
        var romaji = env.Detector.Romaji;
        while (current.Pending.Length > 0)
        {
            var original = current.PendingString();
            var analysis = romaji.AnalyzeFragment(original.ToLowerInvariant(), final);
            if (analysis.IsValid && analysis.Tokens.Count == 0 && !final) return;

            var m = EnsureMutable(ref current, shared, targetState);
            var position = 0;
            foreach (var token in analysis.Tokens)
            {
                m.Units.Add(new CompositionUnit(token.Kana, original.Substring(position, token.Romaji.Length)));
                position += token.Romaji.Length;
            }

            if (analysis.IsValid)
            {
                var rest = original[position..];
                m.Pending.Clear();
                // 確定時: かなにならずに残った子音は英字のまま。
                if (final) foreach (var c in rest) m.Units.Add(new CompositionUnit(c.ToString(), c.ToString()));
                else m.Pending.Append(rest);
                return;
            }

            // ローマ字として読めない文字 (google の l など) は英字 1 文字の単位にして、続きを読み直す。
            m.Units.Add(new CompositionUnit(original[position].ToString(), original[position].ToString()));
            m.Pending.Clear();
            m.Pending.Append(original[(position + 1)..]);
        }
    }
}
