// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Conversion.Engines;

/// <summary>
/// Mozc と Zenzai を組み合わせた、全 OS で使う変換エンジン (#1740)。
/// 文の変換は、Zenzai が使えればその答えを Mozc の文節ごとの候補で作って返し、使えない・作れなければ Mozc の答えを返す。Mozc が使えなければ変換しない (かなのまま)。
/// 組み立ては Ime の MeltypeRuntime.CreateConverter。
/// </summary>
internal sealed class HybridConverter(MozcConverter mozc, Func<ZenzaiConverter?>? zenzai = null) : IKanjiConverter
{
    private readonly object _gate = new();
    private ZenzaiConverter? _subscribedZenzai;
    private (int Mozc, ZenzaiConverter? Zenzai, bool CanAnswer) _state;
    private int _generation;

    /// <summary>Mozc (mozc_server) があるか (起動できるかは使ってみるまで分からない)。</summary>
    public bool MozcInstalled => mozc.IsInstalled;

    public event Action? Changed;

    /// <summary>Mozc (mozc_server) を裏で起動しておく (最初の変換を待たせない)。</summary>
    public void WarmUp()
    {
        if (mozc.IsInstalled) mozc.WarmUp();
    }

    public int Generation
    {
        get
        {
            var z = Usable();
            var state = (mozc.Generation, z, z?.CanAnswer ?? false);
            lock (_gate)
            {
                if (state != _state)
                {
                    _state = state;
                    _generation++;
                }
                return _generation;
            }
        }
    }

    /// <summary>
    /// 文の変換。Zenzai の答えは、Mozc の文節ごとの候補でつなげて作れるときだけ、その文節に分けて使う (<see cref="MozcConverter.BuildNow"/>)。
    /// 作れない答え (モデルが読みに無いものを続けた・読みを英字に書き換えた: はーどうぇ → ハードウェアウェア、ざい → Zei) は使わない。
    /// 読みのままの答え (python + なら、になってしまう、先生に質問を + した) も、Mozc の候補 (かなのまま) で作れれば使う (#1975)。
    /// Mozc がユーザー辞書の語を含む候補にした文節 (しのが → 紫乃が、とった → 撮った) は、Zenzai の答えで置き換えない (Mozc のコストで選んだ登録語を優先する)。
    /// その文節を Mozc の答えのままにして Zenzai の答えを作れなければ、Mozc の答えを使う。
    /// </summary>
    public IReadOnlyList<ConversionClause>? Convert(string hiragana, string? before)
    {
        // Zenzai は Mozc の答えを待たずに取る (取ると起動する。Mozc の起動中も llama-server の起動を進める)
        var z = Usable();
        if (z is not null) Subscribe(z);
        if (mozc.Segments(hiragana) is not { } segments) return null;
        var mozcOnly = segments.Select(s => s.Clause with { Candidates = s.Candidates }).ToList();
        if (z is null) return mozcOnly;
        if (z.Answer(hiragana, before) is not { } answer) return mozcOnly;
        var built = Build(mozc, hiragana, answer, segments);
        if (built is null && DropUntypedReading(mozc, hiragana, answer) is { } dropped) built = Build(mozc, hiragana, dropped, segments);
        return built?.Select(c => c with { Zenzai = true }).ToList() ?? mozcOnly;
    }

    /// <summary>Zenzai の答え answer を Mozc の文節ごとの候補で作った文節 (<see cref="Convert"/>)。作れなければ null。segments は読み全体を Mozc が変換した文節。</summary>
    internal static IReadOnlyList<ConversionClause>? Build(MozcConverter mozc, string hiragana, string answer, IReadOnlyList<(ConversionClause Clause, IReadOnlyList<string> Candidates)> segments)
    {
        if (!segments.Any(s => s.Clause.UserWord)) return mozc.BuildNow(hiragana, answer, segments);
        // 登録語の文節は登録語だけで作れるか試すが、文節の候補は Mozc の一覧のまま返す
        var kept = segments.Select(s => s.Clause.UserWord ? (s.Clause, (IReadOnlyList<string>)[s.Clause.Text]) : s).ToList();
        return MozcConverter.Align(kept, answer)?.Select((c, i) => c with { Candidates = segments[i].Candidates }).ToList();
    }

    public IReadOnlyList<ConversionClause>? Lookup(string hiragana, string? before) => mozc.Convert(hiragana, before);

    /// <summary>
    /// Mozc の候補で作れなかった Zenzai の答えが、まだ打っていない読みまで補っていれば (にゅうりょ → 入力、せっていをへんこ → 設定を変更)、最後の漢字の並びを打った読みのかなに戻した答え (issue #1511)。補っていなければ null。
    /// 漢字は読みの何文字にも当たるので、<see cref="ZenzaiConverter.IsPlausible"/> では分からない。
    /// Mozc の候補で作れる答えは、逆変換の読みが打った読みより長くても正しい (ぶんぴ → 分泌 の逆変換は ぶんぴつ) ので、作れなかった答えにだけ使う。
    /// </summary>
    internal static string? DropUntypedReading(MozcConverter mozc, string hiragana, string answer)
    {
        // かなが読みと合わない答えは、ここでは直さない (Mozc の候補で作れなければ使わない)
        if (!ZenzaiConverter.IsPlausible(hiragana, answer) || mozc.Reading(answer) is not { } reading
            || reading.Length <= hiragana.Length || !reading.StartsWith(hiragana, StringComparison.Ordinal)) return null;
        var head = answer[..(answer.AsSpan().LastIndexOfAnyInRange('ぁ', 'ヿ') + 1)];
        return mozc.Reading(head) is { } typed && hiragana.StartsWith(typed, StringComparison.Ordinal) ? head + hiragana[typed.Length..] : hiragana;
    }

    // ZenzaiHolder が Zenzai を作り直すので、今の Zenzai にだけつなぐ
    private void Subscribe(ZenzaiConverter z)
    {
        lock (_gate)
        {
            if (ReferenceEquals(z, _subscribedZenzai)) return;
            if (_subscribedZenzai is not null) _subscribedZenzai.Started -= OnZenzaiStarted;
            _subscribedZenzai = z;
            z.Started += OnZenzaiStarted;
        }
    }

    private void OnZenzaiStarted() => Changed?.Invoke();

    private ZenzaiConverter? Usable() => zenzai?.Invoke() is { IsAvailable: true } z ? z : null;

    /// <summary>Mozc のユーザー辞書を words で入れ替える (<see cref="MozcConverter.SetUserDictionary"/>)。</summary>
    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => mozc.SetUserDictionary(words);

    /// <summary>文字列 (漢字かな混じり) の読み。かなだけならそのまま (カタカナはひらがなに)。再変換とユーザー辞書の登録で使う。分からなければ null。</summary>
    public string? Reading(string text) => mozc.Reading(text);
}
