// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
//
// 国立天文台 暦計算室の「二十四節気・雑節 長期版」から、二十四節気と夏の土用の入りの日付の表 dictionaries/special/solar-terms.generated.txt を作る
// (とうじ → 冬至まであと10日 の候補)。Meltype は使うときにネットにつながず、作った表を同梱する。
// 太陽の位置を短い近似式で計算すると、日付の変わり目に近い年 (2031 年の立冬など) で 1 日ずれるので、天文台の日付をそのまま使う。
// 表は数十年分あるので、リリースごとに作り直さなくてよい。
//   node tools/make-solar-terms.ts
import { writeFileSync } from "node:fs";
import path from "node:path";
import { setTimeout } from "node:timers/promises";
import { fileURLToPath } from "node:url";

const source =
  "https://eco.mtk.nao.ac.jp/cgi-bin/koyomi/cande/phenomena_sy.cgi";
const firstYear = 2026;
// 旧暦の行事に使う .NET の JapaneseLunisolarCalendar が 2050 年 1 月で終わるので、そろえる
const lastYear = 2049;
// 二十四節気 (15 度ごと) と、夏の土用の入り (117 度)
const longitudes = [...Array.from({ length: 24 }, (_, i) => i * 15), 117].sort(
  (a, b) => a - b,
);

const dates = new Map<number, string[]>(longitudes.map((l) => [l, []]));
for (let year = firstYear; year <= lastYear; year++) {
  const response = await fetch(source, {
    method: "POST",
    // 50 は二十四節気、51 は雑節
    body: new URLSearchParams([
      ["year", String(year)],
      ["lst", "9"],
      ["phenom", "50"],
      ["phenom", "51"],
      ["cal", "0"],
      ["jg", "2"],
      ["dtm", "0"],
      ["body", "0"],
      ["body", "1"],
      ["coord", "1"],
      ["figure", "0"],
    ]),
  });
  if (!response.ok) throw new Error(`${source}: HTTP ${response.status}`);
  const text = new TextDecoder("euc-jp")
    .decode(await response.arrayBuffer())
    .replace(/<[^>]*>/g, " ");
  const found = new Map<number, string>();
  // 2027/01/05   23:10   太陽   二十四節気      小寒(黄経285°)
  for (const [, y, m, d, longitude] of text.matchAll(
    /(\d{4})\/(\d{2})\/(\d{2})\s+\d{2}:\d{2}\s+太陽\s+(?:二十四節気|雑節)\s+[^\s(]+\(黄経(\d+)/g,
  )) {
    if (Number(y) === year) found.set(Number(longitude), `${y}-${m}-${d}`);
  }
  for (const [longitude, list] of dates) {
    const date = found.get(longitude);
    if (!date) throw new Error(`${year} 年の黄経 ${longitude} 度の日付が無い`);
    list.push(date);
  }
  // 天文台のサーバーに続けて負荷をかけない
  await setTimeout(2000);
}

const lines = [
  "# Meltype 二十四節気と夏の土用の入りの日付 (日本時間)",
  `# 国立天文台 暦計算室 (${source}) の ${firstYear}〜${lastYear} 年の値から tools/make-solar-terms.ts で作成。手で直さず、スクリプトを流して作り直す。`,
  "# 形式: 太陽の黄経 (度。0 が春分)<Tab>日付 (空白区切り)",
  ...[...dates].map(([longitude, list]) => `${longitude}\t${list.join(" ")}`),
];
const out = path.join(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "dictionaries",
  "special",
  "solar-terms.generated.txt",
);
writeFileSync(out, `${lines.join("\n")}\n`);
console.log(
  `dictionaries/special/solar-terms.generated.txt を作りました (${firstYear}〜${lastYear} 年)`,
);
