// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace Meltype.Setup;

/// <summary>
/// Meltype IME の登録と解除 (PowerShell を使わず、setup.exe / uninstall.exe 自身を UAC で昇格して行う)。
/// ユーザーの言語の一覧への追加・削除は今のユーザーの権限で行い、Program Files への DLL 配置と regsvr32 だけ管理者権限で行う。
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class MeltypeIme
{
    private const string Clsid = "{417D801B-A9BD-4C26-BD16-356A825A6998}";
    private const string TipProfile = "0411:{417D801B-A9BD-4C26-BD16-356A825A6998}{21F643F4-72D5-4946-BF70-0A126AB52D05}";
    private const string UserProfileKey = @"Control Panel\International\User Profile";
    private const int ErrorCancelled = 1223;
    private const uint IlotUninstall = 1;
    private const uint MoveFileDelayUntilReboot = 4;

    /// <summary>
    /// 64 ビットの Program Files。環境変数 (ProgramW6432 など) はユーザーが上書きでき、管理者プロセスにも引き継がれるので HKLM から読む。
    /// </summary>
    internal static string ProgramFilesDir()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion");
        return key?.GetValue("ProgramFilesDir") as string
            ?? throw new InvalidOperationException("ProgramFilesDir を取得できませんでした。");
    }

    /// <summary>
    /// ARM64 の Windows か。プロセスの環境変数は x64 エミュレーションで AMD64 になり、ユーザーが上書きもできるので HKLM から読む。
    /// </summary>
    internal static bool IsArm64Windows() =>
        string.Equals(
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "PROCESSOR_ARCHITECTURE", "") as string,
            "ARM64",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>この PC に登録する DLL のアーキテクチャ。ARM64 の Windows では、64 ビットは ARM64X の DLL (arm64)。</summary>
    internal static string[] Architectures(bool arm64) => arm64 ? ["arm64", "x86"] : ["x64", "x86"];

    /// <summary>PC 全体に Meltype IME が登録されているか。</summary>
    public static bool IsRegistered()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var tip = machine.OpenSubKey($@"SOFTWARE\Microsoft\CTF\TIP\{Clsid}");
        return tip is not null;
    }

    /// <summary>
    /// このユーザーが Meltype IME を使っているか: PC 全体に登録されていて、このユーザーの言語の一覧にある (TipServer.IsInUserLanguageList と同じ)。
    /// 登録は PC で 1 つなので、ほかのユーザーが登録しただけなら使っていない。
    /// </summary>
    public static bool IsInUse()
    {
        if (!IsRegistered()) return false;
        using var profiles = Registry.CurrentUser.OpenSubKey(UserProfileKey);
        if (profiles is null) return false;
        foreach (var language in profiles.GetSubKeyNames())
        {
            using var key = profiles.OpenSubKey(language);
            if (key?.GetValueNames().Any(name => name.Contains(Clsid, StringComparison.OrdinalIgnoreCase)) == true) return true;
        }
        return false;
    }

    /// <summary>
    /// DLL の登録 (InprocServer32) が 64 ビット・32 ビットの両方にあり、その DLL が存在するか。
    /// TIP のキーだけ残りこれが無いことがある (セキュリティソフトが登録を途中で止めたとき)。
    /// </summary>
    private static bool HasServer()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}\InprocServer32");
            if (key?.GetValue("") is not string dll || string.IsNullOrEmpty(dll) || !File.Exists(dll)) return false;
        }
        return true;
    }

    /// <summary>登録済みの DLL と impl が source のものと同じか。</summary>
    internal static bool IsCurrent(string source, string targetRoot, string[] architectures)
    {
        if (!IsRegistered() || !HasServer()) return false;
        foreach (var arch in architectures)
        {
            var installed = Path.Combine(targetRoot, arch, "MeltypeTip.dll");
            var next = Path.Combine(source, arch, "MeltypeTip.dll");
            if (!File.Exists(installed) || !File.Exists(next)) return false;
            var installedHash = ReadHashFile(installed + ".sha256");
            var nextHash = ReadHashFile(next + ".sha256");
            // 新しい方にハッシュがあるのに、インストール先に無い: 前の登録が途中で失敗した (登録できてからハッシュを置くため)。登録し直す
            if (nextHash is not null && installedHash is null) return false;
            if (installedHash is not null && nextHash is not null)
            {
                if (installedHash != nextHash) return false;
                continue;
            }
            if (Sha256(installed) != Sha256(next)) return false;
        }
        foreach (var arch in architectures)
        {
            var implHash = ReadHashFile(Path.Combine(source, arch, "MeltypeTipImpl.dll.sha256"));
            var folder = Path.Combine(targetRoot, arch);
            if (implHash is null || implHash != ReadHashFile(Path.Combine(folder, "MeltypeTipImpl.dll.sha256"))) return false;
            if (!File.Exists(Path.Combine(folder, "impl", implHash, "MeltypeTipImpl.dll"))) return false;
        }
        return true;
    }

    /// <summary>
    /// source (展開した tip フォルダー) の Meltype IME を登録する (登録済みで同じ DLL なら UAC を出さずに言語一覧だけ整える)。
    /// setupExe は setup.exe または uninstall.exe。UAC 昇格時にこれを実行する。
    /// </summary>
    public static bool Register(string setupExe, string source, SetupLog log)
    {
        var architectures = Architectures(IsArm64Windows());
        if (!HasRequiredFiles(source, architectures))
        {
            log.Write($"Meltype IME のファイルが揃っていません: {source}");
            return false;
        }
        var target = Path.Combine(ProgramFilesDir(), "Meltype", "tip");
        if (IsCurrent(source, target, architectures))
        {
            AddToLanguageList(log);
            return true;
        }
        if (!RunElevated(setupExe, $"--register-ime {QuoteArgument(source)}", log)) return false;
        AddToLanguageList(log);
        return true;
    }

    /// <summary>
    /// 登録を外す (インストール先を消す前に)。このユーザーの言語の一覧からは必ず外す (管理者権限は要らない)。
    /// PC 全体の登録を外すのは UAC で断られたら残す (ほかのユーザーが使っていることもある)。
    /// </summary>
    public static bool Unregister(string setupExe, SetupLog log)
    {
        RemoveFromLanguageList(log);
        // 1.6.0 以前の Meltype が、登録を断った記録 (ImeDeclined) を置いていた
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Meltype", throwOnMissingSubKey: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write($"古い設定の削除を飛ばしました: {ex.Message}"); }
        if (!IsRegistered()) return true;
        return RunElevated(setupExe, "--unregister-ime", log);
    }

    /// <summary>
    /// 管理者権限で実行する PC 全体への IME 登録 (setup.exe --register-ime &lt;source&gt;)。
    /// 元のユーザーが書き換えられる TEMP には書かず、成否は終了コードだけで返す。
    /// </summary>
    public static void RegisterMachine(string source)
    {
        var arm64 = IsArm64Windows();
        var architectures = Architectures(arm64);
        if (!HasRequiredFiles(source, architectures)) throw new FileNotFoundException($"登録に必要なファイルがありません: {source}");

        var target = Path.Combine(ProgramFilesDir(), "Meltype", "tip");
        var (regsvr64, regsvr32) = RegsvrPaths();
        foreach (var arch in architectures)
        {
            var exe = arch == "x86" ? regsvr32 : regsvr64;
            var folder = Path.Combine(target, arch);
            Directory.CreateDirectory(folder);
            // 前の登録の残り (使われていて消せなかったもの) を片付ける
            foreach (var stale in Directory.EnumerateFiles(folder, "*.old"))
            {
                try { File.Delete(stale); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            // impl は、署名前のバイナリの SHA-256 のフォルダーに置く (プロセスがロードしている前の impl はそのまま残る)。
            // SHA-256 をファイル名にすると Gecko (Firefox など) がロードを拒否する (Stub.cpp の CreateInner)。
            // stub がロードする impl の指定 (MeltypeTipImpl.dll.sha256) は stub を登録できてから書き換える
            var implHash = ReadHashFile(Path.Combine(source, arch, "MeltypeTipImpl.dll.sha256"))
                ?? throw new InvalidDataException($"{arch}\\MeltypeTipImpl.dll.sha256 を読めませんでした。");
            if (!IsSha256Hex(implHash)) throw new InvalidDataException($"{arch}\\MeltypeTipImpl.dll.sha256 の中身が SHA-256 ではありません。");

            var implFolder = Path.Combine(folder, "impl");
            var implDirectory = Path.Combine(implFolder, implHash);
            Directory.CreateDirectory(implDirectory);
            var impl = Path.Combine(implDirectory, "MeltypeTipImpl.dll");
            var staged = impl + ".new";
            File.Copy(Path.Combine(source, arch, "MeltypeTipImpl.dll"), staged, overwrite: true);
            try
            {
                File.Move(staged, impl, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 同じ SHA-256 の impl をプロセスがロードしていて上書きできない: 配置済みのものを使う
                try { File.Delete(staged); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (!File.Exists(impl)) throw;
            }

            var dll = Path.Combine(folder, "MeltypeTip.dll");
            string? old = null;
            if (File.Exists(dll))
            {
                old = $"{dll}.{DateTime.Now:yyyyMMddHHmmss}.old";
                File.Move(dll, old, overwrite: true);
            }
            // 前のハッシュは、登録できるまで消しておく (途中で失敗したら、次に入れ直したときに「同じ DLL」と思わずに登録し直す)
            try { File.Delete(dll + ".sha256"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            File.Copy(Path.Combine(source, arch, "MeltypeTip.dll"), dll, overwrite: true);

            try
            {
                InvokeRegsvr(exe, dll, remove: false);
            }
            catch
            {
                // 新しい DLL を登録できない: 前の DLL に戻して登録し直す (登録に失敗した DLL は前の登録も外してしまうため)
                if (old is not null)
                {
                    var failed = $"{dll}.{DateTime.Now:yyyyMMddHHmmss}.failed.old";
                    try
                    {
                        File.Move(dll, failed, overwrite: true);
                        File.Move(old, dll, overwrite: true);
                        InvokeRegsvr(exe, dll, remove: false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { }
                }
                else if (arch == "arm64" && File.Exists(Path.Combine(target, "x64", "MeltypeTip.dll")))
                {
                    // ARM64 の Windows に、前は x64 の DLL を登録していた。64 ビットの同じ登録を使うので x64 に戻す
                    try { InvokeRegsvr(exe, Path.Combine(target, "x64", "MeltypeTip.dll"), remove: false); }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
                throw;
            }

            File.WriteAllText(Path.Combine(folder, "MeltypeTipImpl.dll.sha256"), implHash);
            // 前の impl は、どのプロセスもロードしていなければ削除できる
            foreach (var directory in Directory.EnumerateDirectories(implFolder))
            {
                if (string.Equals(directory, implDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(directory, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            // 署名する前の中身のハッシュ (次の更新で、同じ DLL なら登録し直さないため)
            var hash = Path.Combine(source, arch, "MeltypeTip.dll.sha256");
            if (File.Exists(hash)) File.Copy(hash, dll + ".sha256", overwrite: true);
        }

        // この Meltype IME を同梱した Meltype の版 (無ければ前の版を残さない)
        var version = Path.Combine(source, "version.txt");
        var installedVersion = Path.Combine(target, "version.txt");
        if (File.Exists(version)) File.Copy(version, installedVersion, overwrite: true);
        else File.Delete(installedVersion);
    }

    /// <summary>
    /// 管理者権限で実行する PC 全体からの IME 登録解除 (uninstall.exe --unregister-ime)。
    /// 引数は受け取らず、HKLM の ProgramFilesDir 配下の固定パスだけを操作する。
    /// </summary>
    public static void UnregisterMachine()
    {
        var programFiles = ProgramFilesDir();
        var target = Path.Combine(programFiles, "Meltype", "tip");
        var (regsvr64, regsvr32) = RegsvrPaths();
        // 登録を外すときは、どちらの 64 ビットの DLL も外す (無い DLL は飛ばす)
        foreach (var arch in new[] { "x64", "arm64", "x86" })
        {
            var dll = Path.Combine(target, arch, "MeltypeTip.dll");
            if (!File.Exists(dll)) continue;
            try { InvokeRegsvr(arch == "x86" ? regsvr32 : regsvr64, dll, remove: true); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        }

        // DLL が無くて regsvr32 で外せなかったときのために、登録をレジストリから直接消す (64 ビットと 32 ビットの両方)
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            machine.DeleteSubKeyTree($@"SOFTWARE\Microsoft\CTF\TIP\{Clsid}", throwOnMissingSubKey: false);
            machine.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{Clsid}", throwOnMissingSubKey: false);
        }

        var folder = Path.Combine(programFiles, "Meltype");
        if (!Directory.Exists(folder)) return;
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (!Directory.Exists(folder)) return;

        // アプリが読み込んだままの DLL は消せないので、名前を変えてから次に Windows を起動したときに消す予約をする
        // (元の名前のまま予約すると、再起動の前に入れ直した DLL まで消える)
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var path = file;
            if (!path.EndsWith(".old", StringComparison.OrdinalIgnoreCase))
            {
                var renamed = $"{path}.{stamp}.old";
                try
                {
                    File.Move(path, renamed, overwrite: true);
                    path = renamed;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            MoveFileExW(path, null, MoveFileDelayUntilReboot);
        }
        // フォルダーは空のときだけ消える (入れ直していれば残る)
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            MoveFileExW(dir, null, MoveFileDelayUntilReboot);
        MoveFileExW(folder, null, MoveFileDelayUntilReboot);
    }

    internal static bool HasRequiredFiles(string source, string[] architectures)
    {
        foreach (var arch in architectures)
        {
            foreach (var name in new[] { "MeltypeTip.dll", "MeltypeTipImpl.dll", "MeltypeTipImpl.dll.sha256" })
            {
                if (!File.Exists(Path.Combine(source, arch, name))) return false;
            }
        }
        return true;
    }

    internal static bool IsSha256Hex(string text) => text.Length == 64 && text.All(c => c is (>= '0' and <= '9') or (>= 'A' and <= 'F'));

    internal static string QuoteArgument(string value)
    {
        // UseShellExecute = true では ArgumentList が使えないため、Win32 のコマンドライン規則どおりにクォートする
        var escaped = value.Replace("\"", "\\\"");
        var trailingBackslashes = escaped.Length - escaped.TrimEnd('\\').Length;
        return $"\"{escaped}{new string('\\', trailingBackslashes)}\"";
    }

    private static bool RunElevated(string setupExe, string arguments, SetupLog log)
    {
        if (!File.Exists(setupExe))
        {
            log.Write($"昇格用の実行ファイルがありません: {setupExe}");
            return false;
        }
        var start = new ProcessStartInfo(setupExe)
        {
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            process.WaitForExit();
            log.Write($"{Path.GetFileName(setupExe)} {arguments}: 終了コード {process.ExitCode}");
            return process.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            log.Write("管理者権限の確認をキャンセルしました。");
            return false;
        }
        catch (Win32Exception ex)
        {
            log.Write($"管理者権限での実行に失敗しました: {ex.Message}");
            return false;
        }
    }

    private static (string Regsvr64, string Regsvr32) RegsvrPaths()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var regsvr64 = !Environment.Is64BitProcess && Environment.Is64BitOperatingSystem
            ? Path.Combine(windows, "Sysnative", "regsvr32.exe")
            : Path.Combine(windows, "System32", "regsvr32.exe");
        var regsvr32 = Path.Combine(windows, "SysWOW64", "regsvr32.exe");
        return (regsvr64, regsvr32);
    }

    private static void InvokeRegsvr(string exe, string dll, bool remove)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            // DLL の依存関係の検索に呼び出し元の作業フォルダーを使わせない
            WorkingDirectory = Environment.SystemDirectory,
        };
        start.ArgumentList.Add("/s");
        if (remove) start.ArgumentList.Add("/u");
        start.ArgumentList.Add(dll);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"regsvr32 を起動できませんでした: {exe}");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"regsvr32 が失敗しました ({process.ExitCode}): {dll}");
    }

    private static void AddToLanguageList(SetupLog log)
    {
        try
        {
            if (!InstallLayoutOrTip(TipProfile, 0))
            {
                log.Write("InstallLayoutOrTip が失敗しました。");
                return;
            }
            // 既定の入力方式を自分で決めていなければ Meltype にする (サインインし直したときも Meltype から始まるように)
            using var key = Registry.CurrentUser.OpenSubKey(UserProfileKey);
            var current = key?.GetValue("InputMethodOverride") as string;
            if (string.IsNullOrWhiteSpace(current)) SetDefaultLayoutOrTip(TipProfile, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            log.Write($"キーボードの一覧に Meltype を足せませんでした: {ex.Message}");
        }
    }

    private static void RemoveFromLanguageList(SetupLog log)
    {
        try
        {
            // 既定の入力方式が Meltype のままなら、決めていない状態に戻す
            using (var key = Registry.CurrentUser.OpenSubKey(UserProfileKey, writable: true))
            {
                if (key?.GetValue("InputMethodOverride") is string current && current.Contains(Clsid, StringComparison.OrdinalIgnoreCase))
                    key.DeleteValue("InputMethodOverride", throwOnMissingValue: false);
            }
            InstallLayoutOrTip(TipProfile, IlotUninstall);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            log.Write($"キーボードの一覧から Meltype を外せませんでした: {ex.Message}");
        }
    }

    private static string? ReadHashFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var text = File.ReadAllText(path).Trim();
            return text.Length > 0 ? text.ToUpperInvariant() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    [LibraryImport("input.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InstallLayoutOrTip(string psz, uint dwFlags);

    [LibraryImport("input.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetDefaultLayoutOrTip(string psz, uint dwFlags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string lpExistingFileName, string? lpNewFileName, uint dwFlags);
}
