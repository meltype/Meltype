// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import assert from "node:assert/strict";
import { test } from "node:test";
import { dateInJapan, removeEnded } from "./remove-ended-events.ts";

const events = `# --- COMITIA ---
こみけ\tC109\t2026-12-29\t2026-12-31\tKEEP
こみてぃあ comitia\tCOMITIA159\t2027-03-14\t2027-03-14
こみてぃあ comitia\tCOMITIA160\t2027-05-23\t2027-05-23
`;

test("最終日までは残し、翌日に消す", () => {
  assert.deepEqual(removeEnded(events, "2027-03-14"), {
    text: events,
    removed: [],
  });
  assert.deepEqual(removeEnded(events, "2027-03-15"), {
    text: events.replace(/^.*COMITIA159.*\n/m, ""),
    removed: ["COMITIA159"],
  });
});

test("KEEP の回とコメントは、終わっても残す", () => {
  const { text } = removeEnded(events, "2030-01-01");
  assert.equal(text, events.split("\n").slice(0, 2).join("\n") + "\n");
});

test("日付は日本時間で数える", () => {
  assert.equal(dateInJapan(new Date("2027-03-14T14:59:00Z")), "2027-03-14");
  assert.equal(dateInJapan(new Date("2027-03-14T15:00:00Z")), "2027-03-15");
});
