// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.MozcZenzaiEngine;

/// <summary>
/// Mozc (Google 日本語入力のオープンソース版、BSD-3-Clause) の変換エンジン。<see cref="IMozcEngine"/> に 1 つずつ変換を頼む。
/// Mozc が無い・起動できない・応答しないときは null を返す (呼び出し側はかなのまま見せる)。
/// </summary>
public sealed class MozcConverter : IConversionEngine, IDisposable
{
    private readonly IMozcEngine _engine;
    // Mozc とのやり取りの順番を守る。応答を待つ間も持つ
    private readonly object _gate = new();
    private volatile int _failures;
    private readonly TimeProvider _time;
    // 諦めた時刻 (_time.GetTimestamp)
    private long _gaveUpAt;
    // 一時的に答えない (重い・ウイルス対策ソフトが調べている) だけで、再起動までかなのままにしない (issue #2269)。
    // 変換は Mozc が頼りなので、Zenzai (ZenzaiHolder.RetryAfter の 5 分) より早く試し直す。試して失敗したら、また同じだけ待つ
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    // 送りたいユーザー辞書の語と、それを受け取った Mozc の起動の回数 (受け取っていなければ -1)。_gate の中で読み書きする
    private IReadOnlyList<(string Reading, string Word, string Pos)>? _dictionary;
    private int _dictionaryLaunch = -1;

    // 性能の計測用の回数と時間 (--perf)。ロックの中で数えるだけなので、ふだんの入力は遅くならない
    private long _requests;
    private long _helperCalls;
    private long _helperTicks;
    // ユーザー辞書を Mozc に渡した回数 (Generation)
    private int _dictionaryChanges;

    // 終了した。終了のあとで裏の処理 (変換・WarmUp) が動いても、Mozc を起動し直さない
    private volatile bool _disposed;

    // 文節 (読み, 表記) が変換エンジンの補正の語句か (Meltype.Core の Dictionary.EngineFixes)
    private readonly Func<string, string, bool> _isEngineFix;

    /// <param name="engine">Mozc。この MozcConverter が Dispose する。</param>
    /// <param name="isEngineFix">
    /// 文節 (読み, 表記) が、Mozc のデータに入れた変換エンジンの補正の語句か。Mozc はデータの語に印を付けないので、ユーザー辞書の語と同じく扱うために見分ける
    /// (<see cref="ConversionClause.UserWord"/>)。
    /// </param>
    public MozcConverter(IMozcEngine engine, Func<string, string, bool> isEngineFix, TimeProvider? time = null)
    {
        _engine = engine;
        _isEngineFix = isEngineFix;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Mozc があるか (起動できるかは使ってみるまで分からない)。</summary>
    public bool IsInstalled => _engine.IsInstalled;

    /// <summary>使えるか。何度も失敗したら、しばらく諦める。</summary>
    public bool IsAvailable => IsInstalled && (_failures < 3 || _time.GetElapsedTime(Interlocked.Read(ref _gaveUpAt)) >= RetryAfter);

    /// <summary>
    /// 文節に区切った変換と、文節ごとの候補。Mozc は文の変換も辞書を引くだけなので、<see cref="IConversionEngine.LookupAsync"/> と同じ答え。
    /// Mozc の応答 (起動していなければ起動) を待つ。
    /// 前の文脈 (before) は Mozc に渡さない (Mozc の文脈はいつも空)。Mozc は前の文字列のうち最後の英数字の語しか文脈にせず、
    /// それも後ろのかなを付属語にしない (python + なら → 奈良) ので、英数字の語は読みに入れて頼む (Meltype.Core の EngineClauses.EngineRequest)。
    /// </summary>
    public IReadOnlyList<ConversionClause>? Convert(string hiragana, string? before) => Segments(hiragana)?.Select(s => s.Clause with { Candidates = s.Candidates }).ToList();

    /// <summary>Mozc だけで変換する (DevTools・テスト)。Mozc の要求は取り消せないので cancel は見ない。答えるまでの上限は無い (アプリでは HybridConverter が待つ上限を決める)。</summary>
    public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) =>
        Task.Run(() => Convert(hiragana, before), CancellationToken.None);

    public int Generation => _dictionaryChanges * 2 + (IsAvailable ? 1 : 0);

    /// <summary>Mozc が文全体の候補を返せるか (<see cref="IMozcEngine.HasSentences"/>)。</summary>
    public bool HasSentences => _engine.HasSentences;

    /// <summary>
    /// 読み全体を変換した文の候補 (よい順。文ごとに文節の読みと文字)。前の文脈は使わない (<see cref="Convert"/> と同じく、Mozc の文脈はいつも空)。
    /// 答えない・候補が無ければ null。Mozc の応答 (起動していなければ起動) を待つ。
    /// </summary>
    public IReadOnlyList<IReadOnlyList<ConversionClause>>? Sentences(string hiragana, int max)
    {
        if (string.IsNullOrEmpty(hiragana) || !HasSentences || !IsAvailable) return null;
        lock (_gate)
        {
            if (_disposed) return null;
            if (Ask(engine => engine.Sentences(hiragana, max)) is not { } answer) return null;
            List<IReadOnlyList<ConversionClause>> sentences = [.. answer.Where(s => s.Count > 0 && s.All(c => c.Reading.Length > 0 && c.Text.Length > 0))
                .Select(s => (IReadOnlyList<ConversionClause>)[.. s.Select(c => new ConversionClause(c.Reading, c.Text))])];
            return sentences.Count > 0 ? sentences : null;
        }
    }

    /// <summary><see cref="Sentences"/> を Mozc だけで頼む (DevTools・テスト)。<see cref="ConvertAsync"/> と同じく cancel は見ず、上限も無い。</summary>
    public Task<IReadOnlyList<IReadOnlyList<ConversionClause>>?> SentencesAsync(string hiragana, int max, CancellationToken cancel) =>
        Task.Run(() => Sentences(hiragana, max), CancellationToken.None);

    /// <summary><see cref="Convert"/> と同じ文節と、文節ごとの候補を組にしたもの。</summary>
    internal IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)>? Segments(string hiragana) => WithCandidates(Request(hiragana));

    /// <summary>
    /// text を、文節ごとに候補を 1 つずつ選んでつなげて作れるなら、文節の区切りはそのままで、選んだ候補を文字列にした文節の並び。
    /// 作れなければ null。候補は順位の高い方から試す (同じ text を作れる選び方が複数あるとき、変換エンジンの順位に近い方)。
    /// 変換エンジンは読みの中の半角の英数字を全角にした候補も返す (15にち → １５日) ので、文節の読みに半角の英数字があれば、
    /// 候補と text のその部分を半角にそろえてから比べる (TextChars.NormalizeHalfWidth と同じ。返す文字列も半角)。
    /// </summary>
    internal static IReadOnlyList<ConversionClause>? Align(IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> clauses, string text)
    {
        var lists = clauses.Select(Choices).ToList();
        var chosen = new string[clauses.Count];
        var dead = new HashSet<(int Clause, int Position)>();
        return Fill(0, 0) ? clauses.Select((c, i) => new ConversionClause(c.Clause.Reading, chosen[i]) { Candidates = c.Candidates }).ToList() : null;

        // clause 番目から後ろの文節で、text の position 文字目から後ろを作れるか (作れなかった組は覚えて、もう試さない)
        bool Fill(int clause, int position)
        {
            if (clause == clauses.Count) return position == text.Length;
            if (dead.Contains((clause, position))) return false;
            foreach (var candidate in lists[clause])
            {
                if (!Matches(text, position, candidate, clauses[clause].Clause.Reading)) continue;
                if (!Fill(clause + 1, position + candidate.Length)) continue;
                chosen[clause] = candidate;
                return true;
            }
            dead.Add((clause, position));
            return false;
        }
    }

    /// <summary>文節で選べる文字列 (<see cref="Align"/> が text と比べる形)。</summary>
    private static List<string> Choices((ConversionClause Clause, IReadOnlyList<string> Candidates) c) =>
        (c.Candidates.Contains(c.Clause.Text) ? c.Candidates : [c.Clause.Text, .. c.Candidates])
            .Select(candidate => TextChars.NormalizeHalfWidth(candidate, c.Clause.Reading)).ToList();

    /// <summary>text の position 文字目から candidate が続くか (<see cref="Align"/> の比べ方)。</summary>
    private static bool Matches(string text, int position, string candidate, string reading) =>
        candidate.Length > 0 && position + candidate.Length <= text.Length && (reading.Any(char.IsAsciiLetterOrDigit)
            ? TextChars.NormalizeHalfWidth(text.Substring(position, candidate.Length), reading) == candidate
            : text.AsSpan(position, candidate.Length).SequenceEqual(candidate));

    // BuildNow が文節の幅を Mozc の幅から変える文字数の上限と、幅を変える文節の数の上限。
    // 幅を 1 つ試すたびに Mozc に 1 回 (その幅の読みの変換) 頼み、幅が決まったら残りの読みの変換をもう 1 回頼む
    private const int MaxWidthChange = 3, MaxResizedClauses = 3;

    /// <summary>
    /// answer を、Mozc の文節ごとの候補を 1 つずつ選んでつなげて作れるなら、その文節の並び (候補つき。前の文脈なし)。
    /// 作れない・途中の変換 (幅を変えた部分の変換) に Mozc が答えなければ null。segments は読み全体を Mozc が変換した文節 (<see cref="Segments"/>)。
    /// 文節の区切りは、作れる所までは Mozc の区切りのまま使う。answer の続きを候補に持たない文節に当たったら、その文節の読みを Mozc の幅の近くで切った部分だけを
    /// Mozc に変換させて、answer の続きを作れる幅を探す。幅が決まったら、残りの読みを Mozc に変換させて続ける (残りの区切りは Mozc が決める)。
    /// Mozc の区切りと答えの区切りが違う (ひるどきに を 昼時に と 昼|どきに) ときも、Mozc の候補にある語だけで作る。
    /// Mozc が答えるまで待つので、入力スレッドでは呼ばない。
    /// </summary>
    internal IReadOnlyList<ConversionClause>? BuildNow(string hiragana, string answer, IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> segments)
    {
        var built = new List<ConversionClause>();
        var offset = 0;
        var position = 0;
        var resized = 0;
        // 読みの offset 文字目から後ろを Mozc が変換した文節のうち、まだ使っていないもの
        IEnumerable<(ConversionClause Clause, IReadOnlyList<string> Candidates)>? rest = segments;
        while (true)
        {
            if (offset == hiragana.Length) return position == answer.Length ? built : null;
            if (rest is null)
            {
                if (Request(hiragana[offset..]) is not { } restSegments) return null;
                rest = WithCandidates(restSegments) ?? [];
            }
            if (rest.ToList() is not [var first, ..] clauses) return null;
            if (Align(clauses, answer[position..]) is { } aligned) return [.. built, .. aligned];
            IReadOnlyList<ConversionClause>? next = Longest([first]) is { } same ? same : null;
            if (next is not null) rest = clauses.Skip(1);
            else
            {
                // 答えの続きを候補に持たない文節は、読みを切る幅を変えて、その部分だけを変換させて探す
                if (++resized > MaxResizedClauses) return null;
                foreach (var width in Trials(first.Clause.Reading.Length, hiragana.Length - offset))
                {
                    if (Request(hiragana.Substring(offset, width)) is not { } partSegments) return null;
                    if (WithCandidates(partSegments) is { } part && Longest(part) is { } found)
                    {
                        next = found;
                        break;
                    }
                }
                if (next is null) return null;
                rest = null;
            }
            built.AddRange(next);
            offset += next.Sum(c => c.Reading.Length);
            position += next.Sum(c => c.Text.Length);
        }

        // 文節の並び (読みの一部を変換したもの) で作れる、answer の続きのうちいちばん長いもの
        IReadOnlyList<ConversionClause>? Longest(IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> part)
        {
            for (var length = answer.Length - position; length > 0; length--)
                if (Align(part, answer.Substring(position, length)) is { } aligned) return aligned;
            return null;
        }

        // 試す幅: Mozc の幅に近い順 (同じ近さなら短い方から)。1 文字から残りの読みの長さまで
        static IEnumerable<int> Trials(int width, int remaining)
        {
            for (var distance = 1; distance <= MaxWidthChange; distance++)
                foreach (var candidate in new[] { width - distance, width + distance })
                    if (candidate >= 1 && candidate <= remaining) yield return candidate;
        }
    }

    private List<(ConversionClause Clause, IReadOnlyList<string> Candidates)>? WithCandidates(List<(string Reading, IReadOnlyList<string> Candidates, bool UserWord)>? segments) =>
        segments is { Count: > 0 }
            ? segments.Select(s =>
            {
                var text = (s.Candidates.Count > 0 ? s.Candidates[0] : null) ?? s.Reading;
                return (new ConversionClause(s.Reading, text) { UserWord = s.UserWord || _isEngineFix(s.Reading, text) }, s.Candidates);
            }).ToList()
            : null;

    /// <summary>
    /// Mozc のユーザー辞書を、words の語 (読み・語・品詞名) で入れ替える。入れ替えて変換に使えるようになったら true。
    /// 受け取っていない Mozc (送るのに失敗した・起動し直した) には、次の要求の前に送る。
    /// Mozc の応答を待つので、入力スレッドでは呼ばない。
    /// </summary>
    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _dictionary = words;
            _dictionaryLaunch = -1;
            // 前の語での答えを控えから使わない (送るのに失敗しても、次の変換で送り直す)
            _dictionaryChanges++;
            if (!IsAvailable) return false;
            if (_engine.Start()) return DeliverDictionary();
            Fail();
            return false;
        }
    }

    // _dictionary を、まだ受け取っていない動いている Mozc に送る (_gate の中で呼ぶ)。受け取ったら true
    private bool DeliverDictionary()
    {
        if (_dictionary is not { } dictionary) return false;
        if (_dictionaryLaunch == _engine.Launches) return true;
        switch (_engine.SetUserDictionary(dictionary))
        {
            case true:
                _dictionaryLaunch = _engine.Launches;
                _failures = 0;
                // 登録した語で候補が変わるので、控えを使わない
                _dictionaryChanges++;
                return true;
            case null:
                // 答えなかった。次の要求の前に送り直す
                Fail();
                return false;
            case false:
                // 受け取れない語。送り直しても同じなので送らない
                Diagnostics.Log.Warn("Mozc がユーザー辞書を受け取りませんでした。登録した語が変換に出ません。");
                _dictionary = null;
                return false;
        }
    }

    /// <summary>
    /// 文字列 (漢字かな混じり) の読み (ひらがな)。かなだけなら Mozc に聞かない。逆変換できなければ null。
    /// 再変換で呼ぶ。キャッシュせず、Mozc の応答を待つ。
    /// </summary>
    public string? Reading(string text)
    {
        if (text.All(c => KanaChars.IsHiraganaOrLongMark(c) || KanaChars.IsKatakana(c))) return KanaChars.ToHiragana(text);
        if (string.IsNullOrWhiteSpace(text) || !IsAvailable) return null;
        lock (_gate)
        {
            if (_disposed) return null;
            return Ask(engine => engine.Reading(text)) is { Length: > 0 } reading ? reading : null;
        }
    }

    /// <summary>Mozc に 1 つ頼む (_gate の中で呼ぶ)。失敗したら・起動しているあいだは null。</summary>
    private T? Ask<T>(Func<IMozcEngine, T?> request) where T : class
    {
        if (!_engine.Start())
        {
            Fail();
            return null;
        }
        // 受け取っていない Mozc には、先にユーザー辞書を送る。答えなかったら要求は送らない (辞書の無い結果を控えない。次の要求で送り直す)
        if (_dictionary is not null && !DeliverDictionary() && _dictionary is not null) return null;
        var started = Stopwatch.GetTimestamp();
        var answer = request(_engine);
        _helperCalls++;
        _helperTicks += Stopwatch.GetTimestamp() - started;
        if (answer is null) Fail();
        else _failures = 0;
        return answer;
    }

    private bool StartNow()
    {
        lock (_gate)
        {
            if (_disposed || !IsAvailable) return false;
            if (_engine.Start()) return true;
            Fail();
            return false;
        }
    }

    private List<(string Reading, IReadOnlyList<string> Candidates, bool UserWord)>? Request(string reading)
    {
        if (string.IsNullOrEmpty(reading) || !IsAvailable) return null;
        lock (_gate)
        {
            if (_disposed) return null;
            _requests++;
            if (Ask(engine => engine.Convert("", reading)) is not { } answer) return null;
            if (answer.Count == 0) return null;
            var segments = new List<(string, IReadOnlyList<string>, bool)>();
            foreach (var (segmentReading, found, userWord) in answer)
            {
                if (segmentReading.Length == 0) continue;
                segments.Add((segmentReading, found.Where(c => c.Length > 0).Distinct().ToList(), userWord));
            }
            return segments;
        }
    }

    /// <summary>変換の回数と、Mozc への問い合わせの回数・時間 (性能の計測用)。入力した文字は含まない。</summary>
    internal MozcStatistics Statistics()
    {
        lock (_gate) return new MozcStatistics(_requests, _helperCalls, Stopwatch.GetElapsedTime(0, _helperTicks), _engine.WorkingSet);
    }

    private void Fail()
    {
        if (++_failures >= 3) Interlocked.Exchange(ref _gaveUpAt, _time.GetTimestamp());
        _engine.Reset();
    }

    /// <summary>起動しておく (最初の変換で待たないように)。</summary>
    public void WarmUp() => ThreadPool.QueueUserWorkItem(_ => StartNow());

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _engine.Dispose();
        }
    }
}

/// <summary>
/// MozcConverter の計測値 (起動してからの合計)。Requests は変換、
/// HelperCalls / HelperTime は Mozc とのやり取り (変換・逆変換)、HelperWorkingSet は Mozc の使っているメモリ (起動していなければ 0)。
/// </summary>
public readonly record struct MozcStatistics(long Requests, long HelperCalls, TimeSpan HelperTime, long HelperWorkingSet);
