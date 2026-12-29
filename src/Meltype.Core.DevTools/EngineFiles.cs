// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using System.Text.Json;

namespace Meltype.DevTools;

/// <summary>
/// テストと打って変換する道具が使う変換エンジンのファイル。リポジトリの native/engines.py が、この worktree の Mozc の版と辞書で用意して出力する JSON。
/// リポジトリの外で動かす DevTools (nix の meltype-devtools) は、同じ形の JSON のファイルを --engines で渡す (<see cref="Program"/>)。
/// </summary>
/// <param name="Mozc">mozc_server (隣に mozc.data がある)。</param>
/// <param name="Zenzai">llama-server と zenz のモデル。engines.py が llama-server を用意できない OS (Linux 以外) では null。</param>
internal sealed record EngineFiles(string Mozc, EngineFiles.ZenzaiFiles? Zenzai)
{
    internal sealed record ZenzaiFiles(string Server, string Model);

    /// <summary>
    /// 変換エンジンを使うテストを skip する理由。engines.py が Mozc をビルドしない OS (Windows) と、ビルドに要る道具が無いとき
    /// (engines.py の終了コード 3。環境変数 CI があれば engines.py が失敗にする) で、ほかは null。
    /// 用意に失敗したら、テストを skip せずに失敗にする。
    /// </summary>
    public static string? Unsupported => OperatingSystem.IsWindows() ? "Windows の Mozc は native/engines.py がビルドしない (native/mozc/Build-Mozc.ps1)" : Loaded.Value.Missing;

    private static readonly Lazy<(EngineFiles? Engines, string? Missing)> Loaded = new(Load);

    /// <summary>engines.py は、Mozc の版・パッチか辞書を変えた後の初回に Mozc をビルドする (Bazel のキャッシュが無いと 10 分ほど)。</summary>
    public static EngineFiles Current => Loaded.Value.Engines
        ?? throw new InvalidOperationException($"変換エンジンを用意できません: {Loaded.Value.Missing} (判定だけで打つなら、コマンドの前に --judge-only を付ける)");

    private static (EngineFiles?, string?) Load()
    {
        if (Option() is { } file) return (Parse(File.ReadAllText(file)), null);
        var (exitCode, output) = Run();
        return exitCode switch
        {
            0 => (Parse(output), null),
            3 => (null, output.Trim()),
            _ => throw new InvalidOperationException($"native/engines.py が失敗しました (終了コード {exitCode})"),
        };
    }

    private static EngineFiles Parse(string json) =>
        JsonSerializer.Deserialize<EngineFiles>(json, JsonSerializerOptions.Web) ?? throw new InvalidOperationException($"変換エンジンの JSON を読めません: {json}");

    /// <summary>コマンドの前の --engines で渡された JSON のファイル (<see cref="Program"/>)。無ければ null で、native/engines.py を実行する。</summary>
    private static string? Option() => Environment.GetCommandLineArgs() is [_, "--engines", var file, ..] ? file : null;

    private static (int ExitCode, string Output) Run()
    {
        var script = Repository() is { } root ? Path.Combine(root, "native", "engines.py")
            : throw new InvalidOperationException($"{AppContext.BaseDirectory} の上に native/engines.py がありません。リポジトリの外で動かすなら、--engines で変換エンジンの JSON を渡してください");
        // 進み具合とエラーは engines.py が標準エラー出力に書く
        using var process = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3", [script]) { RedirectStandardOutput = true })
            ?? throw new InvalidOperationException("Python を起動できません");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    // dotnet run・dotnet test の実行ファイルは src/<プロジェクト>/bin/ の下にあるので、そこから上にたどる
    private static string? Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "native", "engines.py"))) return directory.FullName;
        }
        return null;
    }
}
