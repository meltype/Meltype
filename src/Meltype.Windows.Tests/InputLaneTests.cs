// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Keyboard;

namespace Meltype.Tests;

/// <summary>入力欄を調べている間に来た入力の順番 (打鍵が追い越したり消えたりしない)。</summary>
public class InputLaneTests
{
    /// <summary>UI スレッドの代わりに、頼まれた順に手で実行する。</summary>
    private sealed class Pumped : SynchronizationContext
    {
        private readonly Queue<Action> _actions = new();
        public override void Post(SendOrPostCallback d, object? state) { lock (_actions) _actions.Enqueue(() => d(state)); }

        public void Run()
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                while (true)
                {
                    Action action;
                    lock (_actions) if (!_actions.TryDequeue(out action!)) return;
                    action();
                }
            }
            finally { SetSynchronizationContext(previous); }
        }
    }

    // 大文字はキー (後の入力を待たせる)、小文字は知らせ (待たせない)
    private readonly Pumped _ui = new();
    private readonly List<string> _processed = [];
    private readonly List<char?> _next = [];
    private readonly List<char> _failedPending = [];
    private readonly Dictionary<char, TaskCompletionSource<int>> _surveys = [];
    private readonly InputLane<char, int> _lane;

    public InputLaneTests() => _lane = new(
        action => { _ui.Post(_ => action(), null); return true; },
        char.IsUpper,
        (input, _) => _surveys.TryGetValue(input, out var survey) ? survey.Task : Task.FromResult(0),
        (input, next, facts) =>
        {
            _processed.Add($"{input}{facts}");
            _next.Add(next);
        },
        (_, pending) => _failedPending.AddRange(pending));

    private TaskCompletionSource<int> Survey(char input) => _surveys[input] = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool Holding() { lock (_lane.Gate) return _lane.Holding; }

    [Fact]
    public void LaterInputsWaitBehindTheOneBeingSurveyed()
    {
        var survey = Survey('K');
        _lane.Enqueue('K');
        _ui.Run();
        _lane.Enqueue('A');
        _ui.Run();
        Assert.Empty(_processed);
        Assert.True(Holding());

        survey.SetResult(7);
        _ui.Run();
        Assert.Equal(["K7", "A0"], _processed);
        // 調べている間に並んだ入力も、処理するときには次の入力として見える
        Assert.Equal(['A', null], _next);
        Assert.False(Holding());
    }

    [Fact]
    public void NoticesDoNotHoldLaterInputs()
    {
        Survey('c');
        _lane.Enqueue('c');
        _ui.Run();
        Assert.False(Holding());
    }

    [Fact]
    public void FlushWhileSurveyingReturnsEveryInputInOrderAndProcessesNone()
    {
        // 調べている間に別のウィンドウに移った: 調べていた入力も含めて、来た順にアプリに通す
        var survey = Survey('K');
        _lane.Enqueue('K');
        _ui.Run();
        _lane.Enqueue('A');
        Assert.Equal(['K', 'A'], _lane.Flush());

        survey.SetResult(7);
        _lane.Enqueue('B');
        _ui.Run();
        Assert.Equal(["B0"], _processed);
    }

    [Fact]
    public void FailedSurveyHandsBackTheInputAndTheLaneKeepsWorking()
    {
        var survey = Survey('K');
        _lane.Enqueue('K');
        _lane.Enqueue('A');
        _ui.Run();
        survey.SetException(new InvalidOperationException());
        _ui.Run();
        Assert.Equal(['K', 'A'], _failedPending);
        Assert.False(Holding());

        _lane.Enqueue('B');
        _ui.Run();
        Assert.Equal(["B0"], _processed);
    }
}
