// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Xunit;

namespace Meltype.Tests;

public sealed class CompositionWindowTests
{
    [Fact]
    public void CandidateIndexAt_ReturnsPredictionIndexForClickWithinRow()
    {
        using var window = new CompositionWindow();
        var view = new CompositionView("きょう", ["きょう"], 0, false, "", null, -1,
            Predictions: ["今日", "京", "教"], SelectedPrediction: 0);
        window.ShowView(view, new Point(0, 0));

        // 1行目と2行目のクリック位置を確認する
        int? firstIndex = null;
        int? secondIndex = null;
        for (var y = 0; y < window.Height; y++)
        {
            var idx = window.CandidateIndexAt(new Point(20, y));
            if (idx == 0 && firstIndex is null) firstIndex = y;
            if (idx == 1 && secondIndex is null) secondIndex = y;
        }

        Assert.NotNull(firstIndex);
        Assert.NotNull(secondIndex);
        Assert.True(secondIndex > firstIndex);
        Assert.Null(window.CandidateIndexAt(new Point(20, 0)));
        Assert.Null(window.CandidateIndexAt(new Point(20, window.Height - 1)));
    }
}
