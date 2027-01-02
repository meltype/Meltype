// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Ime;

namespace Meltype.Tests;

/// <summary>
/// 入力欄 1 つ分のミドルウェアの並び (<see cref="SessionPipeline{TTurn}.Runner"/>) が、出来事ごとに next を作り直さずに
/// 登録順に呼び、状態を持ち回し、入力欄どうしで混ざらないこと。
/// </summary>
public static class SessionPipelineTests
{
    /// <summary>ミドルウェアごとの状態 (処理した出来事の数)。</summary>
    private sealed class Trace
    {
        public int Turns { get; set; }
    }

    /// <summary>呼ばれたことを記録する。Stops なら next を呼ばずにそこで処理を終える。</summary>
    private sealed class Recording(List<string> calls, string name) : SessionMiddleware<Trace, int>
    {
        public bool Stops { get; set; }

        public override Trace Initial => new();

        public override (Trace State, TurnOutput Output) Handle(Trace state, int turn, Next<int> next)
        {
            state.Turns++;
            calls.Add($"{name}:{turn}");
            if (!Stops) next(turn);
            return (state, SessionCore.Pass);
        }
    }

    /// <summary>出来事を処理している途中で、同じ入力欄の並びにもう一度入る。</summary>
    private sealed class Reentering(List<string> calls, int reenter) : SessionMiddleware<Trace, int>
    {
        public SessionPipeline<int>.Runner? Runner { get; set; }

        public override Trace Initial => new();

        public override (Trace State, TurnOutput Output) Handle(Trace state, int turn, Next<int> next)
        {
            state.Turns++;
            calls.Add($"in:{turn}");
            if (turn == reenter) Runner!.Run(turn + 100);
            next(turn);
            return (state, SessionCore.Pass);
        }
    }

    private static TurnOutput Stop(int turn) => SessionCore.Pass;

    [Fact]
    public static void Runner_CallsMiddlewaresInOrderAndThenTheLast()
    {
        var calls = new List<string>();
        var last = new List<string>();
        var pipeline = new SessionPipeline<int>([new Recording(calls, "a"), new Recording(calls, "b")]);
        var runner = pipeline.CreateRunner(pipeline.NewStates(), turn => { last.Add($"last:{turn}"); return SessionCore.Pass; });

        runner.Run(7);

        Assert.Equal(["a:7", "b:7"], calls);
        Assert.Equal(["last:7"], last);
    }

    [Fact]
    public static void Runner_KeepsEachStateBetweenTurns()
    {
        var calls = new List<string>();
        var pipeline = new SessionPipeline<int>([new Recording(calls, "a"), new Recording(calls, "b")]);
        var states = pipeline.NewStates();
        var runner = pipeline.CreateRunner(states, Stop);

        runner.Run(1);
        runner.Run(2);
        runner.Run(3);

        Assert.Equal(["a:1", "b:1", "a:2", "b:2", "a:3", "b:3"], calls);
        // 状態はミドルウェアごとに持ち回る (1 つの出来事の処理で作った状態を、次の出来事に渡す)
        Assert.Equal(3, ((Trace)states[0]).Turns);
        Assert.Equal(3, ((Trace)states[1]).Turns);
    }

    [Fact]
    public static void Runner_StopsWhereAMiddlewareDoesNotCallNext()
    {
        var calls = new List<string>();
        var pipeline = new SessionPipeline<int>([new Recording(calls, "a") { Stops = true }, new Recording(calls, "b")]);
        var states = pipeline.NewStates();

        pipeline.CreateRunner(states, Stop).Run(5);

        Assert.Equal(["a:5"], calls);
        Assert.Equal(0, ((Trace)states[1]).Turns);
    }

    [Fact]
    public static void Runners_OfOnePipeline_DoNotShareStates()
    {
        var calls = new List<string>();
        var pipeline = new SessionPipeline<int>([new Recording(calls, "a")]);
        var first = pipeline.NewStates();
        var second = pipeline.NewStates();

        pipeline.CreateRunner(first, Stop).Run(1);
        pipeline.CreateRunner(second, Stop).Run(2);

        Assert.Equal(["a:1", "a:2"], calls);
        Assert.Equal(1, ((Trace)first[0]).Turns);
        Assert.Equal(1, ((Trace)second[0]).Turns);
    }

    [Fact]
    public static void Runner_HandlesBeingEnteredAgainMidTurn()
    {
        // 処理の途中でもう一度入っても、状態を渡して呼び直し、入り直したほうの処理を外側の処理と混ぜない
        var calls = new List<string>();
        var last = new List<string>();
        var reentering = new Reentering(calls, reenter: 1);
        var pipeline = new SessionPipeline<int>([reentering, new Recording(calls, "b")]);
        var states = pipeline.NewStates();
        var runner = pipeline.CreateRunner(states, turn => { last.Add($"last:{turn}"); return SessionCore.Pass; });
        reentering.Runner = runner;

        runner.Run(1);

        Assert.Equal(["in:1", "in:101", "b:101", "b:1"], calls);
        Assert.Equal(["last:101", "last:1"], last);
    }
}
