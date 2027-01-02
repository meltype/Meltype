// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;

namespace Meltype.Windows.Tests;

public sealed class CompositionWindowTests
{
    [Fact]
    public void CandidateIndexAt_PredictionList_Unselected_HitsEachRow()
    {
        // listTop = 40 (描画は listTop - 2 = 38 から)、rowHeight = 24、予測候補 3 件 (未選択: selectedIndex = -1)
        Assert.Equal(-1, CompositionWindow.CandidateIndexAt(37, 40, 24, 3, -1));
        Assert.Equal(0, CompositionWindow.CandidateIndexAt(38, 40, 24, 3, -1));
        Assert.Equal(0, CompositionWindow.CandidateIndexAt(61, 40, 24, 3, -1));
        Assert.Equal(1, CompositionWindow.CandidateIndexAt(62, 40, 24, 3, -1));
        Assert.Equal(2, CompositionWindow.CandidateIndexAt(109, 40, 24, 3, -1));
        Assert.Equal(-1, CompositionWindow.CandidateIndexAt(110, 40, 24, 3, -1));
    }

    [Fact]
    public void CandidateIndexAt_SecondPage_ReturnsOffsetIndex()
    {
        // 12 件で 10 番目 (index 9) を選択中: 2 ページ目は 9, 10, 11 の 3 行
        Assert.Equal(9, CompositionWindow.CandidateIndexAt(38, 40, 24, 12, 9));
        Assert.Equal(10, CompositionWindow.CandidateIndexAt(62, 40, 24, 12, 9));
        Assert.Equal(11, CompositionWindow.CandidateIndexAt(86, 40, 24, 12, 9));
        Assert.Equal(-1, CompositionWindow.CandidateIndexAt(110, 40, 24, 12, 9));
    }

    [Fact]
    public void CandidateIndexAt_EmptyList_ReturnsMinusOne()
    {
        Assert.Equal(-1, CompositionWindow.CandidateIndexAt(50, 40, 24, 0, -1));
    }
}
