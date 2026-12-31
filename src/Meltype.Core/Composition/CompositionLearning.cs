// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.RegularExpressions;
using Meltype.Detection;
using Meltype.Conversion;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using Meltype.Libraries.Lexicon;

namespace Meltype.Composition;

/// <summary>
/// 確定した入力を学習する (変換履歴・言語の学習・英訳の記録・予測変換の語句)。
/// 設定 Settings.LearningEnabled と入力欄が学習を求めないかは、呼ぶ側 (<see cref="CompositionCommit"/>) が見る。
/// 学習しない候補は <see cref="Learnable"/> の 1 か所で決める。
/// </summary>
/// <param name="recordText">覚えた語をログに出すか (設定「ログに入力した文字を残す」)。</param>
internal sealed partial class CompositionLearning(CompositionServices services, bool recordText, ProperNouns? properNouns = null, Func<string, int?>? surfaceCost = null)
{
    /// <summary>計算の言葉 (かける・わる …) の文節の読み。前後に数字が付いていてもよい (変換エンジンが 3かける を 1 つの文節にする)。</summary>
    [GeneratedRegex("^[0-9０-９]*(?:かける|わる|たす|ひく|ぷらす|まいなす|いこーる)[0-9０-９]*$")]
    private static partial Regex MathOperator();

    /// <summary>確定したこの文節を学習するか。ユーティリティ変換の候補・日時や版から作る語・計算の言葉の記号は学習しない。</summary>
    public static bool Learnable(ChosenClause clause) =>
        !clause.NotLearned.Contains(clause.Text) && !StaleWords.IsStale(clause.Reading, clause.Text) && !IsOperatorChoice(clause);

    /// <summary>計算の言葉の文節で、変換エンジンの記号の候補 (3かける4 → 3×4) を選んだか。学習しない (覚えると 電話をかける まで × になる)。</summary>
    private static bool IsOperatorChoice(ChosenClause clause) =>
        MathOperator().IsMatch(clause.Reading) && clause.Text.IndexOfAny(['×', '÷', '+', '＋', '-', '－', '=', '＝']) >= 0;

    /// <summary>確定した文節を学習する (次に同じ読みを変換したとき最初の候補にする)。</summary>
    public void Learn(IReadOnlyList<ChosenClause> clauses, string precedingText = "", string followingText = "", IReadOnlyList<string>? initialReadings = null)
    {
        LearnLanguages(clauses);
        LearnProperNounCase(clauses);
        LearnTranslationsAndFormats(clauses);
        LearnConversions(clauses, precedingText, followingText);
        LearnBoundaries(clauses, initialReadings);
    }

    private void LearnLanguages(IReadOnlyList<ChosenClause> clauses)
    {
        // 変換の候補から打ったままの英字 (api) を選んで確定したら、その語は次から英字にする (F10 と同じ)。
        foreach (var clause in clauses.Where(c => !c.IsEnglish && c.Changed && c.Raw is { } raw && c.Text == raw && Learnable(c)))
        {
            services.Languages?.Remember(clause.Raw!, english: true, recordText: recordText);
        }
        // 英語と判定した語で日本語の候補 (go → 語) を選んだら、その語は次から日本語にする (F6 と同じ)。
        foreach (var clause in clauses.Where(c => c.IsEnglish && TextChars.IsJapaneseText(c.Text) && c.Reading.All(char.IsAsciiLetter) && Learnable(c)))
        {
            services.Languages?.Remember(clause.Reading, english: false, recordText: recordText);
        }
    }

    /// <summary>自動で大文字にする固有名詞 (iPhone) で打ったままの小文字 (iphone) を選んだら、次から小文字のままにする。大文字の形を選び直したら忘れる。</summary>
    private void LearnProperNounCase(IReadOnlyList<ChosenClause> clauses)
    {
        foreach (var clause in clauses.Where(c => c.Changed))
        {
            if (AutoRecased(clause.Reading) is not { } auto) continue;
            if (clause.Text == clause.Reading) services.History?.Remember(clause.Reading, clause.Text);
            else if (clause.Text == auto) services.History?.Forget(clause.Reading);
        }
    }

    /// <summary>学習を見ずに、<see cref="ProperNounCase"/> が raw を直す形。直さないなら null。</summary>
    private string? AutoRecased(string raw) => properNouns is { } nouns ? ProperNounCase.Recase(raw, new TypedEnglishContext(word => nouns.Canonical(word), word => DictionarySource.CommonEnglishWords.Contains(word))) : null;

    private void LearnTranslationsAndFormats(IReadOnlyList<ChosenClause> clauses)
    {
        // 英訳を選んだら、英訳の記録に (普通の変換の学習より弱く効く)。
        foreach (var clause in clauses.Where(c => c.Translations.Contains(c.Text)))
        {
            services.TranslationHistory?.Remember(clause.Reading, clause.Text);
        }
        foreach (var clause in clauses)
        {
            // 1 つの文字を複数の書式が出すときは、どの書式を選んだか区別できないので、すべての書式を覚える
            if (clause.UtilityRankingKeys.FirstOrDefault(k => k.Text == clause.Text).Formats is not { } keys) continue;
            foreach (var format in keys) services.UtilityFormats?.Remember(format.Id, format.Format);
        }
    }

    private void LearnConversions(IReadOnlyList<ChosenClause> clauses, string precedingText, string followingText)
    {
        if (services.History is not { } history) return;
        var input = string.Concat(clauses.Select(c => c.Reading));
        var before = new System.Text.StringBuilder(precedingText);
        for (var i = 0; i < clauses.Count; i++)
        {
            var clause = clauses[i];
            if (!clause.IsEnglish && ConversionHistory.IsLearnableReading(clause.Reading)
                && !(clause.Text == clause.Raw && clause.Raw != clause.Reading)
                && !ConversionHistory.IsPartOfWord(clause.Reading, input)
                && !clause.Translations.Contains(clause.Text) && Learnable(clause))
            {
                var after = string.Concat(clauses.Skip(i + 1).Select(c => c.Text)) + followingText;
                history.Remember(clause.Reading, clause.Text, before.ToString(), clause.Changed, after, surfaceCost);
            }
            before.Append(clause.Text);
        }
    }

    /// <summary>
    /// Shift+←→ で文節の区切りを直して確定した連続文節を学習する。元の区切りと共有する外側の境目のうち、
    /// 内側の境目が変わった最小範囲だけを記録する。
    /// </summary>
    private void LearnBoundaries(IReadOnlyList<ChosenClause> clauses, IReadOnlyList<string>? initialReadings)
    {
        if (services.History is not { } history || clauses.Count == 0) return;
        UpdateBoundaryTexts(history, clauses);
        if (initialReadings is not { Count: > 0 }) return;
        var initBoundaries = new HashSet<int> { 0 };
        var initPos = 0;
        foreach (var r in initialReadings)
        {
            initPos += r.Length;
            initBoundaries.Add(initPos);
        }
        var finalEnds = new int[clauses.Count];
        var pos = 0;
        for (var i = 0; i < clauses.Count; i++)
        {
            pos += clauses[i].IsEnglish ? (clauses[i].Clause.Kana ?? clauses[i].Reading).Length : clauses[i].Reading.Length;
            finalEnds[i] = pos;
        }
        var spanStartIdx = 0;
        var spanStartPos = 0;
        for (var i = 0; i < clauses.Count; i++)
        {
            var endPos = finalEnds[i];
            if (!initBoundaries.Contains(endPos)) continue;
            var initInner = initBoundaries.Where(b => b > spanStartPos && b < endPos).OrderBy(b => b);
            var finalInner = Enumerable.Range(spanStartIdx, i - spanStartIdx).Select(k => finalEnds[k]);
            if (!initInner.SequenceEqual(finalInner))
            {
                var span = clauses.Skip(spanStartIdx).Take(i - spanStartIdx + 1).ToList();
                if (span.All(LearnableInBoundary)) history.RememberBoundary([.. span.Select(c => (c.Reading, c.Text))]);
            }
            spanStartIdx = i + 1;
            spanStartPos = endPos;
        }
    }

    /// <summary>
    /// 学習した区切りの文節で、区切りを動かさずに候補だけを選び直したら、覚えた表記も選んだものにする。
    /// 学習した区切りは表記も一緒に出すので、直さないと、選び直しが次の変換に効かない。
    /// </summary>
    private static void UpdateBoundaryTexts(ConversionHistory history, IReadOnlyList<ChosenClause> clauses)
    {
        if (history.Boundaries.Count == 0) return;
        for (var start = 0; start < clauses.Count; start++)
        {
            var reading = "";
            for (var end = start; end < clauses.Count && end - start < ClauseBoundaryLearning.MaxClausesPerEntry; end++)
            {
                if (!LearnableInBoundary(clauses[end])) break;
                reading += clauses[end].Reading;
                if (reading.Length > ClauseBoundaryLearning.MaxReadingLength) break;
                var span = clauses.Skip(start).Take(end - start + 1).Select(c => (c.Reading, c.Text)).ToList();
                if (history.GetBoundary(reading) is { } learned && learned.Select(c => c.Reading).SequenceEqual(span.Select(c => c.Reading))
                    && clauses.Skip(start).Take(span.Count).Any(c => c.Changed) && !learned.SequenceEqual(span))
                    history.RememberBoundary(span);
            }
        }
    }

    /// <summary>区切りと一緒に表記を覚えてよい文節か。</summary>
    private static bool LearnableInBoundary(ChosenClause clause) =>
        !clause.IsEnglish && !(clause.Text == clause.Raw && clause.Raw != clause.Reading) && !clause.Translations.Contains(clause.Text) && Learnable(clause);

    /// <summary>入力全体をかなにして確定した文節の読みを、そのかなの形で覚える (候補からかなを選んで確定したのと同じ)。</summary>
    public void LearnKana(string reading, string kana)
    {
        if (ConversionHistory.IsLearnableReading(reading)) services.History?.Remember(reading, kana);
    }

    /// <summary>
    /// ユーザーが自分で英字 / かなに直して確定した語を覚える (api と打って F10 で英字にした → 次から api は英字)。
    /// 自動の判定と違う方を選んだときだけ。1 語の英字だけを対象にする。automatic は自動の判定の区間。
    /// </summary>
    public void LearnLanguage(TypedText text, IReadOnlyList<CompositionSegment> automatic)
    {
        var raw = text.Raw;
        if (raw.Length < 2 || !raw.All(char.IsAsciiLetter)) return;
        if (text.Mode == DisplayMode.HalfWidthAlphanumeric && text.Case == LetterCase.AsTyped && AutoRecased(raw) is not null)
            services.History?.Remember(raw, raw);
        if (services.Languages is not { } memory) return;
        switch (text.Mode)
        {
            case DisplayMode.HalfWidthAlphanumeric or DisplayMode.FullWidthAlphanumeric when !automatic.All(s => s.IsEnglish):
                memory.Remember(raw, english: true, explicitChoice: true, recordText: recordText);
                break;
            case var mode when mode.IsKana() && automatic.Any(s => s.IsEnglish):
                memory.Remember(raw, english: false, explicitChoice: true, recordText: recordText);
                break;
            case DisplayMode.Auto when text.SuggestionAccepted && automatic.All(s => s.IsEnglish):
                // 自動判定を使わないときに、Tab で提案どおり英字にした。
                memory.Remember(raw, english: true, explicitChoice: true, recordText: recordText);
                break;
        }
    }

    /// <summary>漢字を含む日本語の語句を確定したら、予測変換のために読みと一緒に覚える (英字だけ・かなのままは覚えない)。</summary>
    public void RememberPhrase(string reading, string text)
    {
        if (services.Predictor?.Phrases is not { } phrases) return;
        if (!text.Any(KanaChars.IsKanji) || reading.Length < 3 || reading.Any(char.IsAsciiLetter)) return;
        phrases.Remember(reading, text);
    }

    /// <summary>予測変換の候補を確定したら、覚え直して次からより前に出す。</summary>
    public void RememberPrediction(string reading, string text)
    {
        services.Predictor?.Phrases?.Remember(reading, text);
    }
}

/// <summary>
/// 確定して学習すること。出来事の処理の中では学習せずに出来事の出力 (<see cref="EventOutput.Learned"/>) に積み、応答を作った後に
/// <see cref="CompositionOutput.Result"/> がまとめて学習する。同じ出来事の中では、学習した結果を読まない
/// (Shift+Enter で選んだ文節まで確定した後の残りの文節も、学習する前の答えで見せる)。
/// </summary>
internal abstract record LearningEffect
{
    private LearningEffect() { }

    public abstract void Apply(CompositionLearning learning);

    /// <summary>確定した文節 (<see cref="CompositionLearning.Learn"/>)。</summary>
    public sealed record Clauses(IReadOnlyList<ChosenClause> Chosen, string PrecedingText = "", string FollowingText = "", IReadOnlyList<string>? InitialReadings = null) : LearningEffect
    {
        public override void Apply(CompositionLearning learning) => learning.Learn(Chosen, PrecedingText, FollowingText, InitialReadings);
    }

    /// <summary>入力全体をかなの形にして確定した読み (<see cref="CompositionLearning.LearnKana"/>)。</summary>
    public sealed record Kana(string Reading, string Text) : LearningEffect
    {
        public override void Apply(CompositionLearning learning) => learning.LearnKana(Reading, Text);
    }

    /// <summary>変換せずに確定した入力の英語 / 日本語 (<see cref="CompositionLearning.LearnLanguage"/>)。</summary>
    public sealed record Language(TypedText Text, IReadOnlyList<CompositionSegment> Automatic) : LearningEffect
    {
        public override void Apply(CompositionLearning learning) => learning.LearnLanguage(Text, Automatic);
    }

    /// <summary>予測変換のための語句 (<see cref="CompositionLearning.RememberPhrase"/>)。</summary>
    public sealed record Phrase(string Reading, string Text) : LearningEffect
    {
        public override void Apply(CompositionLearning learning) => learning.RememberPhrase(Reading, Text);
    }

    /// <summary>確定した予測変換の候補 (<see cref="CompositionLearning.RememberPrediction"/>)。</summary>
    public sealed record Prediction(string Reading, string Text) : LearningEffect
    {
        public override void Apply(CompositionLearning learning) => learning.RememberPrediction(Reading, Text);
    }
}
