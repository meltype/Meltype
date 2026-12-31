// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
  type Issue,
  checkDictionary,
  sortWordDictionary,
} from "./check-dictionaries.ts";

const messages = (problems: Issue[]): string[] =>
  problems.map((p) => `${p.line}: ${p.message}`);

test("english-even-if-romaji: 複数の語を置いた行でも、語ごとに重複を見る", () => {
  const { errors, warnings } = checkDictionary(
    "english-even-if-romaji.txt",
    "open close\nopen # 注記\nclosed\n",
  );
  assert.deepEqual(errors, []);
  assert.deepEqual(messages(warnings), ["2: 「open」が 1 行目と重複"]);
});

test("english-even-if-romaji: 同じ行を 2 度置くと語ごとに警告", () => {
  const { warnings } = checkDictionary(
    "english-even-if-romaji.txt",
    "feature\nfeature\n",
  );
  assert.deepEqual(messages(warnings), ["2: 1 行目と同じ行"]);
});

test("ふつうの辞書は行全体で重複を見て、行末の # はコメント", () => {
  const { errors, warnings } = checkDictionary(
    "treat-as-english.txt",
    "hello world # 注記\nhello world\nhello\n",
  );
  assert.deepEqual(errors, []);
  assert.deepEqual(messages(warnings), ["2: 1 行目と同じ行"]);
});

test("空白を含むパスに置いても辞書を検査する", () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "check dictionaries "));
  try {
    fs.mkdirSync(path.join(dir, "tools"));
    fs.mkdirSync(path.join(dir, "dictionaries", "special"), {
      recursive: true,
    });
    fs.copyFileSync(
      fileURLToPath(new URL("./check-dictionaries.ts", import.meta.url)),
      path.join(dir, "tools", "check-dictionaries.ts"),
    );
    fs.writeFileSync(
      path.join(dir, "dictionaries", "special", "english-even-if-romaji.txt"),
      "ab\n",
    );
    const run = spawnSync(
      process.execPath,
      [path.join(dir, "tools", "check-dictionaries.ts")],
      { encoding: "utf8" },
    );
    assert.equal(run.status, 1, run.stdout + run.stderr);
    assert.match(run.stdout, /辞書の形式: 1 ファイル、エラー 1、/);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("シンボリックリンク経由で起動しても辞書を検査する", () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), "check-dictionaries-"));
  try {
    fs.mkdirSync(path.join(dir, "tools"));
    fs.mkdirSync(path.join(dir, "dictionaries", "special"), {
      recursive: true,
    });
    fs.copyFileSync(
      fileURLToPath(new URL("./check-dictionaries.ts", import.meta.url)),
      path.join(dir, "tools", "check-dictionaries.ts"),
    );
    fs.writeFileSync(
      path.join(dir, "dictionaries", "special", "english-even-if-romaji.txt"),
      "ab\n",
    );
    fs.symlinkSync(
      path.join(dir, "tools", "check-dictionaries.ts"),
      path.join(dir, "link.ts"),
    );
    const run = spawnSync(process.execPath, [path.join(dir, "link.ts")], {
      encoding: "utf8",
    });
    assert.equal(run.status, 1, run.stdout + run.stderr);
    assert.match(run.stdout, /辞書の形式: 1 ファイル、エラー 1、/);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

test("english-even-if-romaji / english: 大文字小文字だけ違う語は、Core と同じく同じ語の重複として警告", () => {
  assert.deepEqual(
    checkDictionary("english-even-if-romaji.txt", "open\nOpen\n"),
    {
      errors: [],
      warnings: [{ line: 2, message: "「open」が 1 行目と重複" }],
    },
  );
  assert.deepEqual(checkDictionary("treat-as-english.txt", "hello\nHello\n"), {
    errors: [],
    warnings: [{ line: 2, message: "「hello」が 1 行目と重複" }],
  });
});

test("contexts: : の前後の空白は問わない (Core は最初の : で分ける)", () => {
  const { errors } = checkDictionary(
    "contexts.txt",
    "あつい 暑い :気温\nあつい 暑い: 天気\nあつい 暑い:夏\nあつい　暑い\t:\t季節\n",
  );
  assert.deepEqual(errors, []);
});

test("contexts: 読み・候補・手がかりが揃わない行はエラー", () => {
  const { errors } = checkDictionary(
    "contexts.txt",
    "あつい 暑い 気温\nあつい : 気温\nあつい 暑い 熱い : 気温\nあつい 暑い :\n",
  );
  assert.deepEqual(messages(errors), [
    "1: 「読み 候補 : 手がかり …」の形でない",
    "2: 候補が無い",
    "3: 候補は 1 つだけ",
    "4: 手がかりが無い",
  ]);
});

test("english / english-even-if-romaji: 全角空白は区切りでない (Core は全角空白で繋がった語を捨てる)", () => {
  assert.deepEqual(
    messages(checkDictionary("treat-as-english.txt", "hello　world\n").errors),
    ["1: 「hello　world」が英字の語でない"],
  );
  assert.deepEqual(
    messages(
      checkDictionary("english-even-if-romaji.txt", "open　close\n").errors,
    ),
    ["1: 「open　close」が 3 文字以上の英字の語でない"],
  );
});

test("english-even-if-romaji: , は Core と同じく区切りで、語ごとに重複を見る", () => {
  const { errors, warnings } = checkDictionary(
    "english-even-if-romaji.txt",
    "open,close\nclose\n",
  );
  assert.deepEqual(errors, []);
  assert.deepEqual(messages(warnings), ["2: 「close」が 1 行目と重複"]);
});

test("起動したファイルの実体のパスを調べられないときは、検査せずにエラーで終わる", () => {
  // process.argv[1] を存在しないパスにして読み込み、起動判定ができない状況を作る
  const script = fileURLToPath(
    new URL("./check-dictionaries.ts", import.meta.url),
  );
  const missing = path.join(
    os.tmpdir(),
    "check-dictionaries-missing",
    "check-dictionaries.ts",
  );
  const code = `process.argv[1] = ${JSON.stringify(missing)}; await import(${JSON.stringify(pathToFileURL(script).href)});`;
  const run = spawnSync(process.execPath, ["--input-type=module", "-e", code], {
    encoding: "utf8",
  });
  assert.equal(run.status, 1, run.stdout + run.stderr);
  assert.match(run.stderr, /起動したファイル .* の実体のパスを調べられない/);
});

test("chemical-compounds: カタカナだけの名前は読みと一致させる (食い違っていると打っても引けない)", () => {
  const line = (reading: string, name: string): string =>
    `${reading}\t${name}\tC6H12\tMW\thttps://pubchem.ncbi.nlm.nih.gov/compound/8078\n`;
  assert.deepEqual(
    checkDictionary(
      "chemical-compounds.txt",
      line("しくろへきせん", "シクロヘキセン"),
    ),
    { errors: [], warnings: [] },
  );
  assert.deepEqual(
    messages(
      checkDictionary("chemical-compounds.txt", line("1へきてん", "1-ヘキセン"))
        .errors,
    ),
    ["1: 名前「1-ヘキセン」の読みは「1へきせん」"],
  );
  // 漢字を含む名前は、読みを機械的に作れないので検査しない。
  assert.deepEqual(
    checkDictionary(
      "chemical-compounds.txt",
      line("ふたるさんじめちる", "フタル酸ジメチル"),
    ),
    { errors: [], warnings: [] },
  );
});

test("sortWordDictionary: セクション単位でコメントブロック付きのエントリを表記順にソートする", () => {
  const input = [
    "# ファイル先頭のコメント",
    "",
    "# === セクション1 ===",
    "# Beta の注記",
    "Beta\tCLASS PROPER_NOUN\tREADING べーた",
    "Alpha\tCLASS PROPER_NOUN\tREADING あるふぁ",
    "",
    "Delta\tCLASS NOUN\tREADING でるた",
    "# Gamma の注記",
    "Gamma\tCLASS NOUN\tREADING がんま",
    "",
  ].join("\n");
  const expected = [
    "# ファイル先頭のコメント",
    "",
    "# === セクション1 ===",
    "Alpha\tCLASS PROPER_NOUN\tREADING あるふぁ",
    "# Beta の注記",
    "Beta\tCLASS PROPER_NOUN\tREADING べーた",
    "",
    "Delta\tCLASS NOUN\tREADING でるた",
    "# Gamma の注記",
    "Gamma\tCLASS NOUN\tREADING がんま",
    "",
  ].join("\n");
  assert.equal(sortWordDictionary(input), expected);
});
