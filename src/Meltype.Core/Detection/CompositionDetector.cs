// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using MeltCore.Detection;
using Meltype.Libraries.Chars;
using Meltype.Libraries.Lexicon;

namespace Meltype.Detection;

/// <summary>
/// 変換ボックスの中身のうち、どこを英字のまま見せるかを決める。
///
/// 日本語入力中に google と打って「ごおｇぇ」になるのを防ぐのが目的。英語かどうかは語ごとに判定するので、
/// 「きょうは google」なら google の部分だけが英字になる。区切り方は <see cref="LanguageEngine"/> が、かな漢字変換と同じ辞書から決める。
/// </summary>
internal sealed class CompositionDetector
{
    /// <summary>
    /// 別案を探すとき、英語の語・n 1 つの ん 1 つの重みに足す・引く量と、選んだ区切りより重くてもよい量 (botto は bot|と より ぼっと が 2500 軽い)。
    /// 辞書の単位で、確率が e 倍違うと 500。
    /// </summary>
    private const int Leaning = 4000, AlternativeMargin = 3000;

    /// <summary>別案を探すとき、英語の語 1 つ・n 1 つで打った ん 1 つの重みに足す量。</summary>
    private readonly record struct Lean(int English = 0, int LoneN = 0);

    private static readonly ImmutableArray<Lean> Leans = [new(English: -Leaning), new(English: Leaning), new(LoneN: -Leaning), new(LoneN: Leaning)];

    private CompositionDetector(DetectorParts parts, IEnumerable<string> userJapaneseWords, LinkWeights weights, Action<string>? latticeTrace)
    {
        Words = new WordJudge(parts.Romaji, parts.English, parts.Proper, userJapaneseWords);
        Lattice = new ReadingLattice(Words, weights) { LatticeTrace = latticeTrace };
        Engine = new LanguageEngine(parts.Lexicon, parts.Keys);
        Typos = new TypoCorrector(Engine.Detector);
    }

    /// <summary>語の判定。</summary>
    internal WordJudge Words { get; }

    /// <summary>日英の区切りのラティス。</summary>
    internal ReadingLattice Lattice { get; }

    /// <summary>日英の区切りとかな漢字変換のエンジン。</summary>
    internal LanguageEngine Engine { get; }

    private TypoCorrector Typos { get; }

    public static CompositionDetector CreateDefault(string? userDictionaryDirectory = null, Config.RomajiTable romajiTable = Config.RomajiTable.Standard) =>
        CreateDefault(userDictionaryDirectory, LinkWeights.Default, romajiTable);

    /// <summary>辺をつなぐ重みを変えて作る (重みを探す道具 --tune-weights が使う)。latticeTrace は <see cref="ReadingLattice.LatticeTrace"/> (--segments)。</summary>
    internal static CompositionDetector CreateDefault(string? userDictionaryDirectory, LinkWeights weights, Config.RomajiTable romajiTable = Config.RomajiTable.Standard, Action<string>? latticeTrace = null) =>
        new(DetectorParts.Load(userDictionaryDirectory, romajiTable), DictionarySource.LoadUser("japanese.txt", userDictionaryDirectory), weights, latticeTrace);

    public RomajiDetector Romaji => Words.Romaji;

    public ProperNouns ProperNouns => Words.ProperNouns;

    /// <summary>
    /// 単位列 (+ 入力途中の子音) を英語区間と日本語区間に分ける。
    /// </summary>
    /// <param name="reasons">渡したら、区切りを選んだ理由を足す (確定のログ用。issue #1644)。文字列にするのはログに書くときだけ。</param>
    internal IReadOnlyList<CompositionSegment> Segment(IReadOnlyList<CompositionUnit> units, string pending, SegmentConditions conditions, List<Func<bool, string>>? reasons = null) =>
        SegmentAlternatives(units, pending, conditions, 1, reasons)[0];

    internal IReadOnlyList<CompositionSegment> Segment(Prepared prepared, string pending, SegmentConditions conditions, List<Func<bool, string>>? reasons = null) =>
        SegmentAlternatives(prepared, pending, conditions, 1, reasons)[0];

    /// <summary>
    /// <see cref="Segment"/> の区切りと、その別案 (count 案まで)。先頭は <see cref="Segment"/> と同じ。
    /// 別案は軽い順に、英語寄り・日本語寄りの区切りと、ん を n 1 つで打ったかで読みが変わる案 (tanni → 単に・単位)。その後ろに、
    /// 打った英字をすべてローマ字として読んだ案 (botto → ぼっと)。記号の入った語は別案を出さない。
    /// </summary>
    internal IReadOnlyList<IReadOnlyList<CompositionSegment>> SegmentAlternatives(IReadOnlyList<CompositionUnit> units, string pending, SegmentConditions conditions, int count, List<Func<bool, string>>? reasons = null) =>
        SegmentAlternatives(Prepared.Of(units), pending, conditions, count, reasons);

    internal IReadOnlyList<IReadOnlyList<CompositionSegment>> SegmentAlternatives(Prepared prepared, string pending, SegmentConditions conditions, int count, List<Func<bool, string>>? reasons = null)
    {
        var token = pending.Length == 0 ? prepared.Raw : prepared.Raw + pending;
        if (IsOpaqueToken(token, conditions.EnglishMentions))
        {
            reasons?.Add(_ => "記号の入った語 (メールアドレス・URL・_ の入った名前など) なので英字のまま");
            return [[new CompositionSegment(true, "", token)]];
        }
        var segments = new LanguageSegments(prepared, pending, Engine.Detector, conditions);
        var chosen = Read(token, conditions);
        var alternatives = new List<IReadOnlyList<CompositionSegment>> { segments.Of(chosen) };
        reasons?.Add(recordText => Explain(token, conditions, recordText));
        if (count > 1)
        {
            var hasEnglish = false;
            for (var i = 0; i < chosen.Words.Count; i++)
            {
                if (chosen.Words[i].Kind == SpanKind.English) { hasEnglish = true; break; }
            }
            var hasAmbiguousN = HasAmbiguousN(token);
            var activeLeans = new List<Lean>(Leans.Length);
            for (var i = 0; i < Leans.Length; i++)
            {
                var lean = Leans[i];
                if ((lean.English <= 0 || hasEnglish) && (lean.LoneN == 0 || hasAmbiguousN)) activeLeans.Add(lean);
            }
            var readings = ReadBatch(token, conditions, activeLeans);
            var ranked = new List<(KeyReading Reading, int Dearer, int Order)>(readings.Length);
            for (var i = 0; i < readings.Length; i++)
            {
                var dearer = DearerOf(readings[i], activeLeans[i], chosen);
                if (dearer <= AlternativeMargin) ranked.Add((readings[i], dearer, i));
            }
            ranked.Sort(static (a, b) => a.Dearer != b.Dearer ? a.Dearer.CompareTo(b.Dearer) : a.Order.CompareTo(b.Order));
            for (var i = 0; i < ranked.Count; i++) AddNew(segments.Of(ranked[i].Reading));
        }
        // すべてローマ字として読んだ案。入力途中の子音は含めない (日本語の区間と同じく、変換するときに足す)。
        // ローマ字として読めない英字が残る読み (google → ごおgぇ) は、日本語の案にならないので出さない
        if (!HasAsciiLetter(prepared.Kana) && !HasAsciiLetter(Words.Romaji.ConvertLenient(pending.ToLowerInvariant(), final: true)))
            AddNew([new CompositionSegment(false, prepared.Kana, token)]);
        return alternatives;

        void AddNew(IReadOnlyList<CompositionSegment> found)
        {
            if (alternatives.Count < count && !alternatives.Any(a => a.SequenceEqual(found))) alternatives.Add(found);
        }
    }

    /// <summary>英語の候補を軽くして読んだ結果 (ClauseCandidates.EnglishSplit の事前判定用)。</summary>
    internal KeyReading ReadLeaningEnglish(LanguageMemory? learning, string raw) =>
        Read(raw, new SegmentConditions { Learned = learning }, new Lean(English: -Leaning));

    /// <summary>
    /// 英語の候補を軽くして区切り直した結果 (変換の候補に、日本語にした語の英語を含む区切り midika → midiか を出すのに使う)。
    /// </summary>
    internal IReadOnlyList<CompositionSegment> SegmentLeaningEnglish(LanguageMemory? learning, IReadOnlyList<CompositionUnit> units) =>
        SegmentLeaningEnglish(learning, Prepared.Of(units));

    internal IReadOnlyList<CompositionSegment> SegmentLeaningEnglish(LanguageMemory? learning, Prepared prepared)
    {
        var conditions = new SegmentConditions { Learned = learning };
        return new LanguageSegments(prepared, "", Engine.Detector, conditions).Of(Read(prepared.Raw, conditions, new Lean(English: -Leaning)));
    }

    /// <summary>
    /// 打った文字のうち、後ろのかなと合わせて読まない ん の n の位置。後ろがな行・や行の語なら、ん を n 1 つで打つ人がいる
    /// (nihonno: にほんお でなく にほんの、senyou: せにょう でなく せんよう)。
    /// </summary>
    /// <param name="allJapanese">英語とみなさずに、すべてローマ字として読む (F6 でかなにしたときなど)。</param>
    internal IReadOnlyList<int> LoneNs(string raw, SegmentConditions conditions, bool allJapanese) =>
        raw.Contains('n', StringComparison.OrdinalIgnoreCase)
            ? [.. Read(raw, conditions, allJapanese: allJapanese).Words.Where(w => w.Kind == SpanKind.Japanese).SelectMany(w => w.LoneNs)] : [];

    /// <summary>打った文字 raw の打ち間違い。英語だけになる直しはしない (名前・コマンドは、辞書に無い綴りでも打ったとおり)。</summary>
    internal TypoFix? FindTypo(string raw, SegmentConditions conditions)
    {
        if (raw.Length == 0 || IsOpaqueToken(raw, conditions.EnglishMentions)) return null;
        if (Typos.Find(raw, Read(raw, conditions), conditions.Learned) is not { } fix) return null;
        return Read(raw[..fix.Start] + fix.Right + raw[fix.End..], conditions).Words.Any(w => w.Kind == SpanKind.Japanese) ? fix : null;
    }

    /// <summary>
    /// 読んだ結果を決めるもの。比べる順は、安いものから (<see cref="Raw"/> の長さと文字・<see cref="Lean"/>・<see cref="AllJapanese"/>・版) にして、
    /// 最後に <see cref="SegmentConditions"/> を比べる (キーごとに何度も比べるので、まず長さと文字で外す)。
    /// </summary>
    private readonly record struct ReadKey(string Raw, Lean Lean, bool AllJapanese, int LearnedVersion, int UserWordsVersion, SegmentConditions Conditions);

    /// <summary>読んだ結果 1 つ (<see cref="_recent"/> の枠)。作ったら書き換えないので、並列に読んでもよい。</summary>
    private sealed class RecentEntry(ReadKey key, KeyReading reading)
    {
        public readonly ReadKey Key = key;
        public readonly KeyReading Reading = reading;
    }

    // 1 キーごとに、表示・Space の扱いなどで同じものを何度も読む。最近の分だけ持つ。
    // 枠は作り直さず、空いている枠 (順に回る) を置き換える。枠の読み書きは 1 つの参照の出し入れなので、
    // テストのように並列に読んでも壊れない (取り違えたら読み直しになるだけ)
    private const int Kept = 32, KeptMask = Kept - 1;
    private readonly RecentEntry?[] _recent = new RecentEntry?[Kept];
    private int _next;

    /// <summary>KeyLattice.CanBeLoneN が発火し得る並び (nn・ny) を含むか。無ければ LoneNBias を動かしても区切りは変わらない。</summary>
    private static bool HasAmbiguousN(string raw)
    {
        for (int i = 0; i < raw.Length - 1; i++)
            if (raw[i] is 'n' or 'N' && raw[i + 1] is 'n' or 'N' or 'y' or 'Y') return true;
        return false;
    }

    private KeyReading Read(string raw, SegmentConditions conditions, Lean lean = default, bool allJapanese = false)
    {
        var key = new ReadKey(raw, lean, allJapanese, conditions.Learned?.Version ?? -1, Engine.UserWords.Version, conditions);
        if (TryGetRecent(key) is { } cached) return cached;
        var reading = Engine.Detector.ReadWords(raw, OptionsFor(conditions, lean, allJapanese), conditions.Learned);
        StoreRecent(key, reading);
        return reading;
    }

    /// <summary>複数バイアス案を一括で読む。キャッシュに無い案が 2 件以上あるときは 1 回のラティス構築を使い回す。</summary>
    private KeyReading[] ReadBatch(string raw, SegmentConditions conditions, List<Lean> leans)
    {
        var results = new KeyReading[leans.Count];
        var learnedVersion = conditions.Learned?.Version ?? -1;
        var userWordsVersion = Engine.UserWords.Version;
        Span<int> missIndices = stackalloc int[leans.Count];
        Span<(int EnglishBias, int LoneNBias)> missLeans = stackalloc (int, int)[leans.Count];
        var missCount = 0;
        for (var i = 0; i < leans.Count; i++)
        {
            var key = new ReadKey(raw, leans[i], false, learnedVersion, userWordsVersion, conditions);
            if (TryGetRecent(key) is { } cached) results[i] = cached;
            else
            {
                missIndices[missCount] = i;
                missLeans[missCount] = (leans[i].English, leans[i].LoneN);
                missCount++;
            }
        }
        if (missCount == 0) return results;
        if (missCount == 1)
        {
            var idx = missIndices[0];
            results[idx] = Read(raw, conditions, leans[idx]);
            return results;
        }
        var batch = Engine.Detector.ReadWordsBatch(raw, OptionsFor(conditions, default, allJapanese: false), missLeans[..missCount], conditions.Learned);
        for (var m = 0; m < missCount; m++)
        {
            var idx = missIndices[m];
            var key = new ReadKey(raw, leans[idx], false, learnedVersion, userWordsVersion, conditions);
            StoreRecent(key, batch[m]);
            results[idx] = batch[m];
        }
        return results;
    }

    private KeyReading? TryGetRecent(ReadKey key)
    {
        var recent = _recent;
        for (var i = 0; i < recent.Length; i++)
            if (Volatile.Read(ref recent[i]) is { } entry && entry.Key == key) return entry.Reading;
        return null;
    }

    private void StoreRecent(ReadKey key, KeyReading reading) =>
        Volatile.Write(ref _recent[(int)((uint)Interlocked.Increment(ref _next) & KeptMask)], new RecentEntry(key, reading));

    private static DetectionOptions OptionsFor(SegmentConditions conditions, Lean lean, bool allJapanese) => new()
    {
        Mode = allJapanese ? DetectionMode.JapaneseOnly : conditions.Manual ? DetectionMode.JapaneseFirst : DetectionMode.Auto,
        TextBefore = conditions.Before,
        BeforeEnglish = conditions.BeforeEnglish,
        AtSignVerbatim = conditions.EnglishMentions,
        CommandPrefixVerbatim = !conditions.SlashAsDot,
        EnglishBias = lean.English,
        LoneNBias = lean.LoneN,
    };

    /// <summary>重みに lean を足して選び直した区切りと、それが選んだ区切りより重い量。</summary>
    private (KeyReading Reading, int Dearer) Leaned(string raw, SegmentConditions conditions, Lean lean, KeyReading? chosen = null)
    {
        var reading = Read(raw, conditions, lean);
        return (reading, DearerOf(reading, lean, chosen ?? Read(raw, conditions)));
    }

    private static int DearerOf(KeyReading reading, Lean lean, KeyReading chosen)
    {
        var englishCount = 0;
        var loneNCount = 0;
        var words = reading.Words;
        for (var i = 0; i < words.Count; i++)
        {
            if (words[i].Kind == SpanKind.English) englishCount++;
            loneNCount += words[i].LoneNs.Count;
        }
        return reading.Cost - (lean.English * englishCount + lean.LoneN * loneNCount) - chosen.Cost;
    }

    /// <summary>選んだ区切りと次点。次点は、英語寄り・日本語寄りにしていって最初に語の言語が変わった区切りのうち、軽い方。</summary>
    private string Explain(string text, SegmentConditions conditions, bool recordText)
    {
        var chosen = Read(text, conditions);
        var languages = LanguageOf(chosen);
        var (runner, dearer) = ((int[])[-1, 1]).Select(way => Enumerable.Range(0, 4).Select(i => Leaned(text, conditions, new Lean(English: way * Leaning << i))).FirstOrDefault(r => LanguageOf(r.Reading) != languages))
            .Where(r => r.Reading is not null).DefaultIfEmpty().MinBy(r => r.Dearer);
        return $"区切り {Describe(chosen)} 計 {chosen.Cost}" + (runner is null ? "、ほかの区切りなし" : $"、次点 {Describe(runner)} (差 {dearer})");

        // 語ごとに 言語:打った文字=表記+重み を並べる。打った文字を出さないなら、文字の代わりに文字数を出す (JA(6)+5120)
        string Describe(KeyReading reading) => string.Join(" ", reading.Words.Select(w =>
        {
            var (raw, label) = (text[w.Start..w.End], w.Kind switch { SpanKind.English or SpanKind.Verbatim => "EN", SpanKind.Japanese => "JA", _ => "--" });
            return (recordText ? $"{label}:{raw}{(w.Surface.Length > 0 && w.Surface != raw ? "=" + w.Surface : "")}" : $"{label}({raw.Length})") + $"+{w.Cost}";
        }));

        static string LanguageOf(KeyReading reading) => string.Concat(reading.Words.Select(w => new string(w.Kind == SpanKind.English ? 'E' : w.Kind == SpanKind.Japanese ? 'J' : '-', w.End - w.Start)));
    }

    // Structured Latin tokens are opaque; their components are not Japanese readings.
    // englishMentions が OFF なら、語の頭の @ だけの語 (@tanakasan・(@tanakasan) は日本語と比べる。名前の文字の後ろに @ のある語 (taro@example.com) は英字のまま
    private static bool IsOpaqueToken(string token, bool englishMentions) =>
        AllPrintable(token) &&
        (token.Contains('@') && HasAsciiLetter(token) && (englishMentions || !OnlyMentionAts(token)) || token.Contains('_') || token.Contains("://", StringComparison.Ordinal) || IsStylizedName(token) || IsHexColor(token));

    private static bool AllPrintable(string token)
    {
        for (var i = 0; i < token.Length; i++) if (token[i] is < '!' or > '~') return false;
        return true;
    }

    private static bool HasAsciiLetter(string token)
    {
        for (var i = 0; i < token.Length; i++) if (char.IsAsciiLetter(token[i])) return true;
        return false;
    }

    private static bool HasAsciiLetterUpper(string token)
    {
        for (var i = 0; i < token.Length; i++) if (char.IsAsciiLetterUpper(token[i])) return true;
        return false;
    }

    /// <summary>token の @ がすべて語の頭の @ (<see cref="MentionChars.StartsAfter"/>) か。</summary>
    private static bool OnlyMentionAts(string token)
    {
        for (var i = 0; i < token.Length; i++)
        {
            if (token[i] == '@' && !MentionChars.StartsAfter(i > 0 ? token[i - 1] : null)) return false;
        }
        return true;
    }

    /// <summary>
    /// 16 進の色 (#30b0e8・#fff0)。英字の後ろに数字が続くものだけ: 英字だけ (#cafe) はハッシュタグの日本語 (#かふぇ)、
    /// 数字の後ろに英字だけが続くもの (#2392de) は Issue の番号 + 日本語 (#2392で) と区別できない。
    /// </summary>
    private static bool IsHexColor(string token)
    {
        if (token.Length is not (4 or 5 or 7 or 9) || token[0] != '#') return false;
        var digits = true;  // ここまでが数字だけか (数字の後ろに英字だけが続く #2392de を除く)
        var letterThenDigit = false;
        for (var i = 1; i < token.Length; i++)
        {
            var c = token[i];
            if (!char.IsAsciiHexDigit(c)) return false;
            if (!char.IsAsciiDigit(c)) digits = false;
            else if (!digits) letterThenDigit = true;
        }
        return letterThenDigit;
    }

    /// <summary>
    /// 記号を混ぜて書く名前・略語か (#303)。英字 1 文字ずつを . で区切った大文字を含む略語 (B.o.B、U.S.A.) と、
    /// 大文字で始まり、英字のすぐ後ろに $ が入った名前 (Chri$tian、Ke$ha、A$AP)。日本語の打ちかけではない。
    /// </summary>
    private static bool IsStylizedName(string token) =>
        HasAsciiLetterUpper(token) && DottedLetters.IsMatch(token) ||
        token.Length > 0 && char.IsAsciiLetterUpper(token[0]) && DollarName.IsMatch(token);

    private static readonly System.Text.RegularExpressions.Regex DottedLetters = new(@"^(?:[A-Za-z]\.)+[A-Za-z]\.?$");
    private static readonly System.Text.RegularExpressions.Regex DollarName = new(@"^[A-Za-z]+(?:\$[A-Za-z]*)+$");
}
