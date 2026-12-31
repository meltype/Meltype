// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
import assert from "node:assert/strict";
import test from "node:test";
import { labelFromTitle } from "./title-label.ts";

test("Issue 題名の先頭タグに対応するラベルを返す", () => {
  const cases: [string, string][] = [
    ["[不具合] 入力できない", "bug"],
    ["[誤判定] nihongo", "誤判定"],
    ["[提案] コマンドの改善", "提案"],
    ["[機能提案] 設定項目", "提案"],
    ["[改善提案] 候補一覧", "提案"],
    ["[辞書] 語の追加", "辞書"],
    ["[TODO] 後で対応", "TODO"],
  ];
  for (const [title, expected] of cases) {
    assert.equal(labelFromTitle(title), expected, title);
  }
});

test("先頭タグではない・対応表にないタグはラベルを返さない", () => {
  assert.equal(labelFromTitle("入力できない [不具合]"), null);
  assert.equal(labelFromTitle("[相談] 仕様を決めたい"), null);
  assert.equal(labelFromTitle("[要望] 半角スペースの追加"), null);
  assert.equal(labelFromTitle("タグなし"), null);
  assert.equal(labelFromTitle("[constructor] 題名"), null);
});
