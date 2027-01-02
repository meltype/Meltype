// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Conversion.Utility;
using Meltype.Config;
using Meltype.Detection;
using Meltype.Diagnostics;
using Meltype.Dictionary;
using Meltype.Conversion;
using Meltype.Conversion.Engines;
using Meltype.Input;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using Meltype.Conversion.Utility.NowPlaying;

namespace Meltype.Ime;

/// <summary>
/// プロセスで 1 つの入力の土台: 設定・判定器・辞書・学習データ。どの OS のアプリもこれを 1 つ作り、
/// 変換エンジンも 1 つだけ持ち (<see cref="StartConverter"/>)、入力欄ごとの本体 (<see cref="Ime.ImeHost"/>) は <see cref="CreateHost"/> で作る。
/// 入力欄ごとに辞書・学習データを作ると、学習データを保存するときにほかの入力欄で覚えたものを上書きし、辞書も入力欄の数だけメモリに持つ。
/// </summary>
public sealed class MeltypeRuntime : IDisposable
{
    private readonly string _userDirectory;
    private readonly CompositionServices _shared;
    private readonly INowPlayingSource? _nowPlaying;
    private readonly List<IDisposable> _converters = [];
    // 入力していない間も、ほかのプロセス (設定アプリ・エディター) による config.json・学習データの書き換えを読む
    // (config.json を読み直したら SettingsChanged を出す)
    private readonly ITimer _settingsCheck;
    private readonly TimeProvider _time;
    // 設定「ファイルにログを書く」が ON の間だけ作る。設定の読み込み (SettingsFile の lock の中) と Dispose が _logGate の中で読み書きする。
    // Dispose の後に読み込みが終わっても作らない (_logClosed)
    private readonly object _logGate = new();
    private LogFile? _logFile;
    private bool _logClosed;

    /// <summary>設定「ファイルにログを残す」の書き出し先。</summary>
    public static string LogFilePath(string dataDirectory) => Path.Combine(dataDirectory, "meltype.log");

    /// <param name="dataDirectory">設定・辞書・学習データの置き場所 (<see cref="AppPaths.DataDirectory"/>。テストでは一時フォルダー)。</param>
    /// <param name="nowPlaying">再生中の曲を OS から読み始める (テストでは読まない)。</param>
    /// <param name="saves">学習データをまとめて保存する時間と時計。null なら変わるたびにすぐ保存する。</param>
    /// <param name="time">設定を読み直す間隔と、変換エンジン・GitHub の題名を試し直すまでの時間を測る時計。</param>
    public MeltypeRuntime(string dataDirectory, bool nowPlaying = false, LearningSaves? saves = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        GitHubTitles = new(time: _time);
        DataDirectory = dataDirectory;
        Directory.CreateDirectory(dataDirectory);
        _userDirectory = Path.Combine(dataDirectory, "dictionaries");
        SettingsSchema.Write(dataDirectory);
        Settings = new SettingsFile(Path.Combine(dataDirectory, "config.json"), loaded =>
        {
            lock (_logGate)
            {
                if (loaded.FileLog && !_logClosed) _logFile ??= new LogFile(LogFilePath(dataDirectory));
                else
                {
                    _logFile?.Dispose();
                    _logFile = null;
                }
            }
            SettingsChanged?.Invoke(loaded);
        }, _time);
        // ログの設定を、入力の前に入れる
        _ = Settings.Current;
        Detector = CompositionDetector.CreateDefault(_userDirectory, Settings.Current.RomajiTable);
        Learning = new LearningData(dataDirectory, saves);
        _shared = new CompositionServices
        {
            Candidates = CandidateDictionary.Load(_userDirectory),
            ContextRules = ContextRules.Load(_userDirectory),
            History = Learning.History,
            Misspellings = MisspellingDictionary.Load(_userDirectory),
            Languages = Learning.LanguageMemory,
            Translations = TranslationDictionary.Load(),
            // 大きいので、起動を待たせないよう裏で読む
            Meanings = Task.Run(MeaningDictionary.Load),
            Lexicon = JapaneseLexicon.Load(Detector.Romaji),
            TranslationHistory = Learning.Translations,
            UtilityFormats = Learning.UtilityFormats,
        };
        Connect(Detector, _shared);
        // dictionaries/ に置いた macOS の「ユーザ辞書」の .plist も読む (#40)
        UserDictionary = new UserDictionary(Path.Combine(dataDirectory, "userdict.txt"), importDirectory: _userDirectory);
        SnippetMigration.Run(Path.Combine(dataDirectory, "snippets.json"), UserDictionary);
        ConnectUserDictionary();
        if (nowPlaying) _nowPlaying = NowPlayingSource.Create(() => Settings.Current.NowPlayingCandidates);
        _settingsCheck = _time.CreateTimer(_ =>
        {
            _ = Settings.Current;
            Learning.Refresh();
        }, null, SettingsFile.CheckInterval, SettingsFile.CheckInterval);
    }

    /// <summary>同梱の meltype.dic を置いたフォルダーを伝える (<see cref="OpenDefault"/> より前に呼ぶ)。</summary>
    public static void SetDictionaryDirectory(string directory) => Detection.LanguageEngine.SetDictionaryDirectory(directory);

    /// <summary>既定の保存場所 (<see cref="AppPaths.DataDirectory"/>) で作る。旧名 (AutoIME) の保存場所があれば、先に移す。</summary>
    public static MeltypeRuntime OpenDefault(LearningSaves? saves = null)
    {
        AppPaths.MigrateFromOldName();
        return new MeltypeRuntime(AppPaths.DataDirectory, nowPlaying: true, saves);
    }

    public string DataDirectory { get; }

    /// <summary>config.json の設定 (変わったら読み直す。同じプロセスの設定画面は Apply で変える)。</summary>
    public SettingsFile Settings { get; }

    /// <summary>設定を読み直した・変えた。設定の lock の中で、読んだ・変えたスレッドから呼ぶので、受け手は待たない (UI は BeginInvoke で触る)。</summary>
    public event Action<Settings>? SettingsChanged;

    internal CompositionDetector Detector { get; }

    /// <summary>
    /// ユーザー辞書。入力欄を作ったとき・入力を始めたときに、外で変わっていたら読み直す (<see cref="UserDictionary.Refresh"/>)。
    /// 入力欄の本体 (<see cref="Ime.ImeHost"/>) と同じスレッドからだけ使う (Windows は UI スレッド。排他しない)。
    /// </summary>
    public UserDictionary UserDictionary { get; }

    /// <summary>学習データ (選び直した変換・英字 / かなに直した語・予測変換の語句・選んだ英訳)。</summary>
    public LearningData Learning { get; }

    internal ConversionHistory History => Learning.History;

    /// <summary>予測変換のために覚えた、確定した語句。</summary>
    internal PhraseHistory Phrases => Learning.Phrases;

    /// <summary>#123 の候補で調べた GitHub のタイトル (設定 Settings.GitHubRepository)。プロセスの間だけ覚える。</summary>
    internal GitHubIssueTitles GitHubTitles { get; }

    /// <summary>
    /// 入力欄の本体が使う変換エンジン (同梱の辞書と、設定で ON なら Zenzai) を用意する。<see cref="CreateHost"/> の前に 1 回呼ぶ。止めるのは <see cref="Dispose"/>。
    /// appDirectory は、同梱の Zenzai (zenzai/) を置いたフォルダー。
    /// </summary>
    public void StartConverter(string appDirectory)
    {
        Detection.LanguageEngine.SetDictionaryDirectory(appDirectory);
        var converter = CreateConverter(appDirectory);
        // 入力欄どうしで、答えの控えを共有する
        _conversion = new ConversionService(converter);
        // 変換エンジンより先に止める (答えていない要求を取り消してから変換エンジンを止める)
        _converters.Insert(0, _conversion);
    }

    private ConversionService? _conversion;

    private ConversionService Conversion => _conversion ?? throw new InvalidOperationException("変換エンジンを先に用意してください (StartConverter)");

    /// <summary>変換エンジンの答えが後から届いた (入力欄に refresh を送る)。thread pool のスレッドで呼ぶ。<see cref="StartConverter"/> の後に登録する。</summary>
    public event Action? ConversionReady
    {
        add => Conversion.ResultReady += value;
        remove => Conversion.ResultReady -= value;
    }

    /// <summary>
    /// 入力欄 1 つの本体を作る。辞書・学習データ・変換エンジンは、ほかの入力欄と共有する。
    /// lateResults は、フロントが変換エンジンの答えを後から受け取れるか (<see cref="ConversionReady"/> で refresh を送る)。
    /// </summary>
    /// <param name="countKeys">受け持った打鍵を数える (<see cref="StartKeyCount"/> を呼んだとき)。フックで数える Windows では付けない。</param>
    public ImeHost CreateHost(IImeEnvironment environment, Func<Settings> settings, Func<bool> lateResults, bool countKeys = false) =>
        new(environment, SessionParts(Conversion) with { LateResults = lateResults }, settings, countKeys ? CountKey : null);

    private KeyCounter? _keyCounter;
    private ITimer? _keyCountSave;
    private DiscordPresence? _discordPresence;

    /// <summary>
    /// 打鍵数 (keycount.json) を読み、設定「打鍵数」が「数えて Discord に表示する」の間は Discord に出す。プロセスで 1 回だけ呼ぶ。
    /// keycount.json は丸ごと書き直すので、同時にいくつも動くプロセス (端末) では呼ばない。
    /// </summary>
    public KeyCounter StartKeyCount()
    {
        var counter = KeyCounter.Open(DataDirectory);
        _keyCounter = counter;
        _keyCountSave = _time.CreateTimer(_ => counter.Save(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        _discordPresence = new DiscordPresence(
            () => Settings.Current.KeyCount == KeyCountMode.CountAndDiscord,
            () => new DiscordPresence.Stats(counter.OnDay(DateTime.Today), counter.Total));
        return counter;
    }

    // 修飾キーは、フロントが送るもの (左右の Alt) と送らないものがあるので数えない
    private void CountKey(ImeKey key)
    {
        if (_keyCounter is null || key.Repeat || VirtualKeys.IsModifier(key.Vk) || Settings.Current.KeyCount == KeyCountMode.Off) return;
        _keyCounter.Count(key.Vk, key.Ch, DateTime.Now);
    }

    /// <summary>変換エンジン (テストでは <see cref="StartConverter"/> を通さずに作って直接使う)。</summary>
    internal EngineConverter CreateConverter(string appDirectory)
    {
        // 強制終了された Meltype の llama-server は、Zenzai が OFF でも起動したときに終わらせる
        var records = ZenzaiConverter.ServerRecords(DataDirectory);
        ZenzaiConverter.EndStaleServers(records);
        var zenzai = new ZenzaiHolder((server, model, device) => ZenzaiHolder.CreateAndWarmUp(server, model, device, records, _time), _time);
        _converters.Add(zenzai);
        ZenzaiStatus = () => Settings.Current.UseZenzai ? zenzai.Status ?? "まだ起動していません (日本語を変換すると起動します)" : null;
        return new EngineConverter(Detector.Engine, () => Settings.Current is { UseZenzai: true } settings
            ? zenzai.Get(ZenzaiBundle.ServerPath(settings.ZenzaiServerPath, appDirectory), ZenzaiBundle.ModelPath(settings.ZenzaiModelPath, appDirectory), settings.ZenzaiDevice)
            : zenzai.Get("", ""), _time);
    }

    /// <summary>ユーザー辞書の語を変換エンジンに渡す (作ったとき・語が変わったとき)。日本語 / 英語の判定も、登録した読みを語として読む。</summary>
    private void ConnectUserDictionary()
    {
        var forms = new UserWordForms(Detector.Engine.Converter.Dictionary.Pos);
        void Send() => Detector.Engine.UserWords.Replace(forms.Of(UserDictionary.Registered), UserWordForms.UnwantedOf(UserDictionary.Registered));
        UserDictionary.WordsChanged += Send;
        Send();
    }

    /// <summary>Zenzai の今の状態 (トレイのアイコンのツールチップに出す。issue #1152)。OFF・変換エンジンを作っていなければ null。</summary>
    public Func<string?> ZenzaiStatus { get; private set; } = () => null;

    /// <summary>入力欄の本体を作る部品 (<see cref="Ime.ImeHost"/> に渡す)。conversion は変換エンジンに頼む変換サービス (テストでは偽物の変換エンジンのもの)。</summary>
    internal SessionParts SessionParts(ConversionService conversion)
    {
        var services = _shared with
        {
            UserDictionary = UserDictionary,
            Predictor = new Predictor(Phrases, () => UserDictionary.Words.Where(w => !w.IsUnwanted).Select(w => (w.Reading, w.Word)), History),
        };
        return new SessionParts(Detector, conversion, services)
        {
            Utility = new()
            {
                NowPlaying = () => _nowPlaying?.Read(),
                GitHubTitles = () => GitHubTitles,
                // user のようなありふれたユーザー名は重なるので、コンピューターの名前も付ける
                User = $"{Environment.UserName}@{Environment.MachineName}",
            },
            Time = _time,
        };
    }

    /// <summary>
    /// 判定器と辞書・学習データをつなぐ (持ち主が作ったときに 1 回)。よく使う日本語の読み (kyouha = 今日は) は、一度英字にして確定しただけでは
    /// 英語として覚えない。
    /// </summary>
    internal static void Connect(CompositionDetector detector, CompositionServices services)
    {
        if (services.Languages is { } languages && services.Lexicon is { } lexicon) languages.IsCommonJapanese ??= lexicon.IsCommonJapanese;
        if (services.Languages is { } memory) memory.IsReadableRomaji ??= LanguageMemory.ReadableBy(detector.Romaji);
    }

    public void Dispose()
    {
        _settingsCheck.Dispose();
        _nowPlaying?.Dispose();
        _keyCountSave?.Dispose();
        _keyCounter?.Save();
        foreach (var converter in _converters) converter.Dispose();
        // Discord の応答を待つことがあるので最後
        _discordPresence?.Dispose();
        lock (_logGate)
        {
            _logClosed = true;
            _logFile?.Dispose();
            _logFile = null;
        }
    }

    /// <summary>まだファイルに書いていないログを書く (強制終了の前)。</summary>
    public void FlushLog() => _logFile?.Flush();
}
