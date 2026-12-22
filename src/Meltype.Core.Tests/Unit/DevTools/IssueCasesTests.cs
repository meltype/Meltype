// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Tests;

public static class IssueCasesTests
{
    [Fact]
    public static void ReadCases_DirectoryReadsTsvFilesInPathOrderAndKeepsDuplicates()
    {
        using var directory = new TempDirectory();
        var cases = directory.Path;
        Directory.CreateDirectory(Path.Combine(cases, "nested"));
        File.WriteAllText(Path.Combine(cases, "b.tsv"), "same\tanswer\n");
        File.WriteAllText(Path.Combine(cases, "nested", "a.tsv"), "same\tanswer\nlater\tsecond\n");
        File.WriteAllText(Path.Combine(cases, "ignored.txt"), "ignored\tcase\n");

        Assert.Equal(
            [("same", "answer"), ("same", "answer"), ("later", "second")],
            Checks.ReadCases(cases));
    }

    [Fact]
    public static void ReadCases_FilePreservesExistingSingleFileBehavior()
    {
        using var directory = new TempDirectory();
        var file = directory.Write("cases.tsv", "  typed \t expected  \n");

        Assert.Equal([("typed", "expected")], Checks.ReadCases(file));
    }
}
