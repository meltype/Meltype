// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Ime;
using Meltype.Libraries.CodeText;

namespace Meltype.Tests;

public static class DocumentTitleTests
{
    [Theory]
    [InlineData(".md .markdown .mdx .mdc .mkd .mkdn .mdown .markdn .mdwn .mdtxt .mdtext .qmd .rmd .mdoc .markdoc .livemd")]
    [InlineData(".txt .text .rst .adoc .asciidoc .org .tex .ltx .typ .textile .wiki .mediawiki .srt .vtt .MD")]
    public static void DocumentExtensions(string extensions)
    {
        foreach (var extension in extensions.Split(' '))
            Assert.True(LineContext.IsDocumentTitle($"page{extension} - site - Visual Studio Code"), extension);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("● my notes.md - site - Visual Studio Code")]
    [InlineData("README.md (Working Tree) - site - Visual Studio Code")]
    [InlineData("2026 - notes.md - site - Visual Studio Code")] // ファイル名に区切りと同じ「 - 」がある
    [InlineData("*C:\\work.d\\notes.txt - Notepad++")]
    [InlineData("notes.md + (~/site) - VIM")]
    [InlineData("vim notes.md")]
    [InlineData("notes (1).md - site - Visual Studio Code")]
    [InlineData("notes.md - a – b - Visual Studio Code")] // フォルダーの名前が「a – b」
    [InlineData("a – b.md - site - Visual Studio Code")]
    [InlineData("Meltype.Core – README.md [docs]")] // JetBrains の IDE と Zed はプロジェクトの名前が先
    [InlineData("Meltype.Core — README.md")]
    [InlineData("README - site - Visual Studio Code")]
    [InlineData("● LICENSE - site - Visual Studio Code")]
    [InlineData("COMMIT_EDITMSG (~/site/.git) - VIM")]
    [InlineData("Meltype.Core – README")]
    public static void DocumentFile(string title) => Assert.True(LineContext.IsDocumentTitle(title));

    [Theory]
    // フォルダーの名前・ファイル名の途中にある文章の拡張子で、コードのファイルを文章とみなしていた (#3712)
    [InlineData("main.ts - example.org - Visual Studio Code")]
    [InlineData("main.ts - notes.md - Visual Studio Code")]
    [InlineData("example.org — main.ts")]
    [InlineData("main.ts (~/example.org) - GVIM")]
    [InlineData("main.ts (example.org) - Sublime Text")]
    [InlineData("site – main.ts [example.org]")]
    [InlineData("a.md.ts - site - Visual Studio Code")]
    [InlineData("example.org/main.ts - site - Visual Studio Code")]
    [InlineData("example.org – main.ts")]
    [InlineData("main.ts - README - Visual Studio Code")]
    [InlineData("README.ts - site - Visual Studio Code")]
    [InlineData("LICENSE-check - site - Visual Studio Code")]
    [InlineData("Makefile - site - Visual Studio Code")]
    [InlineData("Dockerfile - site - Visual Studio Code")]
    [InlineData("Untitled-1 - site - Visual Studio Code")]
    [InlineData("page.foo - site - Visual Studio Code")]
    [InlineData("Windows PowerShell")]
    [InlineData("")]
    public static void NotDocumentFile(string title) => Assert.False(LineContext.IsDocumentTitle(title));

    [Theory]
    [InlineData("page.html - site - Visual Studio Code", Markup.Html)]
    [InlineData("● App.tsx - site - Visual Studio Code", Markup.Jsx)]
    [InlineData("site – App.jsx [src]", Markup.Jsx)]
    [InlineData("App.tsx.snap - site - Visual Studio Code", null)]
    [InlineData("main.ts - page.html - Visual Studio Code", null)]
    [InlineData("page.vue - site - Visual Studio Code", null)]
    [InlineData("", null)]
    public static void MarkupFile(string title, object? expected) => Assert.Equal((Markup?)expected, LineContext.MarkupOf(title));
}
