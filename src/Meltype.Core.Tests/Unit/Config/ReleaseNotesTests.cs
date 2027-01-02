// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;

namespace Meltype.Tests;

/// <summary>初めての起動で使い方を、更新したあとの初めての起動でリリースノートを一度だけ見せる (issue #1207)。</summary>
public static class ReleaseNotesTests
{
    [Fact]
    public static void StartupScreen_ShowsTheWelcomeOnceAndThenTheReleaseNotesOncePerVersion()
    {
        using var directory = new TempDirectory();
        Assert.Equal(StartupScreen.Welcome, Take(directory, "1.3.0"), "初めての起動では使い方を見せる");
        Assert.Equal(StartupScreen.None, Take(directory, "1.3.0"), "同じ版で起動し直したら何も見せない");
        Assert.Equal(StartupScreen.ReleaseNotes, Take(directory, "1.3.1"), "更新したあとの初めての起動でリリースノートを見せる");
        Assert.Equal(StartupScreen.None, Take(directory, "1.3.1"), "リリースノートは一度だけ見せる");
        Assert.Equal(StartupScreen.None, Take(directory, "1.3.2", autoShow: false), "設定で自動表示を OFF にしたら見せない");
        Assert.Equal(StartupScreen.None, Take(directory, "1.3.2"), "見せなくても、その版は見せたことにする");
        Assert.Equal(StartupScreen.None, Take(directory, "?"), "版が分からなければ見せない");

        Assert.True(new Settings().ShowReleaseNotesAfterUpdate, "標準では更新後に見せる");
    }

    static StartupScreen Take(TempDirectory directory, string version, bool autoShow = true) =>
        AppState.TakeStartupScreenOf(directory.Path, version, autoShow);

    [Fact]
    public static void ReleaseNotes_AreSplitIntoDecoratedLines()
    {
        const string markdown = """
            <p align="center"><img src="https://example.com/logo.png" alt="Meltype" width="480"></p>

            # Meltype v1.6.0

            説明の **強調** と `code` です。

            ## <img src="https://example.com/changed.svg" alt="変わったこと" width="480">

            - **項目** です (#1749)。
              - 入れ子です。
            - <img src="https://example.com/docs/images/tags/linux.svg" alt="Linux:" height="24"> **タグ** です。
            - [報告フォーム](https://example.com/report) から送れます。

            **Full Changelog**: https://example.com/compare
            """;

        var lines = ReleaseNotesMarkdown.Parse(markdown);

        var title = Find(lines, "Meltype v1.6.0");
        Assert.Equal(title, lines[0], "ロゴの HTML の行と、その後ろの空行は出さない");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Heading, title.Kind);
        Assert.Equal(1, title.HeadingLevel);

        var lead = Find(lines, "説明の 強調 と code です。");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Text, lead.Kind);
        Assert.Equal("説明の |強調| と |code| です。", string.Join("|", lead.Spans.Select(s => s.Text)));
        Assert.True(lead.Spans[1].Bold, "**強調** は太字");
        Assert.True(lead.Spans[3].Code, "`code` は等幅");

        var changed = Find(lines, "変わったこと");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Heading, changed.Kind);
        Assert.Equal(2, changed.HeadingLevel);

        var item = Find(lines, "項目 です (#1749)。");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Bullet, item.Kind);
        Assert.Equal(0, item.Indent);
        Assert.True(item.Spans[0].Bold, "箇条書きの中の **項目** は太字");

        var nested = Find(lines, "入れ子です。");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Bullet, nested.Kind);
        Assert.Equal(2, nested.Indent, "入れ子の字下げは残す");

        var tagged = Find(lines, "Linux タグ です。");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Bullet, tagged.Kind);
        Assert.Equal(new ReleaseNotesMarkdown.Span("Linux", Tag: ReleaseNotesMarkdown.OsTag.Linux), tagged.Spans[0], "OS のタグの画像は、: を外した名前のタグにする");
        Assert.True(tagged.Spans.Skip(1).All(span => span.Tag is null), "タグの後ろの文字はタグにしない");

        var link = Find(lines, "報告フォーム から送れます。");
        Assert.Equal(ReleaseNotesMarkdown.LineKind.Bullet, link.Kind);

        var changelog = Find(lines, "Full Changelog: https://example.com/compare");
        Assert.True(changelog.Spans[0].Bold, "**Full Changelog** は太字");

        static ReleaseNotesMarkdown.Line Find(IReadOnlyList<ReleaseNotesMarkdown.Line> lines, string text) =>
            lines.Single(line => Plain(line) == text);
        static string Plain(ReleaseNotesMarkdown.Line line) => string.Concat(line.Spans.Select(s => s.Text));
    }

    /// <summary>タグの画像を足して <see cref="ReleaseNotesMarkdown.OsTag"/> に足し忘れると、設定アプリではタグにならず文字のまま出る。</summary>
    [Fact]
    public static void EveryTagImage_IsAnOsTag()
    {
        var images = Directory.GetFiles(Path.Combine(RepositoryRoot(), "docs", "images", "tags"), "*.svg");
        Assert.NotEmpty(images);
        foreach (var name in images.Select(Path.GetFileName))
        {
            var line = ReleaseNotesMarkdown.Parse($"""- <img src="https://example.com/docs/images/tags/{name}" alt="OS:" height="24"> 項目""").Single();
            Assert.True(line.Spans[0].Tag is not null, $"{name} に合う OsTag が無い");
        }
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Meltype.sln"))) return directory.FullName;
        throw new InvalidOperationException("Meltype.sln のあるフォルダーが見つからない");
    }

    [Fact]
    public static void ReleaseUrls_PointToTheTagAndTheList()
    {
        Assert.Equal("https://github.com/meltype/Meltype/releases/tag/v1.3.1-pre.3", ProjectInfo.ReleaseUrl("1.3.1-pre.3"));
        Assert.Equal("https://github.com/meltype/Meltype/releases", ProjectInfo.ReleasesUrl);
        Assert.True(!new Settings().ToJson().Contains(nameof(AppState.ReleaseNotesShown)), "config.json には入れない");
    }
}
