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
internal sealed record Engines(string Mozc, Engines.ZenzaiFiles? Zenzai)
{
    internal sealed record ZenzaiFiles(string Server, string Model);

    /// <summary>
    /// 変換エンジンを使うテストを skip する理由。engines.py が Mozc をビルドしない OS (Windows) だけで、ほかの OS では null
    /// (用意に失敗したら、テストを skip せずに失敗にする)。
    /// </summary>
    public static string? Unsupported => OperatingSystem.IsWindows() ? "Windows の Mozc は native/engines.py がビルドしない (native/mozc/Build-Mozc.ps1)" : null;

    private static readonly Lazy<Engines> Loaded = new(Load);

    /// <summary>engines.py は、Mozc の版・パッチか辞書を変えた後の初回に Mozc をビルドする (Bazel のキャッシュが無いと 10 分ほど)。</summary>
    public static Engines Current => Loaded.Value;

    private static Engines Load()
    {
        var json = Option() is { } file ? File.ReadAllText(file) : Run();
        return JsonSerializer.Deserialize<Engines>(json, JsonSerializerOptions.Web) ?? throw new InvalidOperationException($"変換エンジンの JSON を読めません: {json}");
    }

    /// <summary>コマンドの前の --engines で渡された JSON のファイル (<see cref="Program"/>)。無ければ null で、native/engines.py を実行する。</summary>
    private static string? Option() => Environment.GetCommandLineArgs() is [_, "--engines", var file, ..] ? file : null;

    private static string Run()
    {
        var script = Repository() is { } root ? Path.Combine(root, "native", "engines.py")
            : throw new InvalidOperationException($"{AppContext.BaseDirectory} の上に native/engines.py がありません。リポジトリの外で動かすなら、--engines で変換エンジンの JSON を渡してください");
        // 進み具合とエラーは engines.py が標準エラー出力に書く
        using var process = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3", [script]) { RedirectStandardOutput = true })
            ?? throw new InvalidOperationException("Python を起動できません");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"native/engines.py が失敗しました (終了コード {process.ExitCode})");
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
