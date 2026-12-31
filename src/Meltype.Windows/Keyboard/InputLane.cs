// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Keyboard;

/// <summary>
/// フックが受けた入力を、来た順に UI スレッドで処理する列。
/// 入力欄の事実 (TFacts) が要る入力は、先頭に置いたまま事実を調べ終わるのを待ち、その間 UI スレッドは止めない。
/// 後から来た入力は並んで待つので、調べるのに時間がかかっても追い越さない。
/// </summary>
/// <param name="post">UI スレッドで実行させる。実行できなければ false。</param>
/// <param name="holds">処理が終わるまで、後の入力も列に並べる入力か (アプリに通した入力の知らせは false)。</param>
/// <param name="gather">入力の処理に要る事実を調べる。要らなければすぐ完了する。next は次に並んでいる入力。</param>
/// <param name="process">入力を処理する。next は次に並んでいる入力。</param>
/// <param name="failed">gather・process の例外。列は空にして、まだ処理していない入力 (gather の例外なら、その入力も) を渡す。</param>
internal sealed class InputLane<T, TFacts>(
    Func<Action, bool> post, Func<T, bool> holds, Func<T, T?, Task<TFacts>> gather, Action<T, T?, TFacts> process, Action<Exception, List<T>> failed)
    where T : struct
{
    private readonly Queue<T> _queue = new();
    // 列にある、後の入力を並ばせる入力の数。_queue・_processing・_flushes と同じく Gate で守る
    private int _holding;
    // 列から取り出して処理している入力 (処理を終えるまで、アプリに送り直していない)
    private T? _processing;
    // Flush した回数。事実を調べている間に列が空にされたことを見分ける
    private int _flushes;
    private int _pumpScheduled;
    // 事実を調べ終わるのを待っている間に、次の Pump が呼ばれることがある。UI スレッドだけが使う
    private bool _pumping;

    /// <summary>列の状態を見てから並べるまでを、ほかのスレッドに割り込まれないようにする鍵。</summary>
    public object Gate { get; } = new();

    /// <summary>後の入力も並べるか。Gate を保持して読む。</summary>
    public bool Holding => _holding > 0 || _processing is { } processing && holds(processing);

    /// <summary>まだアプリに送り直していない入力 (古い順)。Gate を保持して読む。</summary>
    public IEnumerable<T> Pending => _processing is { } processing ? _queue.Prepend(processing) : _queue;

    public void Enqueue(T input)
    {
        lock (Gate)
        {
            _queue.Enqueue(input);
            if (holds(input)) _holding++;
        }
        if (Interlocked.Exchange(ref _pumpScheduled, 1) == 0 && !post(Pump)) Volatile.Write(ref _pumpScheduled, 0);
    }

    /// <summary>並んでいる入力を処理せずに取り出す。事実を調べている途中の入力も含む。</summary>
    public List<T> Flush()
    {
        lock (Gate)
        {
            List<T> inputs = [.. _queue];
            _queue.Clear();
            _holding = 0;
            _flushes++;
            return inputs;
        }
    }

    private async void Pump()
    {
        Volatile.Write(ref _pumpScheduled, 0);
        if (_pumping) return;
        _pumping = true;
        try
        {
            while (true)
            {
                T input;
                T? next;
                int flushes;
                lock (Gate)
                {
                    if (!_queue.TryPeek(out input)) return;
                    next = _queue.Count > 1 ? _queue.ElementAt(1) : null;
                    flushes = _flushes;
                }
                try
                {
                    var facts = await gather(input, next);
                    lock (Gate)
                    {
                        if (_flushes != flushes) continue;
                        // 調べている間に後の入力が並ぶことがある
                        next = _queue.Count > 1 ? _queue.ElementAt(1) : null;
                        _queue.Dequeue();
                        if (holds(input)) _holding--;
                        _processing = input;
                    }
                    process(input, next, facts);
                }
                catch (Exception ex)
                {
                    failed(ex, Flush());
                }
                finally
                {
                    lock (Gate) _processing = null;
                }
            }
        }
        finally
        {
            _pumping = false;
        }
    }
}
