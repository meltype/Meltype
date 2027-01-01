// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using Meltype.Composition;

namespace Meltype.Ime;

/// <summary>
/// キー入力層 (<see cref="KeyInput"/>) より前の段の、出来事 1 つ分の入力。フロントが送った出来事 (生の打鍵を含む) をそのまま持つ。
/// ミドルウェアは with で書き換えて次のミドルウェアに渡す。層の後ろの段の入力は <see cref="Turn"/>。
/// </summary>
internal sealed record RawTurn(ImeEvent Event, SessionCore Core)
{
    /// <summary>この入力欄を受け持つか。</summary>
    public bool Active { get; init; }

    /// <summary>押したキーを正規化したもの (<see cref="Features.KeyNormalization"/>)。キーを押した出来事でなければ null。</summary>
    public SessionKey? Key { get; init; }
}

/// <summary>
/// 押したキーを正規化したもの。Key は CapsLock を反映したキー、Vk は正規化した仮想キーコード。
/// </summary>
internal sealed record SessionKey(ImeKey Key, int Vk)
{
    public bool Modifier => Key.Ctrl || Key.Alt || Key.Command;
}

/// <summary>
/// 出来事を処理した結果。SwitchedFromJapanese は、入力モードを明示的に切り替えたときの切り替える前の表示するモード (日本語なら true。切り替えていなければ null)。
/// </summary>
internal sealed record TurnOutput(SessionResult Result, bool? SwitchedFromJapanese = null)
{
    public static implicit operator TurnOutput(SessionResult result) => new(result);
}

internal delegate TurnOutput Next<TTurn>(TTurn turn);

/// <summary>型を消したミドルウェア。パイプラインだけが使う。ミドルウェアは <see cref="SessionMiddleware{TState, TTurn}"/> を継承する。</summary>
internal interface ISessionMiddleware<TTurn>
{
    object Initial { get; }

    (object State, TurnOutput Output) Handle(object state, TTurn turn, Next<TTurn> next);
}

/// <summary>
/// ミドルウェア。next を呼ぶと次のミドルウェアに処理を渡し、呼ばなければそこで処理を終える。TTurn は段の入力 (<see cref="RawTurn"/> か <see cref="Turn"/>)。
/// 状態は自分の型 TState だけを受け取り、新しい状態を返す。クラスはフィールドを持たない (1 つのインスタンスをすべての入力欄で共有する)。
/// 1 つの出来事の間だけ使う値は、next の呼び出しをまたぐローカル変数で持つ。
/// </summary>
internal abstract class SessionMiddleware<TState, TTurn> : ISessionMiddleware<TTurn> where TState : class
{
    public abstract TState Initial { get; }

    public abstract (TState State, TurnOutput Output) Handle(TState state, TTurn turn, Next<TTurn> next);

    object ISessionMiddleware<TTurn>.Initial => Initial;

    // パイプラインは i 番目のミドルウェアに i 番目の状態だけを渡すので、キャストは外れない
    (object State, TurnOutput Output) ISessionMiddleware<TTurn>.Handle(object state, TTurn turn, Next<TTurn> next) => Handle((TState)state, turn, next);
}

/// <summary>状態を持たないミドルウェアの状態。</summary>
internal sealed record NoState
{
    public static readonly NoState Instance = new();
}

/// <summary>状態を持たないミドルウェア。</summary>
internal abstract class StatelessMiddleware<TTurn> : SessionMiddleware<NoState, TTurn>
{
    public sealed override NoState Initial => NoState.Instance;

    public sealed override (NoState State, TurnOutput Output) Handle(NoState state, TTurn turn, Next<TTurn> next) => (state, Handle(turn, next));

    public abstract TurnOutput Handle(TTurn turn, Next<TTurn> next);
}

/// <summary>1 つの段のミドルウェアを登録順に呼び出す。最後のミドルウェアが next を呼んだら、last (段の後ろ) を呼ぶ。</summary>
internal sealed class SessionPipeline<TTurn>
{
    // プライマリコンストラクターの引数は readonly でないフィールドになるので、static でプロセス中で共有するパイプラインは readonly のフィールドに持つ (SharedStateTests)
    private readonly ImmutableArray<ISessionMiddleware<TTurn>> middlewares;

    public SessionPipeline(ImmutableArray<ISessionMiddleware<TTurn>> middlewares) => this.middlewares = middlewares;

    /// <summary>入力欄 1 つ分の、ミドルウェアの状態の配列 (ミドルウェアと同じ並び)。</summary>
    public object[] NewStates() => [.. middlewares.Select(m => m.Initial)];

    /// <summary>
    /// 入力欄 1 つ分の、ミドルウェアを next でつないだ並び。next を作り直すと 1 出来事でミドルウェアの数だけ入れ物を作るので、
    /// 入力欄を作るときに 1 回だけ作り、出来事ごとに使い回す。
    /// </summary>
    public Runner CreateRunner(object[] states, Next<TTurn> last) => new(this, states, last);

    internal sealed class Runner(SessionPipeline<TTurn> pipeline, object[] states, Next<TTurn> last)
    {
        // i 番目から後ろを処理する next。最後は last (段の後ろ) を呼ぶ
        private readonly Next<TTurn>[] chain = Chain(pipeline, states, last);

        // 出来事を処理している途中か
        private bool running;

        public TurnOutput Run(TTurn turn)
        {
            // 処理している途中でもう一度入った。つないだ並びは状態の配列を共有するので、同じ並びを入れ子にせず、
            // 状態を渡して呼び直す (ミドルウェアが出来事の処理の中で同じ入力欄に出来事を流したとき)
            if (running) return pipeline.Run(states, turn, last);
            running = true;
            try { return chain[0](turn); }
            finally { running = false; }
        }

        private static Next<TTurn>[] Chain(SessionPipeline<TTurn> pipeline, object[] states, Next<TTurn> last)
        {
            var chain = new Next<TTurn>[pipeline.middlewares.Length + 1];
            chain[^1] = last;
            for (var i = chain.Length - 2; i >= 0; i--) chain[i] = Bind(pipeline, states, chain, i);
            return chain;
        }

        private static Next<TTurn> Bind(SessionPipeline<TTurn> pipeline, object[] states, Next<TTurn>[] chain, int i) => turn =>
        {
            var (state, output) = pipeline.middlewares[i].Handle(states[i], turn, chain[i + 1]);
            states[i] = state;
            return output;
        };
    }

    private TurnOutput Run(object[] states, TTurn turn, Next<TTurn> last) => Run(states, 0, turn, last);

    private TurnOutput Run(object[] states, int i, TTurn turn, Next<TTurn> last)
    {
        if (i == middlewares.Length) return last(turn);
        var (state, output) = middlewares[i].Handle(states[i], turn, t => Run(states, i + 1, t, last));
        states[i] = state;
        return output;
    }
}
