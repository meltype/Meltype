// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meltype.Engines;
using Meltype.Libraries.Chars;

namespace Meltype.Conversion.Engines;

/// <summary>
/// Zenzai (azooKey のニューラルかな漢字変換モデル zenz) で変換する。モデルは llama.cpp の llama-server を別のプロセスで動かして使う。
///
/// 読み (ひらがな) をカタカナにして、zenz v3 系の入力の形 (U+EE02 文脈 U+EE00 読み U+EE01) で llama-server の /completion に頼み、
/// 貪欲に生成した文字列を答えにする。サーバーが無い・起動できない・応答しないときは null を返すので、呼び出し側で別の変換エンジンを使う。
/// 起動はバックグラウンドで行い、準備できるまでは待たずに null を返す。答えを文節に分けて確かめるのは <see cref="EngineConverter"/>。
/// </summary>
public sealed partial class ZenzaiConverter : IDisposable
{
    private const char InputMark = '';
    private const char OutputMark = '';
    private const char ContextMark = '';
    private static readonly SearchValues<char> OutputBoundaries = SearchValues.Create("\uEE00\uEE01\uEE02\uEE03\uEE04\uEE05\uEE06\uEE07\uEE08\n");
    private const int StartTimeoutMs = 30000;
    private const int MaxReading = 80;

    /// <summary>
    /// GPU で変換を受ける前に、1 回ずつ計算させるトークン数 (<see cref="PrepareGpu"/>)。ggml-vulkan は、一度に計算するトークン数の範囲ごとに違うシェーダーを、
    /// 初めて使うときにコンパイルする。RTX 3060 Ti (b11719) では、1〜8 がそれぞれ別、あとは 9・32・65・129・257 から先が別だった。1 つに最長で約 6 秒かかる。
    /// </summary>
    internal static readonly int[] PreparedTokens = [1, 2, 3, 4, 5, 6, 7, 8, 9, 32, 65, 129, 257];

    // ドライバーのキャッシュが空のときの PrepareGpu は、RTX 3060 Ti で約 28 秒かかった (キャッシュがあれば約 0.1 秒)
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(3);

    /// <summary>
    /// 前の文脈が無いときに代わりに渡す文脈。文脈なしの入力はモデルの学習データにほとんど無く、迷う (きょう → 強 / 今 / 鏡 / 京 がほぼ同じ確率 0.13、
    /// 答えは 強)。文の始まりの合図の「。」を前に置くと、ふつうの読みに寄る (きょう → 今日 0.65、あした → 明日 0.88、しごと → 仕事 0.97。実測)。
    /// 「「」「これは」「私は」も試したが、「。」がいちばん偏らない (これは だと はし → 箸 のように名詞に寄る)。
    /// </summary>
    internal const string NeutralContext = "。";

    private readonly string _serverPath;
    private readonly string _modelPath;
    private readonly ZenzaiDevice _device;
    private readonly Uri? _fixedEndpoint;
    private readonly object _gate = new();
    private readonly object _cacheGate = new();
    private const int AnswerCacheCapacity = 256;
    private const int ProbeCacheCapacity = 512;
    private readonly Dictionary<string, string> _answerCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _answerOrder = new();
    private readonly Dictionary<string, (int TopK, IReadOnlyList<TokenProb> Probs)> _probeCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _probeOrder = new();
    private int _httpRequests;
    private int _cacheHits;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private AuthenticationHeaderValue? _authorization;
    private Process? _process;
    private Uri? _endpoint;
    private Task? _starting;
    private bool _ready;
    private volatile bool _disposed;
    private volatile int _failures;
    private volatile bool _hasAnswered;

    private readonly TimeProvider _time;
    // 応答が遅かった (CPU の負荷が高いなど) ときは、しばらく使わず Mozc に任せる。
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);
    // 休み始めた時刻 (_time.GetTimestamp。休んだことが無ければ 0)
    private long _pausedAt;
    // SlowAnswer より遅い答えの続いた回数と、その時間・読みの文字数の合計。_gate の中で読み書きする
    private (int Count, double Milliseconds, int Characters) _slowRun;
    private double? _slowPace;
    private volatile bool _foundNoGpu;
    // 続けて間に合わなくなった最初の時刻 (_time.GetTimestamp。間に合えば 0)。_gate の中で読み書きする
    private long _timingOutSince;

    /// <summary>
    /// 間に合わないのがこの時間続いたら諦める (接続だけ受けて答えなくなった llama-server を作り直す: issue #2270)。
    /// 回数で諦めると、少しのあいだ遅いだけ (ほかの処理で CPU が重い) の llama-server まで止めて、5 分使えなくなるので時間で見る。
    /// </summary>
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(1);

    /// <summary>これより遅い答えが <see cref="SlowAnswers"/> 回続いたら、デバイスが遅いとみなす。ライブ変換の表示がこのくらい遅れると、入力が重く感じる。</summary>
    internal static readonly TimeSpan SlowAnswer = TimeSpan.FromMilliseconds(300);

    // 1 回だけ遅い答え (ほかの処理が一瞬だけ重い・GPU が省電力から戻る) では、時間切れでも遅いとみなさない
    internal const int SlowAnswers = 3;

    /// <param name="serverPath">llama-server の実行ファイル。</param>
    /// <param name="modelPath">zenz の GGUF ファイル。</param>
    /// <param name="device">計算に使うデバイス。AnyGpu でも、GPU が無ければ CPU で計算する (<see cref="FoundNoGpu"/>)。</param>
    /// <param name="serverRecords">起動した llama-server の記録を置くフォルダー (<see cref="ServerRecords"/>)。</param>
    public ZenzaiConverter(string serverPath, string modelPath, ZenzaiDevice device, string serverRecords, TimeProvider? time = null)
    {
        _serverRecords = serverRecords;
        _time = time ?? TimeProvider.System;
        _serverPath = serverPath;
        _modelPath = modelPath;
        _device = device;
    }

    /// <summary>
    /// llama-server に渡す引数。
    /// GPU に載せる層の数は渡さず、llama-server に任せる (空いている VRAM に合わせる)。
    /// ポートは 0 にして llama-server に選ばせ、選んだポートは出力から読む (<see cref="ListeningEndpoint"/>)。Meltype が空きを調べてから渡すと、llama-server が待ち受けるまでにほかのプロセスがそのポートを取れる。
    /// Meltype は /completion しか使わないので、スロットの情報 (/slots) と Web UI は出さない。
    /// </summary>
    internal static List<string> ServerArguments(string modelPath, ZenzaiDevice device)
    {
        // -c (KV キャッシュのトークン数) は、文脈 (EngineContext.Passage の 100 文字。語彙に無い字は 1 文字 3 トークン) と読み (MaxReading の 80 文字)・
        // 特殊トークン・生成 (n_predict の 96) が入る 512 にする。いちばん長い要求 (語彙に無い字 100 文字の文脈と 80 文字の読み) は、b11719 で
        // プロンプト 389 トークンと生成 96 トークンの 485 トークンだった。KV キャッシュは 1 トークン 36 KB で、1024 より常駐メモリが約 18 MB 減る。
        // --cache-ram は既定が 8192 MiB で、文脈が変わるたびに過去の KV キャッシュを RAM に溜め込み続け、数 GB まで膨らんで遅くなる。
        // 0 にして RAM へのプロンプトキャッシュを止める (1 スロット内の直前プロンプトの KV 再利用は cache_prompt: true で効いたまま)
        var arguments = new List<string> { "-m", modelPath, "--host", "127.0.0.1", "--port", "0", "--no-slots", "--no-webui", "-c", "512", "--parallel", "1",
            "--cache-ram", "0",
            // zenz の前処理 (gpt2-small-japanese-char) は本家の llama.cpp に無く、読み込めない。gpt-2 に差し替えると本家でも動く (#849 で Serugu さんが確かめた)
            "--override-kv", "tokenizer.ggml.pre=str:gpt-2" };
        arguments.AddRange(device switch
        {
            // -ngl 0 では、GPU 版の llama-server が GPU を初期化して一部の計算に使う
            ZenzaiDevice.Cpu => ["--device", "none"],
            // zenz は小さいので、GPU が 2 つ以上あっても 1 つだけに載せる (既定では層を分け、GPU の間のコピーが増える)
            ZenzaiDevice.AnyGpu => ["--split-mode", "none"],
            ZenzaiDevice.Named { Name: var name } => ["--device", name],
            _ => throw new System.Diagnostics.UnreachableException(),
        });
        return arguments;
    }

    /// <summary>すでに動いている llama-server を使う (テストと自己診断の SelfCheck 用)。</summary>
    public ZenzaiConverter(Uri endpoint, TimeProvider? time = null) : this("", "", new ZenzaiDevice.Cpu(), "", time)
    {
        _fixedEndpoint = endpoint;
        _endpoint = endpoint;
        _ready = true;
    }

    /// <summary>llama-server と GGUF ファイルが指定の場所にあるか (起動できるかは使ってみるまで分からない)。</summary>
    public bool IsInstalled => _fixedEndpoint is not null || File.Exists(_serverPath) && File.Exists(_modelPath);

    /// <summary>使えるか。何度も失敗したら諦める。</summary>
    public bool IsAvailable => IsInstalled && _failures < 3;

    /// <summary>何度も失敗して諦めたか (起動しない・答えない)。ファイルは見ない (ZenzaiHolder が変換のたびに見る)。</summary>
    public bool GaveUp => _failures >= 3;

    /// <summary>llama-server が起動して、変換を頼めるか (起動中は false)。</summary>
    public bool IsReady { get { lock (_gate) return _ready; } }

    /// <summary>応答が遅かったので、しばらく使わずに休んでいるか。</summary>
    public bool IsResting => Interlocked.Read(ref _pausedAt) is not 0 and var pausedAt && _time.GetElapsedTime(pausedAt) < Pause;

    /// <summary>デバイスが遅いとき、読み 1 文字あたりの時間 (ms)。続いた遅い答えに時間切れがあれば無限大。遅くなければ null。</summary>
    public double? SlowPace { get { lock (_gate) return _slowPace; } }

    /// <summary>AnyGpu で起動しようとしたが GPU が無く、CPU で動かしているか。</summary>
    public bool FoundNoGpu => _foundNoGpu;

    /// <summary>一度でも答えたか (ZenzaiHolder が、使えていたあとの失敗を一時的なものと見るのに使う)。</summary>
    public bool HasAnswered => _hasAnswered;

    /// <summary>今頼めば推論するか (使えて、起動していて、休んでいない)。</summary>
    public bool CanAnswer => IsAvailable && IsReady && !IsResting;

    /// <summary>実際に llama-server へ HTTP 送信した回数 (計測・診断用)。</summary>
    internal int HttpRequests => Volatile.Read(ref _httpRequests);

    /// <summary>プロンプトキャッシュに当たって HTTP 送信を省いた回数 (計測・診断用)。</summary>
    internal int CacheHits => Volatile.Read(ref _cacheHits);

    /// <summary>キャッシュと計測カウンタを空にする (ベンチマーク用)。</summary>
    internal void ClearCache()
    {
        lock (_cacheGate)
        {
            _answerCache.Clear();
            _answerOrder.Clear();
            _probeCache.Clear();
            _probeOrder.Clear();
        }
        Interlocked.Exchange(ref _httpRequests, 0);
        Interlocked.Exchange(ref _cacheHits, 0);
    }

    /// <summary>llama-server が起動した (<see cref="CanAnswer"/> が変わった)。起動したスレッドで呼ぶ。</summary>
    public event Action? Started;

    /// <summary>サーバーの起動をバックグラウンドで始める (入力を始める前に呼ぶ)。</summary>
    public void WarmUp()
    {
        if (!IsAvailable) return;
        lock (_gate) EnsureStarting();
    }

    /// <summary>
    /// 読みの答え (<see cref="Clean"/> した文字列)。文脈は、文をまたぐ文章 (<see cref="EngineContext.Passage"/>)。無ければ「。」(文の始まり)。
    /// late を過ぎたら推論を止めて null にし、遅かったのでしばらく休む (<see cref="Pause"/>)。cancel (答えが要らなくなった) で止めたときは、遅かったとは数えない。
    /// 読みが長すぎる・使えない・休んでいる・起動していない (起動を始める) 間と、失敗したら null。
    /// </summary>
    public async Task<string?> AnswerAsync(string hiragana, string? before, CancellationToken late, CancellationToken cancel)
    {
        if (string.IsNullOrEmpty(hiragana) || hiragana.Length > MaxReading || !IsAvailable || IsResting) return null;
        lock (_gate)
        {
            EnsureStarting();
            if (!_ready || _endpoint is null) return null;
        }
        try
        {
            var prompt = Prompt(hiragana, EngineContext.Passage(before) ?? NeutralContext);
            lock (_cacheGate)
            {
                if (_answerCache.TryGetValue(prompt, out var cached))
                {
                    Interlocked.Increment(ref _cacheHits);
                    return cached;
                }
            }
            Interlocked.Increment(ref _httpRequests);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(late, cancel);
            var started = _time.GetTimestamp();
            var answer = await CompleteAsync(prompt, stop.Token).ConfigureAwait(false);
            if (cancel.IsCancellationRequested) return null;
            // 経過時間を測って比べない。Windows の Environment.TickCount64 は約 16 ms 刻みなので、時間切れでも上限より短く測れて、失敗に数えてしまう
            var slow = late.IsCancellationRequested;
            RecordPace(slow, _time.GetElapsedTime(started), hiragana.Length);
            lock (_gate)
            {
                // 遅いときは休む (休む間は頼まない)
                if (slow) Interlocked.Exchange(ref _pausedAt, _time.GetTimestamp());
                if (answer is null && slow)
                {
                    if (_timingOutSince == 0) _timingOutSince = _time.GetTimestamp();
                    else if (_time.GetElapsedTime(_timingOutSince) >= GiveUpAfter) _failures = 3;
                }
                else if (answer is null) _failures++;
                else { _failures = 0; _timingOutSince = 0; _hasAnswered = true; }
            }
            if (answer is not null) StoreAnswer(prompt, answer);
            return answer;
        }
        catch
        {
            // 失敗は CompleteAsync の中で null にするので、ここに来るのはコードの誤り。使い続けると要求のたびに同じ例外になるので諦め
            // (ZenzaiHolder が止めて作り直す)、例外は呼んだ側 (変換サービス) に投げてログに 1 回書く
            Fail();
            throw;
        }
    }

    public readonly record struct TokenProb(string Token, double LogProb);

    /// <summary>
    /// 読みの変換出力のうち <paramref name="prefix"/> の直後に続く 1 トークンの上位 <paramref name="topK"/> 対数確率を
    /// <c>n_predict: 0</c>（prefill のみ）で返す。対応しないサーバーやタイムアウト時は null。
    /// </summary>
    public async Task<IReadOnlyList<TokenProb>?> ProbeNextAsync(string hiragana, string? before, string prefix, int topK, CancellationToken late, CancellationToken cancel)
    {
        if (string.IsNullOrEmpty(hiragana) || hiragana.Length > MaxReading || !IsAvailable || IsResting) return null;
        lock (_gate)
        {
            EnsureStarting();
            if (!_ready || _endpoint is null) return null;
        }
        try
        {
            var prompt = Prompt(hiragana, EngineContext.Passage(before) ?? NeutralContext) + prefix;
            lock (_cacheGate)
            {
                if (_probeCache.TryGetValue(prompt, out var cached) && cached.TopK >= topK)
                {
                    Interlocked.Increment(ref _cacheHits);
                    return cached.Probs;
                }
            }
            Interlocked.Increment(ref _httpRequests);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(late, cancel);
            var started = _time.GetTimestamp();
            var probs = await ProbeAsync(prompt, topK, stop.Token).ConfigureAwait(false);
            if (cancel.IsCancellationRequested) return null;
            var slow = late.IsCancellationRequested;
            RecordPace(slow, _time.GetElapsedTime(started), hiragana.Length);
            lock (_gate)
            {
                if (slow) Interlocked.Exchange(ref _pausedAt, _time.GetTimestamp());
                if (probs is null && slow)
                {
                    if (_timingOutSince == 0) _timingOutSince = _time.GetTimestamp();
                    else if (_time.GetElapsedTime(_timingOutSince) >= GiveUpAfter) _failures = 3;
                }
                else if (probs is not null) { _failures = 0; _timingOutSince = 0; _hasAnswered = true; }
            }
            if (probs is not null) StoreProbe(prompt, topK, probs);
            return probs;
        }
        catch
        {
            Fail();
            throw;
        }
    }

    private async Task<IReadOnlyList<TokenProb>?> ProbeAsync(string prompt, int topK, CancellationToken stop)
    {
        try
        {
            var body = new JsonObject
            {
                ["prompt"] = prompt,
                ["n_predict"] = 0,
                ["n_probs"] = topK,
                ["cache_prompt"] = true,
                ["parse_special"] = true,
                ["stream"] = false,
            }.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint!, "completion"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                Headers = { Authorization = _authorization, ConnectionClose = true },
            };
            using var response = await _http.SendAsync(request, stop).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(stop).ConfigureAwait(false);
            if (string.IsNullOrEmpty(text) || text[0] != '{') return null;
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("completion_probabilities", out var arr)
                || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) return null;
            if (!arr[0].TryGetProperty("top_logprobs", out var top) || top.ValueKind != JsonValueKind.Array) return null;
            var result = new List<TokenProb>(top.GetArrayLength());
            foreach (var item in top.EnumerateArray())
            {
                if (item.TryGetProperty("token", out var tok) && tok.GetString() is { } s
                    && item.TryGetProperty("logprob", out var lp) && lp.TryGetDouble(out var d))
                {
                    result.Add(new TokenProb(s, d));
                }
            }
            return result.Count > 0 ? result : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (HttpRequestException) { return null; }
        catch (IOException) { return null; }
        catch (JsonException) { return null; }
    }

    private void StoreAnswer(string prompt, string answer)
    {
        lock (_cacheGate)
        {
            if (!_answerCache.ContainsKey(prompt))
            {
                if (_answerCache.Count >= AnswerCacheCapacity && _answerOrder.TryDequeue(out var oldest))
                    _answerCache.Remove(oldest);
                _answerOrder.Enqueue(prompt);
            }
            _answerCache[prompt] = answer;
        }
    }

    private void StoreProbe(string prompt, int topK, IReadOnlyList<TokenProb> probs)
    {
        lock (_cacheGate)
        {
            if (!_probeCache.ContainsKey(prompt))
            {
                if (_probeCache.Count >= ProbeCacheCapacity && _probeOrder.TryDequeue(out var oldest))
                    _probeCache.Remove(oldest);
                _probeOrder.Enqueue(prompt);
            }
            _probeCache[prompt] = (topK, probs);
        }
    }

    private void RecordPace(bool timedOut, TimeSpan elapsed, int characters)
    {
        lock (_gate)
        {
            // 時間切れは、かかったはずの時間が分からないので無限大にする。上限は変換 1 回の分割した要求で共有するので、後の要求は経過時間が短くても時間切れになる
            _slowRun = !timedOut && elapsed <= SlowAnswer ? default
                : (_slowRun.Count + 1, _slowRun.Milliseconds + (timedOut ? double.PositiveInfinity : elapsed.TotalMilliseconds), _slowRun.Characters + characters);
            _slowPace = _slowRun.Count >= SlowAnswers ? _slowRun.Milliseconds / _slowRun.Characters : null;
        }
    }

    /// <summary>zenz v3 系に渡す文は、文脈を先に置く。v2 の順序では前の文章が変換結果に混ざることがある。</summary>
    internal static string Prompt(string hiragana, string? context)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(context)) sb.Append(ContextMark).Append(ToHalfWidth(context));
        return sb.Append(InputMark).Append(ToKatakana(ToHalfWidth(hiragana))).Append(OutputMark).ToString();
    }

    /// <summary>
    /// 全角の英数字・記号 (！〜～) を半角にする。zenz は全角の ＊ ＃ ％ Ａ などを読めず、読みに無い字を出す (＊にほんご＊ → ô日本語瑤: issue #2231) が、半角なら読める。
    /// 読みの記号は全角になっている (ローマ字の * を ＊ にする) ので、zenz に渡す前に半角にする。答えの記号は、CompositionController が読みの記号に戻す。
    /// </summary>
    internal static string ToHalfWidth(string text) =>
        string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = source[i] is >= '！' and <= '～' ? (char)(source[i] - 0xFEE0) : source[i];
        });

    internal static string ToKatakana(string text) =>
        string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = source[i] is >= 'ぁ' and <= 'ゖ' ? (char)(source[i] + 0x60) : source[i];
        });

    // ストリームで受け取る。ストリームでない応答は、llama-server が書き込むときまで接続が切れたことに気づかず、取り消した推論を最後まで続ける
    // (後の要求がその分だけ待たされる。b11719 で、0.1 秒で切った 400 トークンの推論の後の要求が、ストリームでなければ約 900 ms、ストリームなら約 27 ms 待った)
    private async Task<string?> CompleteAsync(string prompt, CancellationToken stop)
    {
        try
        {
            var body = new JsonObject
            {
                ["prompt"] = prompt,
                ["n_predict"] = 96,
                ["temperature"] = 0,
                ["top_k"] = 1,
                ["cache_prompt"] = true,
                ["parse_special"] = true,
                ["stream"] = true,
            }.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint!, "completion"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                // llama-server はストリームの応答を返し終えると、Connection: close を付けずに接続を閉じる。.NET が閉じられる前の接続を次の要求に使い回すと、
                // その要求が HttpIOException (ResponseEnded) で失敗し、失敗に数える (CPU に負荷があって続けて頼むと起きる)。要求ごとに接続する
                Headers = { Authorization = _authorization, ConnectionClose = true },
            };
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop).ConfigureAwait(false), Encoding.UTF8);
            var content = new StringBuilder();
            // 生成したトークンごとに「data: {"content":"…","stop":false}」の 1 行が届き、最後の行が "stop":true
            while (await reader.ReadLineAsync(stop).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
                using var json = JsonDocument.Parse(line.AsMemory("data: ".Length));
                // 形の違う答え (content が文字列でない) は、答えなかったのと同じ (失敗として数え、続けば諦める)
                if (json.RootElement is not { ValueKind: JsonValueKind.Object } chunk) return null;
                if (chunk.TryGetProperty("content", out var piece))
                {
                    if (piece.ValueKind != JsonValueKind.String) return null;
                    content.Append(piece.GetString());
                }
                if (chunk.TryGetProperty("stop", out var done) && done.ValueKind == JsonValueKind.True) return Clean(content.ToString());
            }
            // 最後の行の前に切れた
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException or IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 答えが読みと合っているか。答えのかな (カタカナはひらがなとして) と記号は、読みのその位置の文字と同じでないといけない。
    /// 漢字 1 文字と数字の並び 1 つは、読みの 1 文字以上に当たるとみなす (今日 → きょう)。英字の並び 1 つは、読みの同じ英字に当たる。
    /// モデルが読みに無いものを続けた答え (はーどうぇ → ハードウェアウェア: issue #1675、きょうはで → 今日はでで・直前の文節の混入: issue #1511) は合わない。
    /// </summary>
    internal static bool IsPlausible(string hiragana, string answer)
    {
        var tokens = Tokens(answer);
        var reading = hiragana.Select(Normalize).ToArray();
        var dead = new HashSet<(int, int)>();
        return Match(0, 0);

        // tokens[t] 以降で reading[r] 以降をちょうど作れるか (作れなかった組は覚えて、もう試さない)
        bool Match(int t, int r)
        {
            if (t == tokens.Count) return r == reading.Length;
            if (r == reading.Length || dead.Contains((t, r))) return false;
            var (text, wildcard) = tokens[t];
            if (!wildcard ? Normalize(text[0]) == reading[r] && Match(t + 1, r + 1)
                : char.IsAsciiLetter(Normalize(text[0])) ? MatchLetters(t, r, text)
                : (text.Length == 1 && Normalize(text[0]) == reading[r] && Match(t + 1, r + 1)) || Enumerable.Range(r + 1, reading.Length - r).Any(end => Match(t + 1, end)))
                return true;
            dead.Add((t, r));
            return false;
        }

        bool MatchLetters(int t, int r, string text) =>
            r + text.Length <= reading.Length && text.Select(Normalize).SequenceEqual(reading[r..(r + text.Length)]) && Match(t + 1, r + text.Length);
    }

    private static bool IsSymbol(char c) => char.IsPunctuation(c) || char.IsSymbol(c) || char.IsWhiteSpace(c);

    /// <summary>答えを、読みと 1 文字ずつ比べる文字 (かな・記号) と、読みの 1 文字以上に当たる字 (漢字 1 文字・英数字の並び) に分ける。</summary>
    private static List<(string Text, bool Wildcard)> Tokens(string answer)
    {
        var tokens = new List<(string, bool)>();
        for (var i = 0; i < answer.Length;)
        {
            var c = Normalize(answer[i]);
            if (char.IsAsciiLetterOrDigit(c))
            {
                var end = i;
                while (end < answer.Length && char.IsAsciiLetterOrDigit(Normalize(answer[end]))) end++;
                tokens.Add((answer[i..end], true));
                i = end;
                continue;
            }
            var length = char.IsSurrogatePair(answer, i) ? 2 : 1;
            var kana = c is >= 'ぁ' and <= 'ゖ' or 'ー' or 'ゝ' or 'ゞ';
            tokens.Add((answer.Substring(i, length), !kana && !char.IsAsciiLetterOrDigit(c) && !IsSymbol(c)));
            i += length;
        }
        return tokens;
    }

    /// <summary>比べるための文字: カタカナはひらがな (ヵ・ヶ は漢字と同じ扱いのまま)、全角の英数字・記号は半角。</summary>
    private static char Normalize(char c) => c switch
    {
        >= 'ァ' and <= 'ヴ' and not ('ヵ' or 'ヶ') => (char)(c - 0x60),
        >= '！' and <= '～' => (char)(c - 0xFEE0),
        _ => c,
    };

    /// <summary>
    /// 生成された文字列から、終わりの記号 (EOS や U+EE0x) 以降と前後の空白を取り除く。
    /// 空のとき、または入力欄に確定できない文字 (制御文字・書式文字・私用領域・未割り当て・行/段落区切り・置換文字) を含むときは null。
    /// </summary>
    internal static string? Clean(string? content)
    {
        if (content is null) return null;
        var end = content.AsSpan().IndexOfAny(OutputBoundaries);
        if (end >= 0) content = content[..end];
        content = content.Replace("</s>", "").Replace("<s>", "").Trim();
        if (content.Length == 0) return null;
        foreach (var rune in content.EnumerateRunes())
        {
            if (rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
                or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return null;
        }
        return content;
    }

    private void EnsureStarting()
    {
        if (_ready || _starting is not null || _disposed) return;
        _starting = Task.Run(Start);
    }

    private void Start()
    {
        // 起動したが _process に入れていない llama-server。_process に入れる前に例外になった・止められたときは、ここで終わらせる
        // (_process に入れたものは Dispose が終わらせる)
        Process? process = null;
        try
        {
            _foundNoGpu = _device is ZenzaiDevice.AnyGpu && !HasGpu();
            var info = new ProcessStartInfo(_serverPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in ServerArguments(_modelPath, _foundNoGpu ? new ZenzaiDevice.Cpu() : _device))
                info.ArgumentList.Add(argument);
            // API キーは llama-server の起動時だけ作る。Android の NativeAOT では乱数生成に APK 未同梱の OpenSSL が必要。
            // ほかのプロセスから変換を頼めないようにし、ほかのユーザーからも読める引数にはキーを入れない。
            var apiKey = System.Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            info.Environment["LLAMA_API_KEY"] = apiKey;
            // Windows 版の llama.cpp は既定で全物理コアを使い、計算後も 200ms ほど CPU を使用し続ける。ライブ変換では打鍵のたびに変換するため、入力中はこの状態が続く。
            // そこでスレッド数を 4 までに制限し (zenz は小さいモデルなので、4 より増やしてもほとんど速くならない)、計算後に CPU を使い続ける時間を短くする。どの設定を読むかはビルドにより異なる:
            // LLVM / Intel の OpenMP でビルドしたもの (本家の Windows の CPU 版) は KMP_BLOCKTIME を読むので、5ms にする。
            // OpenMP なしのビルドは --poll を読むので、0 にする (--poll は、次の計算が来たかを CPU を使ってループで確かめ続ける長さ。0 にするとループせず、すぐに条件変数で待つ)。
            // MSVC の OpenMP でビルドしたものはどちらも読まず、スレッド数の制限だけになる (OMP_WAIT_POLICY=PASSIVE なら CPU 時間は減るが、変換が 20ms ほど遅くなる)
            // LLAMA_ARG_THREADS・KMP_BLOCKTIME が設定されている場合は、その値を優先する (-t は LLAMA_ARG_THREADS より優先されるため付けない)
            if (!info.Environment.ContainsKey("LLAMA_ARG_THREADS"))
            {
                info.ArgumentList.Add("-t");
                info.ArgumentList.Add(Math.Min(Environment.ProcessorCount, 4).ToString(CultureInfo.InvariantCulture));
            }
            info.ArgumentList.Add("--poll");
            info.ArgumentList.Add("0");
            info.Environment.TryAdd("KMP_BLOCKTIME", "5");
            EndStaleServers(_serverRecords);
            process = Process.Start(info);
            if (process is null) { Fail(); return; }
            // Meltype が強制終了されても、llama-server が残らないようにする (Windows: ジョブに入れる。入れておくと、親が消えたとき OS が一緒に終わらせる)
            BindToThisProcess(process);
            using (var self = Process.GetCurrentProcess())
            {
                _pidFile = RecordServer(_serverRecords, process.Id, Path.GetFileNameWithoutExtension(_serverPath), StartStamp(process), self.Id, StartStamp(self));
            }
            // 出力は待ち受けたアドレスの行だけを見て、ほかは読み捨てる (読まないとパイプが詰まってサーバーが止まる)
            var listening = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            DataReceivedEventHandler read = (_, e) => { if (ListeningEndpoint(e.Data) is { } address) listening.TrySetResult(address); };
            process.OutputDataReceived += read;
            process.ErrorDataReceived += read;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var started = process;
            lock (_gate)
            {
                if (_disposed)
                {
                    Abandon(started);
                    return;
                }
                _process = started;
                process = null;
            }
            // llama-server は、モデルを読み込んで変換を受けられるようになってから待ち受けたアドレスを書く
            var deadline = Environment.TickCount64 + StartTimeoutMs;
            while (Environment.TickCount64 < deadline && !started.HasExited && !_disposed)
            {
                if (listening.Task.Wait(200))
                {
                    var endpoint = listening.Task.Result;
                    var authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    if (_device is not ZenzaiDevice.Cpu && !_foundNoGpu) PrepareGpu(endpoint, authorization);
                    lock (_gate)
                    {
                        // 待つ間に Dispose されたら、使えるようにせず知らせない (llama-server は Dispose が終わらせた)
                        if (_disposed) return;
                        _endpoint = endpoint;
                        _authorization = authorization;
                        _ready = true;
                    }
                    Started?.Invoke();
                    return;
                }
            }
            Fail();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or ObjectDisposedException or CryptographicException
            or HttpRequestException or OperationCanceledException)
        {
            // 起動した直後に llama-server が終わると、_process に入れる前に投げることがある (Linux の StartStamp は /proc/[pid]/stat が消えて IOException)
            if (process is not null) Abandon(process);
            Fail();
        }
    }

    /// <summary>
    /// GPU のシェーダーをコンパイルさせておく。変換の途中でコンパイルすると時間切れになり、GPU が遅いとみなして CPU に移してしまう。
    /// 使えるようになる前に行うので、その間は Mozc が変換する。止めると (Dispose) 例外で終わる。
    /// </summary>
    private void PrepareGpu(Uri endpoint, AuthenticationHeaderValue authorization)
    {
        using var timeout = new CancellationTokenSource(PrepareTimeout);
        foreach (var count in PreparedTokens)
        {
            // トークン数だけが意味を持つので、トークンは語彙にあるどれでもよい。cache_prompt だと、前の要求と同じ部分を計算しない
            var body = new JsonObject
            {
                ["prompt"] = new JsonArray([.. Enumerable.Repeat(1000, count).Select(token => (JsonNode)token)]),
                ["n_predict"] = 1,
                ["cache_prompt"] = false,
            }.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "completion"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                // 接続を使い回さない理由は CompleteAsync と同じ
                Headers = { Authorization = authorization, ConnectionClose = true },
            };
            using var response = _http.SendAsync(request, timeout.Token).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
        }
    }

    // GPU のドライバーが応答しないときに、起動を待つ上限
    private static readonly TimeSpan ListDevicesTimeout = TimeSpan.FromSeconds(5);

    /// <summary>llama-server が使える GPU があるか。GPU が無くても llama-server は何も言わずに CPU で動くので、起動する前に聞く。</summary>
    private bool HasGpu()
    {
        using var process = Process.Start(new ProcessStartInfo(_serverPath, "--list-devices")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (process is null) return false;
        BindToThisProcess(process);
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEndAsync();
        var deadline = Environment.TickCount64 + (long)ListDevicesTimeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline && !_disposed)
            if (output.Wait(200)) return ListsGpu(output.Result);
        Kill(process);
        return false;
    }

    /// <summary>--list-devices の出力に GPU の行 (  Vulkan0: Intel(R) Iris(R) Xe Graphics (…)) があるか。CPU は出ない。無いときは (none) か、見出しだけ。</summary>
    internal static bool ListsGpu(string output) => DeviceLine().IsMatch(output);

    [GeneratedRegex(@"^ +\w+: ", RegexOptions.Multiline)]
    private static partial Regex DeviceLine();

    /// <summary>_process に入れずに諦める llama-server を終わらせ、記録を消す。</summary>
    private void Abandon(Process process)
    {
        Kill(process);
        process.Dispose();
        DeletePidFile();
    }

    /// <summary>llama-server の出力の 1 行が待ち受けたアドレスの行 (… listening on http://127.0.0.1:54986) なら、そのアドレス。</summary>
    internal static Uri? ListeningEndpoint(string? line) =>
        line is not null && ListeningLine().Match(line) is { Success: true } match ? new Uri($"http://127.0.0.1:{match.Groups[1].Value}/") : null;

    [GeneratedRegex(@"listening on http://127\.0\.0\.1:([1-9][0-9]*)")]
    private static partial Regex ListeningLine();

    private void Fail()
    {
        lock (_gate) { _failures = 3; }
    }

    // ---- llama-server を残さない ----

    // 起動した llama-server 1 つにつき 1 ファイル。同じ PC で Meltype が複数動く (IME と自己診断など) ので、持ち主の Meltype も書く。
    // 置き場所はユーザーのデータフォルダー。一時フォルダーは Linux ではすべてのユーザーが書ける /tmp なので、ほかのユーザーが置いた記録を読まないように使わない。
    // 前の版が一時フォルダー (meltype-zenzai) に書いた記録は読まない
    public static string ServerRecords(string dataDirectory) => Path.Combine(dataDirectory, "zenzai-servers");

    private readonly string _serverRecords;
    private string? _pidFile;

    /// <summary>起動した llama-server と、持ち主の Meltype を directory に書いておく (<see cref="EndStaleServers"/> が読む)。書いたファイルを返す。</summary>
    internal static string? RecordServer(string directory, int pid, string name, long startTicks, int ownerPid, long ownerStartTicks)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, $"{pid}.pid");
            File.WriteAllText(file, $"{pid}\n{name}\n{startTicks}\n{ownerPid}\n{ownerStartTicks}\n{StampUnit}");
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// 持ち主の Meltype が終わったのに残っている llama-server (強制終了されたときなど) を終わらせる。持ち主が動いているものは止めない。
    /// PID は使い回されるので、プロセスは名前と起動した時刻も同じときだけ同じものとみなす (ユーザーが自分で動かしている別の llama-server を止めないように)。
    /// </summary>
    public static void EndStaleServers(string directory)
    {
        string[] files;
        try { files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.pid") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var file in files)
        {
            try
            {
                var lines = File.ReadAllLines(file);
                if (lines.Length < 5 || !int.TryParse(lines[0], out var pid) || !long.TryParse(lines[2], out var startTicks) ||
                    !int.TryParse(lines[3], out var ownerPid) || !long.TryParse(lines[4], out var ownerStartTicks))
                {
                    File.Delete(file);
                    continue;
                }
                // 6 行目が無いのは、起動した時刻を StartTime で書いていた版の記録
                var unit = lines.Length > 5 ? lines[5] : UtcTicksUnit;
                if (unit != StampUnit && unit != UtcTicksUnit)
                {
                    File.Delete(file);
                    continue;
                }
                if (IsRunning(ownerPid, null, ownerStartTicks, unit)) continue;
                File.Delete(file);
                // Linux で StartTime を書いていた版の記録は、サーバーが同じプロセスか確かめられないので終わらせない (記録だけ消す)
                if (unit != StampUnit || !IsRunning(pid, lines[1], startTicks, unit)) continue;
                using var stale = Process.GetProcessById(pid);
                Kill(stale);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private void DeletePidFile()
    {
        try { if (_pidFile is not null) File.Delete(_pidFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>pid のプロセスが動いていて、単位 unit で記録した起動した時刻 (name があれば名前も) が同じか。</summary>
    private static bool IsRunning(int pid, string? name, long start, string unit)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (name is not null && !string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase)) return false;
            if (unit == StampUnit) return StartStamp(process) == start;
            // Linux で StartTime を書いていた版の記録。書いたプロセスと読むプロセスで数 µs ずれるので、1 秒未満の差を同じとみなす。
            // 持ち主が動いているかを、動いている側に倒して決めるのにだけ使う (終わらせるサーバーの照合には使わない)
            return Math.Abs(process.StartTime.ToUniversalTime().Ticks - start) < TimeSpan.TicksPerSecond;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { return false; }
    }

    // 記録の 6 行目に書く、起動した時刻の単位
    private const string UtcTicksUnit = "utc-ticks", ProcStartTimeUnit = "proc-starttime";

    private static string StampUnit => OperatingSystem.IsLinux() ? ProcStartTimeUnit : UtcTicksUnit;

    /// <summary>
    /// プロセスの起動した時刻。どのプロセスから読んでも同じ値になる。
    /// Linux は /proc/[pid]/stat の starttime (OS の起動からのクロック数)。Linux の .NET の StartTime は、これに読むプロセスごとに時計から見積もった OS の起動時刻を足すので、別のプロセスが読むと数 µs ずれる。
    /// </summary>
    internal static long StartStamp(Process process)
    {
        if (!OperatingSystem.IsLinux()) return process.StartTime.ToUniversalTime().Ticks;
        var stat = File.ReadAllText($"/proc/{process.Id}/stat");
        // 2 つ目の項目 (comm) は括弧で囲まれ、空白や括弧を含むことがある。starttime は 22 番目の項目
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return long.Parse(fields[22 - 3], CultureInfo.InvariantCulture);
    }

    /// <summary>Windows: Meltype が終わる (強制終了も含む) と、llama-server も OS が終わらせる (<see cref="WindowsProcessJob"/>)。</summary>
    private static void BindToThisProcess(Process process)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            WindowsProcessJob.Bind(process.Handle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // もう終わっていた
        }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        Process? process;
        lock (_gate)
        {
            _disposed = true;
            process = _process;
            _process = null;
            _ready = false;
        }
        if (process is not null)
        {
            Kill(process);
            process.Dispose();
        }
        // 起動の途中 (記録を書いてから _pidFile・_process に入れるまで) なら、ここでは記録を消せず、起動するスレッドが _disposed を見て llama-server を終わらせ、記録を消す。
        // Dispose はキーを処理するスレッド (ZenzaiHolder.Get が設定の変更で止める) からも呼ぶので、それを待たない。終了するときは WaitForStart で待つ
        DeletePidFile();
        _http.Dispose();
    }

    /// <summary>
    /// Dispose した後に、起動するスレッドが終わるまで待つ (上限 5 秒)。Dispose が起動の途中だったときは、起動するスレッドが llama-server を終わらせて記録を消すので、
    /// Meltype を終了するときに呼ぶ (Mac・Linux にはジョブオブジェクトが無く、終了した後に llama-server を終わらせるプロセスが無い)。起動するスレッドは _disposed を見てすぐ終わるので、長く待たない。
    /// </summary>
    internal void WaitForStart()
    {
        // 起動するスレッドの例外は投げない (Wait は投げる。投げるとほかの変換エンジンを解放しない)
        if (_starting is { } starting) Task.WaitAny([starting], TimeSpan.FromSeconds(5));
    }
}
