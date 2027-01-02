// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2027 Meltype Contributors

namespace Meltype.Setup;

/// <summary>
/// インストール・更新・アンインストールを同じユーザーで同時に 1 つだけにする排他ロック。
/// 複数の setup.exe が同時に Meltype.new / Meltype.old を操作してインストール先を壊すのを防ぐ (issue #3811)。
/// </summary>
public sealed class SetupLock : IDisposable
{
    public const string DefaultName = @"Local\Meltype.Setup";
    public const string BusyMessage = "別の Meltype のインストールまたは更新が進行中です。終わるまでお待ちください。";

    private readonly Mutex _mutex;
    private bool _disposed;

    private SetupLock(Mutex mutex) => _mutex = mutex;

    /// <summary>
    /// 排他ロックを待たずに取る。別のプロセス・スレッドが保持中なら null。
    /// 前のプロセスが異常終了して放棄された Mutex はそのまま引き継ぐ。
    /// </summary>
    public static SetupLock? TryAcquire(string name = DefaultName)
    {
        var mutex = new Mutex(initiallyOwned: false, name);
        try
        {
            var acquired = false;
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                // 前のプロセスが解放せずに終了した。所有権はこのスレッドに移っている
                acquired = true;
            }
            if (acquired) return new SetupLock(mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // 既に解放済みなど
        }
        finally
        {
            _mutex.Dispose();
        }
    }
}
