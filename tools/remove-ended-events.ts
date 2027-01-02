// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
//
// 催しの日程 (dictionaries/special/events.txt) から、最終日の翌日 (日本時間) を過ぎた回の行を消す。KEEP を付けた回とコメントは残す。
// .github/workflows/ended-events.yml が毎日実行し、消した行があれば Pull Request を出す。
//   node tools/remove-ended-events.ts
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

/** 日本時間の日付 (yyyy-MM-dd)。 */
export const dateInJapan = (now: Date): string =>
  new Date(now.getTime() + 9 * 60 * 60 * 1000).toISOString().slice(0, 10);

/** text から、today (yyyy-MM-dd) より前に終わった回を除いたものと、除いた回の名前。 */
export function removeEnded(
  text: string,
  today: string,
): { text: string; removed: string[] } {
  const removed: string[] = [];
  const kept = text.split("\n").filter((line) => {
    if (line.startsWith("#")) return true;
    const [, name, , end, keep] = line.split("\t");
    if (!name || !end || keep === "KEEP" || today <= end.trim()) return true;
    removed.push(name);
    return false;
  });
  return { text: kept.join("\n"), removed };
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const file = fileURLToPath(
    new URL("../dictionaries/special/events.txt", import.meta.url),
  );
  const { text, removed } = removeEnded(
    readFileSync(file, "utf8"),
    dateInJapan(new Date()),
  );
  if (removed.length > 0) writeFileSync(file, text);
  for (const name of removed) console.log(`- ${name}`);
}
