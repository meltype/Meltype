// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import {
  extractAddedLines,
  findDuplicateKeys,
  isAdditionsOnlyDiff,
  isAutoResolvableDictFile,
  mergeMain,
  resolveConflictMarkers,
  validateResolvedDictionary,
} from "./dict-conflict.ts";

test("isAutoResolvableDictFile: words と special の手編集辞書のみ許可し *.generated.txt を除外する", () => {
  assert.equal(
    isAutoResolvableDictFile("dictionaries/words/general.txt"),
    true,
  );
  assert.equal(
    isAutoResolvableDictFile("dictionaries/special/zenzai-guesses-wrong.txt"),
    true,
  );
  assert.equal(
    isAutoResolvableDictFile("dictionaries/words/academic.generated.txt"),
    false,
  );
  assert.equal(
    isAutoResolvableDictFile("dictionaries/special/emoji-cldr.generated.txt"),
    false,
  );
  assert.equal(
    isAutoResolvableDictFile("dictionaries/engine/modern.txt"),
    false,
  );
  assert.equal(isAutoResolvableDictFile("src/Meltype.Core/Foo.cs"), false);
});

test("isAdditionsOnlyDiff: 行追加のみの差分を許可し、削除や変更を含む差分を拒否する", () => {
  const addOnly = [
    "diff --git a/dictionaries/words/general.txt b/dictionaries/words/general.txt",
    "--- a/dictionaries/words/general.txt",
    "+++ b/dictionaries/words/general.txt",
    "@@ -10,0 +11,2 @@",
    "+# 注記",
    "+新語\tCLASS NOUN\tREADING しんご",
  ].join("\n");
  assert.equal(isAdditionsOnlyDiff(addOnly), true);
  assert.deepEqual(extractAddedLines(addOnly), [
    "# 注記",
    "新語\tCLASS NOUN\tREADING しんご",
  ]);

  const modified = [
    "diff --git a/dictionaries/words/general.txt b/dictionaries/words/general.txt",
    "--- a/dictionaries/words/general.txt",
    "+++ b/dictionaries/words/general.txt",
    "@@ -10,1 +10,1 @@",
    "-旧語\tCLASS NOUN\tREADING きゅうご",
    "+新語\tCLASS NOUN\tREADING しんご",
  ].join("\n");
  assert.equal(isAdditionsOnlyDiff(modified), false);
});

test("findDuplicateKeys: main 側と PR 側で追加された表記または読みの重複を検出する", () => {
  const mainAdded = ["語A\tCLASS NOUN\tREADING ごえー"];
  const prNoOverlap = ["語B\tCLASS NOUN\tREADING ごびー"];
  const prSameSurface = ["語A\tCLASS NOUN\tREADING べつよみ"];
  const prSameReading = ["別語\tCLASS NOUN\tREADING ごえー"];

  assert.deepEqual(
    findDuplicateKeys("dictionaries/words/general.txt", mainAdded, prNoOverlap),
    [],
  );
  assert.deepEqual(
    findDuplicateKeys(
      "dictionaries/words/general.txt",
      mainAdded,
      prSameSurface,
    ),
    ["surface:語A"],
  );
  assert.deepEqual(
    findDuplicateKeys(
      "dictionaries/words/general.txt",
      mainAdded,
      prSameReading,
    ),
    ["reading:ごえー"],
  );
});

test("resolveConflictMarkers: コメントブロック＋エントリ行を両側とも保持して解消する", () => {
  const conflicted = [
    "既存語\tCLASS NOUN\tREADING きぞんご",
    "<<<<<<< HEAD",
    "# PR のコメント",
    "PR語\tCLASS NOUN\tREADING ぴーあーるご",
    "=======",
    "# main のコメント",
    "main語\tCLASS NOUN\tREADING めいんご",
    ">>>>>>> main",
    "",
  ].join("\n");

  const res = resolveConflictMarkers(conflicted);
  assert.equal(res.ok, true);
  if (res.ok) {
    assert.equal(res.blocks, 1);
    assert.equal(
      res.resolved,
      [
        "既存語\tCLASS NOUN\tREADING きぞんご",
        "# PR のコメント",
        "PR語\tCLASS NOUN\tREADING ぴーあーるご",
        "# main のコメント",
        "main語\tCLASS NOUN\tREADING めいんご",
        "",
      ].join("\n"),
    );
  }
});

test("resolveConflictMarkers: diff3 のベース区間が空でない場合は拒否する", () => {
  const conflicted = [
    "<<<<<<< HEAD",
    "語A\tCLASS NOUN\tREADING ごえー",
    "||||||| base",
    "元の行\tCLASS NOUN\tREADING もとのぎょう",
    "=======",
    "語B\tCLASS NOUN\tREADING ごびー",
    ">>>>>>> main",
    "",
  ].join("\n");
  const res = resolveConflictMarkers(conflicted);
  assert.equal(res.ok, false);
});

test("validateResolvedDictionary: 解消後の語辞書と special 辞書の構文を検証する", () => {
  const validWord =
    "# コメント\n新語\tCLASS NOUN\tSPELLING shingo RARE\tREADING しんご RARE\n";
  assert.deepEqual(
    validateResolvedDictionary("dictionaries/words/general.txt", validWord),
    [],
  );

  const brokenWord = "壊れた行\tCLASS UNKNOWN\tREADING abc\n";
  const errs = validateResolvedDictionary(
    "dictionaries/words/general.txt",
    brokenWord,
  );
  assert.equal(errs.length, 1);

  assert.deepEqual(
    validateResolvedDictionary(
      "dictionaries/special/treat-as-english.txt",
      "hello\nworld\n",
    ),
    [],
  );
});

test("mergeMain: 両側の追記は両方残し、main が直した行の隣への追記は自動で解消しない", () => {
  const resolve = (base: string, main: string, pr: string) => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dict-conflict-test-"));
    try {
      const git = (...args: string[]) =>
        execFileSync("git", args, { cwd: dir, encoding: "utf8" }).trim();
      const commit = (text: string) => {
        fs.writeFileSync(path.join(dir, "general.txt"), text);
        git("add", ".");
        git("commit", "--quiet", "-m", "test");
        return git("rev-parse", "HEAD");
      };
      git("init", "--quiet");
      git("config", "user.name", "test");
      git("config", "user.email", "test@example.com");
      git("config", "core.autocrlf", "false");
      const baseSha = commit(base);
      const mainSha = commit(main);
      git("checkout", "--quiet", "--detach", baseSha);
      commit(pr);
      assert.equal(mergeMain(dir, mainSha).ok, false);
      return resolveConflictMarkers(
        fs.readFileSync(path.join(dir, "general.txt"), "utf8"),
      );
    } finally {
      fs.rmSync(dir, { recursive: true, force: true });
    }
  };

  assert.deepEqual(resolve("a\nb\n", "a\nb\nmain\n", "a\nb\npr\n"), {
    ok: true,
    resolved: "a\nb\npr\nmain\n",
    blocks: 1,
  });
  assert.equal(resolve("a\nb\n", "a\nb2\n", "a\nb\npr\n").ok, false);
});
