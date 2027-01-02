// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import assert from "node:assert/strict";
import { test } from "node:test";
import {
  buildDictReport,
  findPrByHead,
  hasConversionCaseTsv,
  hasValidModeratorApproval,
  hiraganaToRomaji,
  isDictOnlyFiles,
  parseDictReport,
  parseWordEntryLine,
  prActionRequiredAfterCore,
  renderDictReviewComment,
} from "./dict-review.ts";
import { codeCell } from "./markdown.ts";

test("isDictOnlyFiles: dictionaries/ と ConversionCases/ のみの変更を判定する", () => {
  assert.equal(isDictOnlyFiles([]), false);
  assert.equal(isDictOnlyFiles(["dictionaries/words/general.txt"]), true);
  assert.equal(
    isDictOnlyFiles([
      "dictionaries/words/general.txt",
      "src/Meltype.Core.Tests/Typing/ConversionCases/new-word.tsv",
    ]),
    true,
  );
  assert.equal(
    isDictOnlyFiles([
      "dictionaries/words/general.txt",
      "src/Meltype.Core/Foo.cs",
    ]),
    false,
  );
});

test("hasConversionCaseTsv: ConversionCases 配下の TSV の有無を判定する", () => {
  assert.equal(
    hasConversionCaseTsv([
      "src/Meltype.Core.Tests/Typing/ConversionCases/foo.tsv",
    ]),
    true,
  );
  assert.equal(hasConversionCaseTsv(["dictionaries/words/general.txt"]), false);
});

test("parseWordEntryLine: 語辞書の行から表記・読み・綴りとフラグを抽出する", () => {
  const entry = parseWordEntryLine(
    "dictionaries/words/general.txt",
    "Meltype\tCLASS PROPER_NOUN\tSPELLING meltype RARE\tREADING めるたいぷ\tREADING めるた SHORTENED",
  );
  assert.deepEqual(entry, {
    file: "dictionaries/words/general.txt",
    surface: "Meltype",
    spellings: [{ text: "meltype", rare: true }],
    readings: [
      { text: "めるたいぷ", rare: false, shortened: false, misspelled: false },
      { text: "めるた", rare: false, shortened: true, misspelled: false },
    ],
  });
  assert.equal(
    parseWordEntryLine("dictionaries/words/general.txt", "# コメント"),
    null,
  );
});

test("hiraganaToRomaji: 促音・撥音・拗音を含む読みをローマ字に変換する", () => {
  assert.equal(hiraganaToRomaji("しゃおみ"), "shaomi");
  assert.equal(hiraganaToRomaji("きって"), "kitte");
  assert.equal(hiraganaToRomaji("かんい"), "kanni");
  assert.equal(hiraganaToRomaji("にほん"), "nihonn");
});

test("buildDictReport: RARE要確認・置き場所提案・TSV ひな形を生成する", () => {
  const entries = [
    {
      file: "dictionaries/words/general.txt",
      surface: "競プロ",
      readings: [
        {
          text: "きょうぷろ",
          rare: false,
          shortened: false,
          misspelled: false,
        },
      ],
      spellings: [{ text: "doha", rare: false }],
    },
    {
      file: "dictionaries/words/general.txt",
      surface: "鯖主",
      readings: [
        { text: "さばぬし", rare: false, shortened: false, misspelled: false },
      ],
      spellings: [],
    },
  ];

  const baseMeasurements = [
    {
      file: "dictionaries/words/general.txt",
      surface: "競プロ",
      readings: [
        {
          reading: "きょうぷろ",
          engineFirst: "今日プロ",
          engineCandidates: ["今日プロ"],
          zenzaiFirst: "今日プロ",
          zenzaiError: null,
        },
      ],
      spellings: [
        {
          spelling: "doha",
          typed: "doha",
          committed: "どは",
          converted: "どは",
        },
      ],
    },
    {
      file: "dictionaries/words/general.txt",
      surface: "鯖主",
      readings: [
        {
          reading: "さばぬし",
          engineFirst: "鯖主",
          engineCandidates: ["鯖主"],
          zenzaiFirst: "サバ主",
          zenzaiError: null,
        },
      ],
      spellings: [],
    },
  ];

  const prMeasurements = [
    {
      file: "dictionaries/words/general.txt",
      surface: "競プロ",
      readings: [
        {
          reading: "きょうぷろ",
          engineFirst: "競プロ",
          engineCandidates: ["競プロ", "今日プロ"],
          zenzaiFirst: "競プロ",
          zenzaiError: null,
        },
      ],
      spellings: [
        {
          spelling: "doha",
          typed: "doha",
          committed: "doha",
          converted: "doha",
        },
      ],
    },
    {
      file: "dictionaries/words/general.txt",
      surface: "鯖主",
      readings: [
        {
          reading: "さばぬし",
          engineFirst: "鯖主",
          engineCandidates: ["鯖主"],
          zenzaiFirst: "鯖主",
          zenzaiError: null,
        },
      ],
      spellings: [],
    },
  ];

  const report = buildDictReport({
    changedFiles: ["dictionaries/words/general.txt"],
    entries,
    baseMeasurements,
    prMeasurements,
  });

  assert.equal(report.dictOnly, true);
  assert.equal(report.hasTsv, false);
  assert.equal(report.rareWarnings.length, 2);
  assert.equal(report.rareWarnings[0]?.kind, "reading");
  assert.equal(report.rareWarnings[1]?.kind, "spelling");
  assert.equal(report.placementSuggestions.length, 1);
  assert.equal(
    report.placementSuggestions[0]?.target,
    "dictionaries/special/zenzai-guesses-wrong.txt",
  );
  assert.deepEqual(report.tsvTemplate, ["kyoupuro\t競プロ", "sabanusi\t鯖主"]);

  const md = renderDictReviewComment(report);
  assert.match(md, /<!-- meltype-bot --><!-- dict-review -->/);
  assert.match(md, /RARE要確認/);
  assert.ok(
    md.includes(codeCell("dictionaries/special/zenzai-guesses-wrong.txt")),
  );
  assert.match(md, /kyoupuro\t競プロ/);
});

const emptyReport = {
  dictOnly: true,
  hasTsv: false,
  beforeAfter: [],
  rareWarnings: [],
  placementSuggestions: [],
  tsvTemplate: [],
};

test("parseDictReport: 形の違う Artifact は使わない", () => {
  assert.deepEqual(parseDictReport(JSON.stringify(emptyReport)), emptyReport);
  assert.throws(() => parseDictReport("{}"));
  assert.throws(() =>
    parseDictReport(JSON.stringify({ ...emptyReport, tsvTemplate: [1] })),
  );
  // Artifact に PR の番号を書いても受け取らない
  assert.ok(
    !(
      "prNumber" in
      parseDictReport(JSON.stringify({ ...emptyReport, prNumber: 1 }))
    ),
  );
});

test("findPrByHead: 計測したコミットが今の HEAD の、main 向けの PR だけを選ぶ", () => {
  const pr = (number: number, sha: string, ref = "main") => ({
    number,
    head: { sha },
    base: { ref },
  });
  assert.equal(findPrByHead([pr(1, "a"), pr(2, "b")], "b"), 2);
  assert.equal(findPrByHead([pr(1, "a")], "old"), null);
  assert.equal(findPrByHead([pr(1, "a", "other"), pr(2, "a")], "a"), 2);
  assert.equal(findPrByHead([pr(1, "a"), pr(2, "a")], "a"), null);
});

test("renderDictReviewComment: 語に ``` や改行があっても、TSV 案のコードブロックから出ない", () => {
  const md = renderDictReviewComment({
    ...emptyReport,
    tsvTemplate: ["a\t```\n@someone [x](https://example.com)", "b\t語"],
  });
  const lines = md.split("\n");
  const open = lines.indexOf("````tsv");
  assert.ok(open > 0);
  assert.equal(lines[open + 1], "a\t``` @someone [x](https://example.com)");
  assert.equal(lines[open + 3], "````");
});

test("hasValidModeratorApproval: 最新 SHA へのモデレーターまたはメンテナー承認を検証する", () => {
  const moderators = new Set(["dict-mod"]);
  assert.equal(
    hasValidModeratorApproval(
      [
        {
          user: { login: "dict-mod" },
          state: "APPROVED",
          commit_id: "sha-new",
          author_association: "CONTRIBUTOR",
        },
      ],
      "sha-new",
      moderators,
    ),
    true,
  );
  // 古い SHA への承認は無効
  assert.equal(
    hasValidModeratorApproval(
      [
        {
          user: { login: "dict-mod" },
          state: "APPROVED",
          commit_id: "sha-old",
          author_association: "CONTRIBUTOR",
        },
      ],
      "sha-new",
      moderators,
    ),
    false,
  );
  // 同じモデレーターが後で CHANGES_REQUESTED を出したら無効
  assert.equal(
    hasValidModeratorApproval(
      [
        {
          user: { login: "dict-mod" },
          state: "APPROVED",
          commit_id: "sha-new",
          author_association: "CONTRIBUTOR",
        },
        {
          user: { login: "dict-mod" },
          state: "CHANGES_REQUESTED",
          commit_id: "sha-new",
          author_association: "CONTRIBUTOR",
        },
      ],
      "sha-new",
      moderators,
    ),
    false,
  );
});

test("prActionRequiredAfterCore: 辞書の失敗で付けた PR要対応だけを外し、手で付けたものは残す", () => {
  assert.equal(prActionRequiredAfterCore(new Set(), true), true);
  for (const label of ["辞書形式エラー", "精度低下"])
    assert.equal(
      prActionRequiredAfterCore(new Set(["PR要対応", label]), false),
      false,
    );
  assert.equal(prActionRequiredAfterCore(new Set(["PR要対応"]), false), null);
});
