// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Rewriting;

/// <summary>書き換えの規則に渡す文節の種類。</summary>
internal enum RewriteClauseKind { Japanese, English }

/// <summary>書き換えの規則に渡す、変換エンジンが返した文節。Text は変換した文字、Reading はかなの読み。</summary>
internal readonly record struct RewriteClause(RewriteClauseKind Kind, string Text, string Reading);

/// <summary>
/// 書き換えの案: 文節の並びの Start から Count 文節を 1 文節にする。Texts は書き換えた形の候補 (先頭が書き換えた形。1 つ以上)。
/// 文節の数が変わる・別の文節に置き換わることがある (敬語の定型句)。
/// 書き換えた文節は 1 つのまとまりで、区切りを動かしたり読み直したりしない。候補で元の文字に戻すか、書き換えたまま確定する。
/// </summary>
internal sealed record Rewrite(int Start, int Count, IReadOnlyList<string> Texts);

/// <summary>
/// 書き換えた文節。Original は書き換える前の文節 (書き換えていなければ 1 つで、Texts はその文節のまま)。
/// 書き換えた形は先頭の候補で、元の文字を後ろの候補に残す (<see cref="Candidates"/>)。
/// </summary>
internal sealed record Rewritten(IReadOnlyList<RewriteClause> Original, IReadOnlyList<string> Texts)
{
    public string Text => Texts[0];

    /// <summary>候補の頭: 書き換えた形、元の文字。</summary>
    public IReadOnlyList<string> Candidates => [.. Texts.Append(string.Concat(Original.Select(c => c.Text))).Distinct()];
}

/// <summary>
/// 変換した文を、ユーザーの選んだ文体に書き換える規則。見せ方の規則 (Meltype.Notation) と違い、書き換えた形は候補から元に戻せる。書き換えた形は学習しない。
/// 一度に使うのは 1 つ (Conversion の ConversionEnv.Rewriter)。書き換えても読みは元のままなので、別の規則を続けて当てると、読みから作る規則が前の書き換えを消す。
/// </summary>
internal interface IRewriter
{
    /// <summary>文節の並び clauses と、その前に確定した文字 before から、書き換えの案を返す。案どうしは重ならない。</summary>
    IEnumerable<Rewrite> Propose(IReadOnlyList<RewriteClause> clauses, string? before);
}

/// <summary><see cref="IRewriter"/> の案を当てる処理。元の文節を持つ・元の文字を候補に残すのは、規則ごとに書かずここだけで行う。</summary>
internal static class RewriterExtensions
{
    /// <summary>clauses に rewriter の案を当てた並び。案の Count が 1 未満・並びの外・ほかの案と重なるなら例外にする。</summary>
    public static IReadOnlyList<Rewritten> Rewrite(this IRewriter rewriter, IReadOnlyList<RewriteClause> clauses, string? before)
    {
        var rewrites = rewriter.Propose(clauses, before).OrderBy(r => r.Start).ToList();
        for (var i = 0; i < rewrites.Count; i++)
        {
            var rewrite = rewrites[i];
            if (rewrite.Count < 1 || rewrite.Texts.Count == 0 || rewrite.Start < 0 || rewrite.Start + rewrite.Count > clauses.Count)
                throw new InvalidOperationException($"書き換えの案が文節の並びの外か、書き換えた形が無い: {rewrite}");
            if (i > 0 && rewrites[i - 1].Start + rewrites[i - 1].Count > rewrite.Start)
                throw new InvalidOperationException($"書き換えの案が重なる: {rewrites[i - 1]} と {rewrite}");
        }
        var result = new List<Rewritten>(clauses.Count);
        var next = 0;
        for (var i = 0; i < clauses.Count;)
        {
            if (next < rewrites.Count && rewrites[next].Start == i)
            {
                var rewrite = rewrites[next++];
                result.Add(new Rewritten([.. clauses.Skip(i).Take(rewrite.Count)], rewrite.Texts));
                i += rewrite.Count;
            }
            else
            {
                result.Add(new Rewritten([clauses[i]], [clauses[i].Text]));
                i++;
            }
        }
        return result;
    }
}
