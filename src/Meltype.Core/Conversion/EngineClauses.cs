// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Detection;
using Meltype.Engines;
using Meltype.Notation;
using Meltype.Rewriting;
using static Meltype.Libraries.Chars.TextChars;

namespace Meltype.Conversion;

/// <summary>読みの区間を変換エンジンで文節にし、変換エンジンの答えを直す (打った記号を残す・記号の幅)。変換エンジンへの要求はここから出す。</summary>
internal static class EngineClauses
{
    /// <summary>打った対になる記号 1 つだけの文節か。</summary>
    internal static bool IsPairedSymbol(Clause clause) => clause is Clause.Japanese && clause.Reading is [var c] && NotationRules.IsPairedSymbol(c);

    /// <summary>打った記号だけの文節か (変換エンジンに渡さず、記号だけの文節にする: <see cref="ConvertJapaneseSegment"/>)。</summary>
    internal static bool IsSymbols(Clause clause) => clause is Clause.Japanese && clause.Reading.Length > 0 && HasOnlyTypedSymbols(clause.Reading);

    private static bool HasOnlyTypedSymbols(string reading)
    {
        for (var i = 0; i < reading.Length; i++) if (!NotationRules.IsTypedSymbol(reading[i])) return false;
        return true;
    }

    /// <summary>
    /// 区切りの 1 案の文節。英語区間はそのまま、日本語区間は文脈を付けて変換エンジンで文節に区切って変換する。
    /// 英語区間も、ローマ字として読めれば日本語の候補 (go → 語 ご ゴ) を後ろに足す。preferJapanese (Shift+Space) なら前に出す。
    /// use は変換エンジンに頼む用途 (英日の区切りの案の 2 番目以降は <see cref="ConversionUse.Alternative"/>: <see cref="Sentences"/> の OtherAlternatives)。
    /// </summary>
    internal static List<Clause> BuildClauses(CompositionTextState text, ConversionEnv env, IReadOnlyList<CompositionSegment> segments, bool preferJapanese, ConversionUse use)
    {
        var clauses = new List<Clause>();
        var typed = TypedText.Of(text, env);
        var shown = TextComposer.TypedSpans(segments, env);
        // 変換エンジンに渡す、この区間より前の文字。文節を足すたびに伸ばす (区間ごとに全部つなぎ直さない)
        // 英語の文節は打った英字 (github) を変換エンジンに渡す (TextComposer.JapaneseClauses と同じ)。
        // 最初の候補が大文字小文字だけ違う (固有名詞を直した GitHub) なら打った英字、それ以外 (ユーザー辞書の ;ty → ありがとうございます) は最初の候補
        var composed = new StringBuilder();
        string Before() => SegmentBefore(env, composed.ToString());
        for (var s = 0; s < segments.Count; s++)
        {
            var segment = segments[s];
            if (segment.IsEnglish)
            {
                if (segment.IsProtected && !preferJapanese)
                {
                    Add(new Clause.English(segment.Raw, [segment.Raw]));
                    continue;
                }
                var english = ClauseCandidates.Distinct([.. env.Sources.UserDictionary?.Lookup(segment.Raw.ToLowerInvariant()) ?? [], .. ClauseCandidates.EnglishCandidates(env, segment.Raw, shown[s].Text)]);
                // 記号だけの英語区間にも、同梱の記号候補 (... → …) を出す。
                if (AllSymbols(segment.Raw))
                    english = ClauseCandidates.Distinct([.. english, .. env.Sources.Candidates?.Lookup(segment.Raw) ?? []]);
                var kana = typed.KanaForSegment(segments, s);
                var reading = ClauseCandidates.EnglishReading(env, segment.Raw, kana);
                List<string> romaji = reading is null ? [] : ClauseCandidates.JapaneseCandidates(env, reading, null, Before(), use);
                // カタカナ表記 (export → エクスポート) は候補の最後。英字・ローマ字として読んだ候補の順は変えず、選んだときだけカタカナにする
                var katakana = (env.Sources.Candidates?.KatakanaSpellings(segment.Raw.ToLowerInvariant()) ?? []).Where(k => !romaji.Contains(k)).ToList();
                // カタカナ表記を選んでも、英語の綴りは日本語の読みでないので、その語を日本語として覚えない (覚えると次から export が えxぽrt になる)
                Add(new Clause.English(segment.Raw, preferJapanese && romaji.Count > 0
                    ? ClauseCandidates.Distinct([.. romaji, .. english, .. katakana])
                    : ClauseCandidates.Distinct([.. english, .. romaji, .. katakana]))
                { RomajiKana = kana, NotLearned = [.. katakana] });
                continue;
            }
            if (segment.Kana.Length == 0) continue;
            var before = Before();
            var japanese = PostProcessJapaneseClauses(ConvertJapaneseSegment(text, env, segment.Kana, before, use), env, before);
            // 候補の最後に、打ったままの英字 (あぴ → api) と全角の英字も出す (Space を連打して英字に戻せる)。
            var offset = 0;
            foreach (var converted in japanese)
            {
                var clause = converted with { Raw = typed.RawForReading(segments, s, offset, converted.Reading.Length) };
                offset += clause.Reading.Length;
                // 書き換えた文節は 1 つのまとまりで、書き換えた形と元の文字のほかの候補を足さない
                Add(clause.IsUnit ? clause : ClauseCandidates.WithTypedCandidates(text, env, ClauseCandidates.AddCandidates(env, clause)));
            }
        }
        return WithSymbolWidths(text, env, clauses);

        void Add(Clause clause)
        {
            clauses.Add(clause);
            composed.Append(clause is Clause.English && string.Equals(clause.First, clause.Reading, StringComparison.OrdinalIgnoreCase) ? clause.Reading : clause.First);
        }
    }

    /// <summary>text に英数字が無いか (記号だけか)。</summary>
    private static bool AllSymbols(string text)
    {
        for (var i = 0; i < text.Length; i++) if (char.IsLetterOrDigit(text[i])) return false;
        return true;
    }

    /// <summary>
    /// 変換エンジンが返した文節の並びに、書き換えの規則 (<see cref="ConversionEnv.Rewriter"/>) を当てる。
    /// 書き換えた文節は、書き換えた形と元の文字だけを候補にする 1 つのまとまり (<see cref="Clause.Rewritten"/>)。
    /// 書き換えないなら、渡した並びをそのまま返す (書き換えない入力で並びを作り直さない)。呼ぶ側は返した並びを書き換えない。
    /// </summary>
    internal static List<Clause> PostProcessJapaneseClauses(List<Clause> clauses, ConversionEnv env, string? before) =>
        env.Rewriter is { } rewriter ? Rewrite(clauses, rewriter, before) : clauses;

    internal static List<Clause> Rewrite(IReadOnlyList<Clause> clauses, IRewriter rewriter, string? before)
    {
        var rewritten = rewriter.Rewrite([.. clauses.Select(c => new RewriteClause(c.IsEnglish ? RewriteClauseKind.English : RewriteClauseKind.Japanese, c.First, c.Reading))], before);
        var result = new List<Clause>(rewritten.Count);
        var index = 0;
        foreach (var r in rewritten)
        {
            var original = clauses.Skip(index).Take(r.Original.Count).ToList();
            index += r.Original.Count;
            if (original is [var source] && r.Text == source.First) result.Add(source);
            else
                result.Add(new Clause.Rewritten(string.Concat(original.Select(o => o.Reading)), r.Candidates, original)
                {
                    Leading = 1,
                    NotLearned = [.. r.Texts],
                });
        }
        return result;
    }

    /// <summary>
    /// 英日の区間分けの日本語の区間を変換エンジンで変換する。英字・記号の部分はそのままの文節にする。Space の変換もライブ変換も、区間ごとにこれを通す。
    /// </summary>
    internal static List<Clause> ConvertJapaneseSegment(CompositionTextState text, ConversionEnv env, string kana, string before, ConversionUse use)
    {
        // かなだけなら、そのままにする英字・記号が無いので、変換エンジンにそのまま渡す (KeptChars も作らない)
        if (!kana.AsSpan().ContainsAnyInRange('!', '~')) return ConvertWithEngine(text, env, kana, before, use);
        var keep = KeptChars(kana);
        if (keep.Any(k => k))
        {
            var result = new List<Clause>();
            var start = 0;
            for (var i = 1; i <= kana.Length; i++)
            {
                // 打った対になる記号は、1 つずつの文節にする (変換で記号の幅を選び直すとき、対の相手を同じ幅にする: Choose)
                if (i < kana.Length && keep[i] == keep[start] && !(keep[i] && (NotationRules.IsPairedSymbol(kana[i]) || NotationRules.IsPairedSymbol(kana[i - 1])))) continue;
                var run = kana[start..i];
                if (keep[start])
                {
                    // 記号の並びの頭の - は、かなの後ろでは ー と読む。記号の並びとして 1 つの文節にし、-> (ー>) の → を候補に出す (#3064)。
                    // 語の長音 (さーばー>) は、変換エンジンが ー だけの文節にしないので当たらない
                    if (NotationRules.IsTypedSymbol(run[0]) && !NotationRules.IsPairedSymbol(run[0]))
                    {
                        while (result is [.., { Reading: var mark }] && mark.All(c => c == 'ー'))
                        {
                            result.RemoveAt(result.Count - 1);
                            run = mark + run;
                        }
                    }
                    result.Add(KeptClause(text, env, run));
                }
                else result.AddRange(ConvertWithEngine(text, env, run, before + string.Concat(result.Select(c => c.First)), use, i < kana.Length ? kana[i] : null));
                start = i;
            }
            return result;
        }
        return ConvertWithEngine(text, env, kana, before, use);
    }

    /// <summary>
    /// 変換エンジンに渡さずにそのままの文節にする文字。ローマ字として読めずに残った英字 (こほぃc の c) と半角の記号 (... @) は、
    /// 変換エンジンに渡すと別の記号 (© ．．． ＠) にされるので、そのままの文節にする。数字は、記号・英字とつながっていればそのまま
    /// (3.0 の 3 を 1 文字だけ渡すと ❸ にされる)、それ以外は変換エンジンに渡す (2026ねん → 2026年)。
    /// 語の辞書の ASCII とかなが混ざる読み (みとうjr・iggそがいやく・み=ご) は変換の辞書にあるので、ASCII も変換エンジンに渡す。
    /// 語の辞書の記号の語の ASCII とかなが混ざる読み (→ の ー>) は変換の辞書に無いので、かなもそのままにして 1 つの文節にし、候補を語の辞書で引く (KeptClause)。
    /// かなだけを変換エンジンに渡すと、ー と > の 2 つの文節に分かれ、読み全体の語 (→) が出ない (#3064)。
    /// </summary>
    private static bool[] KeptChars(string kana)
    {
        var keep = new bool[kana.Length];
        var words = CommonReadings.InAsciiKana(kana);
        for (var i = 0; i < kana.Length; i++) keep[i] = kana[i] is >= '!' and <= '~' && !char.IsAsciiDigit(kana[i]) && !words[i];
        for (var i = 0; i < kana.Length; i++)
        {
            if (!char.IsAsciiDigit(kana[i])) continue;
            var end = i;
            while (end < kana.Length && char.IsAsciiDigit(kana[end])) end++;
            var touches = (i > 0 && keep[i - 1]) || (end < kana.Length && keep[end]);
            for (var k = i; k < end; k++) keep[k] = touches;
            i = end - 1;
        }
        return keep;
    }

    /// <summary>そのままにする英字・記号の文節。ユーザー辞書に英字のまま登録した読み (zh → ←) はここでも引く。</summary>
    private static Clause KeptClause(CompositionTextState text, ConversionEnv env, string run)
    {
        Clause kept = new Clause.Japanese(run, ClauseCandidates.Distinct([.. env.Sources.UserDictionary?.Lookup(run) ?? [], run, .. env.Sources.Candidates?.Lookup(run) ?? [], ToFullWidth(run)]));
        // 記号だけを打って変換したときは、覚えた候補 (? → ⁉)。英数字と一緒に打った記号は打ったまま (#519)
        return !TypedLetterOrDigit(text) && env.LearnedConversion(run, text) is { } learned ? ClauseCandidates.Prefer(kept, learned) : kept;
    }

    /// <summary>日本語のかなを変換エンジンで文節に区切って変換し、変換エンジンの答えを直す (<see cref="AnswerFixes.Fix{TContext}"/>)。</summary>
    private static List<Clause> ConvertWithEngine(CompositionTextState text, ConversionEnv env, string kana, string before, ConversionUse use, char? following = null)
    {
        var result = Engine(env, kana, before, use, following);
        IReadOnlyList<ConversionClause> parts = result ?? [.. SplitAtMarks(new ConversionClause(kana, kana))];
        // 1 打鍵ごとに通るので、文脈は関数を渡さずに直に読む (デリゲートと表示クラスを作らない)
        var fixedAnswers = AnswerFixes.Fix(parts, kana, new EngineAnswerContext(text, env, env.Context(), before));
        var clauses = new List<Clause>(fixedAnswers.Count);
        for (var i = 0; i < fixedAnswers.Count; i++)
        {
            var a = fixedAnswers[i];
            clauses.Add(new Clause.Japanese(a.Reading, a.Candidates is List<string> cands ? cands : [.. a.Candidates])
            {
                EngineAnswer = a.Engine,
                Zenzai = a.Zenzai,
                UserWord = a.UserWord,
                EngineCandidates = result is not null ? a.EngineCandidates : null,
            });
        }
        return clauses;
    }

    /// <summary>
    /// <see cref="ConvertWithEngine"/> が <see cref="AnswerFixes.Fix{TContext}"/> に渡す文脈。変換のたびに作るので、関数 (デリゲート) を持たず、
    /// 辞書・学習データは読むときに直に引く。
    /// </summary>
    internal readonly struct EngineAnswerContext : IAnswerContext
    {
        private readonly CompositionTextState _state;
        private readonly ConversionEnv _env;
        private readonly string _before;
        private readonly string _following;
        private readonly string _preceding;
        private readonly bool _typedLetterOrDigit;

        public EngineAnswerContext(CompositionTextState state, ConversionEnv env, TextContext context, string before)
        {
            _state = state;
            _env = env;
            _before = before;
            _following = context.FollowingText ?? "";
            _preceding = context.PrecedingText ?? "";
            _typedLetterOrDigit = TypedLetterOrDigit(state);
        }

        public string PrecedingText => _preceding;

        public string FollowingText => _following;

        public bool TypedLetterOrDigit => _typedLetterOrDigit;

        public string SurroundingText() => CueBefore(_env) + EnglishInComposition(_state, _env);

        public bool HasListedReading(string reading) => _env.Sources.Candidates?.Contains(reading) == true;

        // 規則・文脈学習が無ければ、どの読みにも当たらない (周辺の文字列を作らない)
        public bool HasContextRuleFor(string reading) => _env.Sources.ContextRules?.HasRulesFor(reading) == true;

        public bool HasContextualLearningOf(string reading) => _env.Sources.History?.HasContextualReading(reading) == true;

        public string? RuleFor(string reading, string surrounding, string candidate) => _env.Sources.ContextRules?.Choose(reading, surrounding, candidate);

        public string? LearnedFor(string reading) => _env.LearnedConversion(reading, _state);

        public string? ContextualLearnedFor(string reading, string beforeClauses, string? engineText) =>
            _env.ContextualLearnedConversion(reading, _before + beforeClauses, engineText);

        public IReadOnlyList<(string Text, double Score)>? ContextualRankedFor(string reading, string beforeClauses, string? engineText, string? afterClauses) =>
            _env.ContextualRankedConversions(reading, _before + beforeClauses, engineText, afterClauses);

        public bool HasLearnedBoundaries => _env.HasLearnedBoundaries;

        public IReadOnlyList<(string Reading, string Text)>? LearnedBoundariesFor(string reading) => _env.LearnedBoundaries(reading);
    }

    /// <summary>打ったものに英数字があるか (打った記号を戻すか決める <see cref="AnswerFixes"/>・<see cref="KeepTypedSymbols"/> が見る。ライブ変換の控えの key にも入れる)。</summary>
    internal static bool TypedLetterOrDigit(CompositionTextState text)
    {
        var keys = text.Keys;
        var limit = text.Caret ?? keys.Count;
        for (var i = 0; i < limit; i++) if (char.IsLetterOrDigit(keys[i].Raw)) return true;
        return false;
    }

    /// <summary>1 つの文節の最初の候補を決める所 (Reconvert・WholeClause) の最後に呼ぶ。打った記号を最初の候補に戻す (<see cref="AnswerFixes.KeepTypedSymbols"/>)。</summary>
    internal static Clause KeepTypedSymbols(CompositionTextState text, Clause clause, string reading)
    {
        if (!TypedLetterOrDigit(text)) return clause;
        var answer = new FixedAnswer(reading, clause.Engine ?? clause.First, clause.Built, clause.ZenzaiText);
        if (AnswerFixes.KeepTypedSymbols([answer], reading) is not [var kept] || ReferenceEquals(kept, answer)) return clause;
        return clause is Clause.Japanese japanese ? japanese with { Built = [.. kept.Candidates], Zenzai = kept.Zenzai } : clause with { Built = [.. kept.Candidates] };
    }

    /// <summary>
    /// 打った記号の文節 (対になる記号・句読点・全角にした記号) の最初の候補を、打っている間の表示と同じ形にする
    /// (英語を囲む記号の間の句読点と記号は、打った半角のまま: "google."・(Go!))。
    /// 形は文の並び全体で決まる (<see cref="NotationRules.Show"/>。"google" の " は半角、「きょう」の [ は「) ので、文節の並びの文字をつないで決める。
    /// chosen は、ユーザーが選び直した文節の文字 (選び直した記号の形に、対の相手を合わせる)。
    /// </summary>
    internal static List<Clause> WithSymbolWidths(CompositionTextState text, ConversionEnv env, IReadOnlyList<Clause> clauses, Func<Clause, string?>? chosen = null)
    {
        var state = TypedText.Of(text, env);
        bool Decides(Clause c) => chosen?.Invoke(c) is null && c is Clause.Japanese && (IsPairedSymbol(c) || IsTypedSymbols(c, state.Symbols));
        var decides = false;
        for (var i = 0; i < clauses.Count; i++) if (Decides(clauses[i])) { decides = true; break; }
        if (!decides) return [.. clauses];
        var parts = new List<ComposedText>(clauses.Count);
        var length = 0;
        for (var i = 0; i < clauses.Count; i++)
        {
            var part = !Decides(clauses[i]) ? ClauseText.Candidate(clauses[i], chosen?.Invoke(clauses[i]) ?? clauses[i].First) : ComposedText.Reading(clauses[i].Reading);
            parts.Add(part);
            length += part.Length;
        }
        var shown = NotationRules.Show(ComposedText.Concat(parts), state.Raw, state.Symbols, state.OpenQuotes).Text;
        // 文節ごとに切り分けるので、表記の規則は文字の数を変えない
        if (shown.Length != length) throw new InvalidOperationException($"記号の形を決めたら文字の数が変わった: {string.Concat(parts.Select(p => p.Text))} → {shown}");
        var result = new List<Clause>();
        var offset = 0;
        for (var i = 0; i < clauses.Count; i++)
        {
            var part = shown.Substring(offset, parts[i].Length);
            offset += parts[i].Length;
            result.Add(Decides(clauses[i]) && part != clauses[i].First ? ClauseCandidates.Prefer(clauses[i], part) : clauses[i]);
        }
        return result;
    }

    /// <summary>
    /// 句読点か打った記号だけの文節で、最初の候補の文字がどれも、打った文字のままか打っている間の表示と同じ形 (句読点は , . にした形も) のもの。
    /// 記号とかなが混ざる読みの文節 (ー>: <see cref="ConvertJapaneseSegment"/>) も、かなが読みのままなら含める。
    /// 変換エンジン・学習で選んだ別の記号は変えない。
    /// </summary>
    private static bool IsTypedSymbols(Clause clause, SymbolStyle symbols)
    {
        var reading = clause.Reading;
        var first = clause.First;
        if (reading.Length == 0 || first.Length != reading.Length) return false;
        var hasOther = false;
        var hasTyped = false;
        for (var i = 0; i < reading.Length; i++)
        {
            var (kana, shown) = (reading[i], first[i]);
            if (ComposedText.IsMark(kana))
            {
                if (shown != kana && shown != (kana == '、' ? ',' : '.')) return false;
                continue;
            }
            if (NotationRules.IsTypedSymbol(kana))
            {
                if (shown != kana && shown != NotationRules.Symbol(kana, symbols, closing: false) && shown != NotationRules.Symbol(kana, symbols, closing: true)) return false;
                hasTyped = true;
                continue;
            }
            // かなが読みのまま (記号とかなが混ざる読み) なら、記号の文節として扱う
            if (shown != kana) return false;
            hasOther = true;
        }
        return !hasOther || hasTyped;
    }

    /// <summary>
    /// 変換エンジンで文節に区切って変換する。use は頼む用途。打っている間に見せる答え (env.LiveQuery) なら、その問い合わせを通す。
    /// そうでなければ env.WaitsForAnswers に従う。
    /// </summary>
    private static List<ConversionClause>? Engine(ConversionEnv env, string kana, string? before, ConversionUse use, char? following = null)
    {
        // 読みのすぐ後ろに打った ! ? は、変換エンジンに全角で付けて渡し、答えから外す。変換エンジンは文の終わりの ？ ！ で区切りを変える
        // (ちがくない だけでは 土地学内、ちがくない？ なら 違くない？)。答えの最後が付けた記号で終わらなければ、付けずに変換し直す。
        // Mozc は付けた記号の読みと答えを半角 (?) で返す
        if (following is '!' or '?' && (char)(following + 0xFEE0) is var mark && Engine(env, kana + mark, before, use) is [.. var init, var last] &&
            last.Reading is [.., var typed] && (typed == mark || typed == following) && last.Text is [.., var end] && (end == mark || end == following))
        {
            return last.Reading.Length == 1 ? init : [.. init, last with
            {
                Reading = last.Reading[..^1], Text = last.Text[..^1],
                Candidates = last.Candidates?.Where(c => c.EndsWith(mark) || c.EndsWith(following.Value)).Select(c => c[..^1]).ToList(),
            }];
        }
        var result = env.LiveQuery is { } live ? live.Convert(kana, before, use) : env.Conversion.Convert(kana, before, use, env.WaitsForAnswers);
        if (result is null) return null;
        // 分ける文節が無ければそのまま並べる (Mozc は自分で分けるので、分けるのは読み全体で 1 つの文節の Zenzai の答えなど)
        for (var i = 0; i < result.Count; i++)
            if (NeedsSplit(result[i])) return [.. result.SelectMany(SplitAtMarks)];
        return [.. result];
    }

    /// <summary><see cref="SplitAtMarks"/> が文節を分ける可能性があるか (打った句読点 、。 を含み、ユーザー辞書の語でない)。</summary>
    private static bool NeedsSplit(ConversionClause clause) => !clause.UserWord && clause.Reading.IndexOfAny('、', '。') >= 0;

    /// <summary>
    /// 変換エンジンの文節を、打った句読点 (読みの 、。) だけの文節とほかの文節に分ける。Mozc は自分で分けるので、分けるのは読み全体で 1 つの文節の Zenzai の答えなど。
    /// 読みと文字の句読点が合わない文節・ユーザー辞書の語 (読みに 、。 を入れて登録した語) は分けない。
    /// </summary>
    internal static IEnumerable<ConversionClause> SplitAtMarks(ConversionClause clause)
    {
        if (!NeedsSplit(clause)) return [clause];
        var (readings, texts) = (Runs(clause.Reading), Runs(clause.Text));
        return readings.Count > 1 && readings.Where(Marks).SequenceEqual(texts.Where(Marks)) && readings.Select(Marks).SequenceEqual(texts.Select(Marks))
            ? readings.Zip(texts, (reading, text) => clause with { Reading = reading, Text = text, Candidates = null })
            : [clause];

        static List<string> Runs(string text) => [.. System.Text.RegularExpressions.Regex.Matches(text, "[、。]+|[^、。]+").Select(m => m.Value)];
        static bool Marks(string run) => ComposedText.IsMark(run[0]);
    }

    /// <summary>読み全体を変換した文字列と、Zenzai の答え (すべての文節が Zenzai の答えのとき。そうでなければ null)。変換できなければかなのまま。</summary>
    internal static (string Text, string? Zenzai) ConvertWithAttribution(ConversionEnv env, string kana, string? before, ConversionUse use)
    {
        var clauses = Engine(env, kana, before, use);
        var text = NormalizeHalfWidth(clauses is { Count: > 0 } ? string.Concat(clauses.Select(c => c.Text)) : kana, kana);
        return (text, clauses is { Count: > 0 } && clauses.All(c => c.Zenzai) ? text : null);
    }

    /// <summary>読み全体を変換した文字列。変換できなければかなのまま。</summary>
    internal static string Convert(ConversionEnv env, string kana, string? before, ConversionUse use) => ConvertWithAttribution(env, kana, before, use).Text;

    /// <summary>
    /// 文の中での変換結果がある文節の候補に足す「その読みだけの変換」(前の文脈なし)。
    /// 最初の候補は文の中での変換結果なので変わらない。
    /// </summary>
    internal static string Standalone(ConversionEnv env, string kana) => Convert(env, kana, null, ConversionUse.Standalone);

    /// <summary>
    /// 同じ変換ボックスの英字の区間 (ph|しけんし の ph)。日本語の区間は区間ごとに変換するので、文脈の手がかりに足す (issue #1276)。
    /// 続いた英字の区間 (gra|ph) は 1 語のままにし、日本語の区間を空白にする (英字の手がかりは英単語の境界で当てるため)。
    /// </summary>
    internal static string EnglishInComposition(CompositionTextState text, ConversionEnv env)
    {
        // 日本語の区間の読みを確定するときの形にしても、英字かと打った文字は変わらない (<see cref="TextComposer.ConversionReadings"/>) ので、
        // 文節を作らずに区間分けだけを読む (打つたびに呼ぶ)
        var segments = TypedText.Of(text, env).Segments();
        var builder = new StringBuilder(segments.Count);
        for (var i = 0; i < segments.Count; i++) builder.Append(segments[i].IsEnglish ? segments[i].Raw : " ");
        return builder.ToString();
    }

    /// <summary>
    /// 変換ボックスの日本語の区間を変換するときの、キャレットの前の文字列: 入力欄のキャレットの前に、変換ボックスの中でその区間より前に出ている文字
    /// (英語の区間は英字のまま) を足したもの (github + にpushした の に は、github の後ろとして変換する)。
    /// </summary>
    internal static string SegmentBefore(ConversionEnv env, string inComposition) => (env.Context().PrecedingText ?? "") + inComposition;

    /// <summary>
    /// 文脈の手がかり (ContextRules) を探すキャレットの前: 近くの 20 文字だけ。手がかりは同じ話題の近くの語 (気温 → 暑い) で、
    /// 入力欄の前のほうにある語まで見ると、別の話題の語でも当たる。
    /// </summary>
    internal static string CueBefore(ConversionEnv env) => env.Context().PrecedingText is { } before ? before[^Math.Min(20, before.Length)..] : "";
}
