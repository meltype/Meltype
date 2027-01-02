// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
//
// 辞書 PR 専用 自動診断パイプライン & 状態ラベル・モデレーター自動マージキュー投入。
//
// 1. 計測側 (core.yml・read-only):
//    node bots/github/dict-review.ts extract <base> <head> <entries.json>
//    node bots/github/dict-review.ts build-report <entries.json> <base-measure.json> <pr-measure.json> <report.json>
//
// 2. 報告・ラベル・自動マージキュー側 (dict-review.yml・main のコードのみ実行):
//    node bots/github/dict-review.ts process [report.json]
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import * as v from "valibot";
import { cell, codeCell } from "./markdown.ts";

const api = process.env.GITHUB_API_URL ?? "https://api.github.com";
const graphqlUrl =
  process.env.GITHUB_GRAPHQL_URL ?? "https://api.github.com/graphql";
const repo = process.env.GITHUB_REPOSITORY;
const self = fileURLToPath(import.meta.url);

export const DictReviewMarker = "<!-- meltype-bot --><!-- dict-review -->";
export const Labels = {
  dictOnly: "辞書のみ",
  rareCheck: "RARE要確認",
  waitingReview: "レビュー待ち",
  dictFormatError: "辞書形式エラー",
  accuracyRegression: "精度低下",
  prActionRequired: "PR要対応",
  conflict: "コンフリクト",
  prLimit: "PR上限超過",
} as const;

const MaintainerAssociations = new Set(["OWNER", "MEMBER", "COLLABORATOR"]);
const ContainsJapanese = /[\u3040-\u309F\u30A0-\u30FF\u4E00-\u9FFF]/;

// ---- 型定義 ----

export interface DictReadingInput {
  text: string;
  rare: boolean;
  shortened: boolean;
  misspelled: boolean;
}

export interface DictSpellingInput {
  text: string;
  rare: boolean;
}

export interface DictEntryInput {
  file: string;
  surface: string;
  readings: DictReadingInput[];
  spellings: DictSpellingInput[];
}

const ReadingMeasurementSchema = v.object({
  reading: v.string(),
  engineFirst: v.string(),
  engineCandidates: v.array(v.string()),
  zenzaiFirst: v.nullable(v.string()),
  zenzaiError: v.nullable(v.string()),
});

const SpellingMeasurementSchema = v.object({
  spelling: v.string(),
  typed: v.string(),
  committed: v.string(),
  converted: v.nullable(v.string()),
});

const EntryMeasurementSchema = v.object({
  file: v.string(),
  surface: v.string(),
  readings: v.array(ReadingMeasurementSchema),
  spellings: v.array(SpellingMeasurementSchema),
});

const MeasurementFileSchema = v.object({
  entries: v.array(EntryMeasurementSchema),
});

export type EntryMeasurement = v.InferOutput<typeof EntryMeasurementSchema>;

export interface BeforeAfterRow {
  file: string;
  surface: string;
  reading: string;
  baseEngine: string;
  prEngine: string;
  prZenzai: string;
}

export interface RareWarning {
  file: string;
  surface: string;
  kind: "reading" | "spelling";
  input: string;
  baseOutput: string;
  reason: string;
}

export interface PlacementSuggestion {
  file: string;
  surface: string;
  reading: string;
  baseEngine: string;
  baseZenzai: string;
  target: string;
}

export interface DictReport {
  dictOnly: boolean;
  hasTsv: boolean;
  beforeAfter: BeforeAfterRow[];
  rareWarnings: RareWarning[];
  placementSuggestions: PlacementSuggestion[];
  tsvTemplate: string[];
}

// 報告する側が受け取る Artifact は、PR のコードが動く core.yml が作る。形を確かめてから使い、対象の PR を決めるのには使わない。
const DictReportSchema: v.GenericSchema<unknown, DictReport> = v.object({
  dictOnly: v.boolean(),
  hasTsv: v.boolean(),
  beforeAfter: v.array(
    v.object({
      file: v.string(),
      surface: v.string(),
      reading: v.string(),
      baseEngine: v.string(),
      prEngine: v.string(),
      prZenzai: v.string(),
    }),
  ),
  rareWarnings: v.array(
    v.object({
      file: v.string(),
      surface: v.string(),
      kind: v.picklist(["reading", "spelling"]),
      input: v.string(),
      baseOutput: v.string(),
      reason: v.string(),
    }),
  ),
  placementSuggestions: v.array(
    v.object({
      file: v.string(),
      surface: v.string(),
      reading: v.string(),
      baseEngine: v.string(),
      baseZenzai: v.string(),
      target: v.string(),
    }),
  ),
  tsvTemplate: v.array(v.string()),
});

export const parseDictReport = (json: string): DictReport =>
  v.parse(DictReportSchema, JSON.parse(json));

// ---- 純粋関数: 辞書判定・パース・診断・整形 ----

/** 変更ファイル一覧がすべて辞書または ConversionCases TSV のみか。 */
export function isDictOnlyFiles(files: readonly string[]): boolean {
  if (files.length === 0) return false;
  return files.every(
    (f) =>
      f.startsWith("dictionaries/") ||
      f.startsWith("src/Meltype.Core.Tests/Typing/ConversionCases/"),
  );
}

/** 変更ファイル一覧に ConversionCases の TSV が含まれているか。 */
export function hasConversionCaseTsv(files: readonly string[]): boolean {
  return files.some(
    (f) =>
      f.startsWith("src/Meltype.Core.Tests/Typing/ConversionCases/") &&
      f.endsWith(".tsv"),
  );
}

/** 語の辞書 (words/*.txt・special/*.txt の語辞書行) の 1 行をパースする。 */
export function parseWordEntryLine(
  file: string,
  rawLine: string,
): DictEntryInput | null {
  const line = rawLine.replace(/\r$/, "").trim();
  if (!line || (line.startsWith("#") && !line.includes("\tCLASS ")))
    return null;
  const fields = line.split("\t");
  if (fields.length < 2 || !fields[0]) return null;
  const surface = fields[0];
  let hasClass = false;
  const readings: DictReadingInput[] = [];
  const spellings: DictSpellingInput[] = [];

  for (const field of fields.slice(1)) {
    const parts = field.split(" ").filter(Boolean);
    if (parts.length < 2) continue;
    const [kind, value, ...flags] = parts as [string, string, ...string[]];
    if (kind === "CLASS") {
      hasClass = true;
    } else if (kind === "READING") {
      readings.push({
        text: value,
        rare: flags.includes("RARE"),
        shortened: flags.includes("SHORTENED"),
        misspelled: flags.includes("MISSPELLED"),
      });
    } else if (kind === "SPELLING") {
      spellings.push({
        text: value,
        rare: flags.includes("RARE"),
      });
    }
  }
  if (!hasClass) return null;
  return { file, surface, readings, spellings };
}

/** ひらがなを TSV ひな形用の標準的なローマ字キー列に変換する。 */
export function hiraganaToRomaji(kana: string): string {
  const digraphs: Record<string, string> = {
    きゃ: "kya",
    きゅ: "kyu",
    きょ: "kyo",
    しゃ: "sha",
    しゅ: "shu",
    しょ: "sho",
    ちゃ: "cha",
    ちゅ: "chu",
    ちょ: "cho",
    にゃ: "nya",
    にゅ: "nyu",
    にょ: "nyo",
    ひゃ: "hya",
    ひゅ: "hyu",
    ひょ: "hyo",
    みゃ: "mya",
    みゅ: "myu",
    みょ: "myo",
    りゃ: "rya",
    りゅ: "ryu",
    りょ: "ryo",
    ぎゃ: "gya",
    ぎゅ: "gyu",
    ぎょ: "gyo",
    じゃ: "ja",
    じゅ: "ju",
    じょ: "jo",
    びゃ: "bya",
    びゅ: "byu",
    びょ: "byo",
    ぴゃ: "pya",
    ぴゅ: "pyu",
    ぴょ: "pyo",
    ふぁ: "fa",
    ふぃ: "fi",
    ふぇ: "fe",
    ふぉ: "fo",
    てぃ: "thi",
    でぃ: "dhi",
    ちぇ: "che",
    しぇ: "she",
    じぇ: "je",
    うぃ: "wi",
    うぇ: "we",
    うぉ: "who",
    ヴぁ: "va",
    ヴぃ: "vi",
    ヴぇ: "ve",
    ヴぉ: "vo",
    ゔぁ: "va",
    ゔぃ: "vi",
    ゔぇ: "ve",
    ゔぉ: "vo",
  };
  const singles: Record<string, string> = {
    あ: "a",
    い: "i",
    う: "u",
    え: "e",
    お: "o",
    か: "ka",
    き: "ki",
    く: "ku",
    け: "ke",
    こ: "ko",
    さ: "sa",
    し: "si",
    す: "su",
    せ: "se",
    そ: "so",
    た: "ta",
    ち: "ti",
    つ: "tu",
    て: "te",
    と: "to",
    な: "na",
    に: "ni",
    ぬ: "nu",
    ね: "ne",
    の: "no",
    は: "ha",
    ひ: "hi",
    ふ: "hu",
    へ: "he",
    ほ: "ho",
    ま: "ma",
    み: "mi",
    む: "mu",
    め: "me",
    も: "mo",
    や: "ya",
    ゆ: "yu",
    よ: "yo",
    ら: "ra",
    り: "ri",
    る: "ru",
    れ: "re",
    ろ: "ro",
    わ: "wa",
    を: "wo",
    が: "ga",
    ぎ: "gi",
    ぐ: "gu",
    げ: "ge",
    ご: "go",
    ざ: "za",
    じ: "zi",
    ず: "zu",
    ぜ: "ze",
    ぞ: "zo",
    だ: "da",
    ぢ: "di",
    づ: "du",
    で: "de",
    ど: "do",
    ば: "ba",
    び: "bi",
    ぶ: "bu",
    べ: "be",
    ぼ: "bo",
    ぱ: "pa",
    ぴ: "pi",
    ぷ: "pu",
    ぺ: "pe",
    ぽ: "po",
    ぁ: "la",
    ぃ: "li",
    ぅ: "lu",
    ぇ: "le",
    ぉ: "lo",
    ゃ: "lya",
    ゅ: "lyu",
    ょ: "lyo",
    っ: "ltu",
    ゔ: "vu",
    ー: "-",
  };

  let out = "";
  for (let i = 0; i < kana.length; i++) {
    const ch = kana[i]!;
    const next = kana[i + 1];
    if (ch === "っ" && next) {
      const nextPair = kana.slice(i + 1, i + 3);
      const rom = digraphs[nextPair] ?? singles[next];
      if (rom && /^[bcdfghjklmpqrstvwxyz]/.test(rom)) {
        out += rom[0];
        continue;
      }
    }
    if (ch === "ん") {
      // 次が母音・な行・や行、または末尾なら nn にして曖昧さを防ぐ
      const needsDouble = !next || /^[あいうえおなにぬねのやゆよん]/.test(next);
      out += needsDouble ? "nn" : "n";
      continue;
    }
    if (next) {
      const pair = ch + next;
      if (digraphs[pair]) {
        out += digraphs[pair];
        i++;
        continue;
      }
    }
    out += singles[ch] ?? ch;
  }
  return out;
}

/** ベース側・PR 側の計測結果から診断レポートを生成する。 */
export function buildDictReport(params: {
  changedFiles: readonly string[];
  entries: readonly DictEntryInput[];
  baseMeasurements: readonly EntryMeasurement[];
  prMeasurements: readonly EntryMeasurement[];
}): DictReport {
  const beforeAfter: BeforeAfterRow[] = [];
  const rareWarnings: RareWarning[] = [];
  const placementSuggestions: PlacementSuggestion[] = [];
  const tsvTemplate: string[] = [];

  for (let i = 0; i < params.entries.length; i++) {
    const entry = params.entries[i]!;
    const base = params.baseMeasurements[i];
    const pr = params.prMeasurements[i];

    for (let rIdx = 0; rIdx < entry.readings.length; rIdx++) {
      const rInput = entry.readings[rIdx]!;
      const baseR = base?.readings[rIdx];
      const prR = pr?.readings[rIdx];

      const baseEngine = baseR?.engineFirst ?? "(計測なし)";
      const prEngine = prR?.engineFirst ?? "(計測なし)";
      const prZenzai =
        prR?.zenzaiFirst ??
        (prR?.zenzaiError ? `(エラー: ${prR.zenzaiError})` : "(Zenzai なし)");

      beforeAfter.push({
        file: entry.file,
        surface: entry.surface,
        reading: rInput.text,
        baseEngine,
        prEngine,
        prZenzai,
      });

      // RARE 要確認チェック (READING)
      if (!rInput.rare && !rInput.shortened && !rInput.misspelled) {
        if (
          baseR?.engineFirst &&
          baseR.engineFirst !== rInput.text &&
          baseR.engineFirst !== entry.surface
        ) {
          rareWarnings.push({
            file: entry.file,
            surface: entry.surface,
            kind: "reading",
            input: rInput.text,
            baseOutput: baseR.engineFirst,
            reason: `ベース側ですでに別の語「${baseR.engineFirst}」が第 1 候補になっています（RARE の付与を検討してください）`,
          });
        }
      }

      // 置き場所の提案 (dictionaries/words/*.txt → zenzai-guesses-wrong.txt)
      if (
        entry.file.startsWith("dictionaries/words/") &&
        baseR?.engineFirst === entry.surface &&
        baseR?.zenzaiFirst &&
        baseR.zenzaiFirst !== entry.surface
      ) {
        placementSuggestions.push({
          file: entry.file,
          surface: entry.surface,
          reading: rInput.text,
          baseEngine: baseR.engineFirst,
          baseZenzai: baseR.zenzaiFirst,
          target: "dictionaries/special/zenzai-guesses-wrong.txt",
        });
      }
    }

    // RARE 要確認チェック (SPELLING)
    for (let sIdx = 0; sIdx < entry.spellings.length; sIdx++) {
      const sInput = entry.spellings[sIdx]!;
      const baseS = base?.spellings[sIdx];
      if (!sInput.rare && baseS) {
        const out = baseS.converted ?? baseS.committed;
        if (ContainsJapanese.test(out)) {
          rareWarnings.push({
            file: entry.file,
            surface: entry.surface,
            kind: "spelling",
            input: sInput.text,
            baseOutput: out,
            reason: `ベース側で日本語のローマ字「${out}」として変換されています（SPELLING に RARE の付与を検討してください）`,
          });
        }
      }
    }

    // TSV ひな形生成
    const primaryReading =
      entry.readings.find((r) => !r.rare && !r.shortened && !r.misspelled) ??
      entry.readings[0];
    if (primaryReading) {
      tsvTemplate.push(
        `${hiraganaToRomaji(primaryReading.text)}\t${entry.surface}`,
      );
    } else if (entry.spellings[0]) {
      tsvTemplate.push(
        `${entry.spellings[0].text.toLowerCase()}\t${entry.surface}`,
      );
    }
  }

  const hasTsv = hasConversionCaseTsv(params.changedFiles);
  return {
    dictOnly: isDictOnlyFiles(params.changedFiles),
    hasTsv,
    beforeAfter,
    rareWarnings,
    placementSuggestions,
    tsvTemplate: hasTsv ? [] : tsvTemplate,
  };
}

/** 診断レポートから PR コメント用の Markdown を生成する。 */
export function renderDictReviewComment(report: DictReport): string {
  const lines: string[] = [DictReviewMarker, "## 辞書 PR 自動診断レポート", ""];

  if (report.beforeAfter.length > 0) {
    lines.push(
      "### Before / After 変換表",
      "",
      "| 語 | 読み | main (Engine) | PR (Engine) | PR (Zenzai) |",
      "|---|---|---|---|---|",
    );
    for (const row of report.beforeAfter.slice(0, 100)) {
      lines.push(
        `| ${cell(row.surface)} | ${codeCell(row.reading)} | ${cell(row.baseEngine)} | ${cell(row.prEngine)} | ${cell(row.prZenzai)} |`,
      );
    }
    if (report.beforeAfter.length > 100) {
      lines.push("", `…ほか ${report.beforeAfter.length - 100} 件`);
    }
    lines.push("");
  } else {
    lines.push("新しく追加された語辞書エントリは検出されませんでした。", "");
  }

  if (report.rareWarnings.length > 0) {
    lines.push("### ⚠️ `RARE要確認` 警告", "");
    for (const w of report.rareWarnings) {
      lines.push(
        `- ${codeCell(w.file)} **${cell(w.surface)}** (${w.kind === "reading" ? "READING" : "SPELLING"} ${codeCell(w.input)}): ${cell(w.reason)}`,
      );
    }
    lines.push("");
  }

  if (report.placementSuggestions.length > 0) {
    lines.push("### 💡 置き場所の提案", "");
    for (const s of report.placementSuggestions) {
      lines.push(
        `- ${codeCell(s.file)} **${cell(s.surface)}** (${codeCell(s.reading)}): ベース側 Engine 単体ではすでに ${codeCell(s.baseEngine)} が第 1 候補で、Zenzai のみ ${codeCell(s.baseZenzai)} になっています。${codeCell(s.target)} への配置を検討してください。`,
      );
    }
    lines.push("");
  }

  if (!report.hasTsv && report.tsvTemplate.length > 0) {
    // 語に ` や改行があっても、コードブロックの外に出さない
    const tsv = report.tsvTemplate.map((l) => l.replace(/[\r\n]+/g, " "));
    const longest = Math.max(
      0,
      ...tsv.flatMap((l) => (l.match(/`+/g) ?? []).map((run) => run.length)),
    );
    const fence = "`".repeat(Math.max(3, longest + 1));
    lines.push(
      "### 📝 ConversionCases TSV が含まれていません",
      "",
      "`src/Meltype.Core.Tests/Typing/ConversionCases/` にテスト用の TSV を追加してください。",
      "",
      "<details>",
      "<summary>そのまま貼れる TSV 案（クリックで展開）</summary>",
      "",
      `${fence}tsv`,
      ...tsv,
      fence,
      "",
      "</details>",
      "",
    );
  }

  return lines.join("\n").trimEnd();
}

/**
 * 計測したコミット headSha が今の HEAD の、main 向けの PR の番号。無い (計測の後に push された) か、1 つに決まらなければ null。
 * fork の PR では workflow_run.pull_requests が空なので、HEAD だけで探す。
 */
export function findPrByHead(
  openPrs: readonly {
    number: number;
    head: { sha: string };
    base: { ref: string };
  }[],
  headSha: string,
): number | null {
  const found = openPrs.filter(
    (p) => p.head.sha === headSha && p.base.ref === "main",
  );
  return found.length === 1 ? found[0]!.number : null;
}

/**
 * core の結果から「PR要対応」を付ける (true)・外す (false)・変えない (null) を決める。
 * 外すのは、「辞書形式エラー」「精度低下」が付いていて直ったときだけ。メンテナーが手で付けたものは残す (labels は同期する前のラベル)。
 */
export function prActionRequiredAfterCore(
  labels: ReadonlySet<string>,
  dictFailed: boolean,
): boolean | null {
  if (dictFailed) return true;
  const causedByDict =
    labels.has(Labels.dictFormatError) || labels.has(Labels.accuracyRegression);
  return causedByDict ? false : null;
}

/** Phase 2 自動マージキュー投入の承認判定（純粋関数）。 */
export function hasValidModeratorApproval(
  reviews: readonly {
    user: { login: string } | null;
    state: string;
    commit_id: string | null;
    author_association: string;
  }[],
  headSha: string,
  moderators: ReadonlySet<string>,
): boolean {
  // 同一レビュアーの最新レビューだけを有効にする
  const latestByUser = new Map<
    string,
    { state: string; commit_id: string | null; trusted: boolean }
  >();
  for (const r of reviews) {
    const login = r.user?.login;
    if (!login) continue;
    if (
      r.state !== "APPROVED" &&
      r.state !== "CHANGES_REQUESTED" &&
      r.state !== "DISMISSED"
    )
      continue;
    const trusted =
      MaintainerAssociations.has(r.author_association) ||
      moderators.has(login.toLowerCase());
    latestByUser.set(login.toLowerCase(), {
      state: r.state,
      commit_id: r.commit_id,
      trusted,
    });
  }

  let approved = false;
  for (const entry of latestByUser.values()) {
    if (!entry.trusted) continue;
    if (entry.state === "CHANGES_REQUESTED") return false;
    if (entry.state === "APPROVED" && entry.commit_id === headSha) {
      approved = true;
    }
  }
  return approved;
}

// ---- git diff 抽出 (core.yml) ----

function extractEntriesFromDiff(
  baseSha: string,
  headSha: string,
): DictEntryInput[] {
  const files = execFileSync(
    "git",
    [
      "diff",
      "--name-only",
      baseSha,
      headSha,
      "--",
      "dictionaries/words",
      "dictionaries/special",
    ],
    { encoding: "utf8", maxBuffer: 64 << 20 },
  )
    .split("\n")
    .map((s) => s.trim())
    .filter((f) => f.endsWith(".txt") && !f.endsWith(".generated.txt"));

  const entries: DictEntryInput[] = [];
  for (const file of files) {
    const diff = execFileSync(
      "git",
      ["diff", "-U0", baseSha, headSha, "--", file],
      { encoding: "utf8", maxBuffer: 64 << 20 },
    );
    let inHunk = false;
    for (const line of diff.split("\n")) {
      if (line.startsWith("@@ ")) {
        inHunk = true;
        continue;
      }
      if (!inHunk) continue;
      if (line.startsWith("+") && !line.startsWith("+++")) {
        const parsed = parseWordEntryLine(file, line.slice(1));
        if (parsed) entries.push(parsed);
      }
    }
  }
  return entries;
}

// ---- GitHub API 連携 (dict-review.yml) ----

async function gh(
  method: string,
  url: string,
  body?: unknown,
): Promise<unknown> {
  const response = await fetch(`${api}/repos/${repo}${url}`, {
    method,
    headers: {
      Authorization: `Bearer ${process.env.GITHUB_TOKEN}`,
      Accept: "application/vnd.github+json",
      "User-Agent": "meltype-bot",
      ...(body ? { "Content-Type": "application/json" } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  if (response.status === 204) return null;
  if (!response.ok)
    throw new Error(
      `${method} ${url}: ${response.status} ${await response.text()}`,
    );
  return response.json();
}

async function graphql(query: string, variables: Record<string, unknown>) {
  const response = await fetch(graphqlUrl, {
    method: "POST",
    headers: {
      Authorization: `Bearer ${process.env.GITHUB_TOKEN}`,
      Accept: "application/vnd.github+json",
      "Content-Type": "application/json",
      "User-Agent": "meltype-bot",
    },
    body: JSON.stringify({ query, variables }),
  });
  const json = (await response.json()) as {
    data?: unknown;
    errors?: { message: string }[];
  };
  if (!response.ok || (json.errors && json.errors.length > 0)) {
    throw new Error(
      `GraphQL error: ${JSON.stringify(json.errors ?? response.statusText)}`,
    );
  }
  return json.data;
}

async function paged<T>(
  url: string,
  schema: v.GenericSchema<unknown, T>,
): Promise<T[]> {
  const out: T[] = [];
  for (let page = 1; page <= 10; page++) {
    const raw = await gh(
      "GET",
      `${url}${url.includes("?") ? "&" : "?"}per_page=100&page=${page}`,
    );
    const items = v.parse(v.array(schema), raw);
    out.push(...items);
    if (items.length < 100) break;
  }
  return out;
}

async function syncLabel(
  prNumber: number,
  currentLabels: Set<string>,
  label: string,
  shouldHave: boolean,
) {
  const has = currentLabels.has(label);
  if (shouldHave && !has) {
    await gh("POST", `/issues/${prNumber}/labels`, { labels: [label] });
    currentLabels.add(label);
    console.log(`#${prNumber}: ラベル「${label}」を付与しました`);
  } else if (!shouldHave && has) {
    await gh(
      "DELETE",
      `/issues/${prNumber}/labels/${encodeURIComponent(label)}`,
    ).catch(() => {});
    currentLabels.delete(label);
    console.log(`#${prNumber}: ラベル「${label}」を解除しました`);
  }
}

async function upsertDictComment(prNumber: number, body: string) {
  const comments = await paged(
    `/issues/${prNumber}/comments`,
    v.object({
      id: v.number(),
      user: v.nullable(v.object({ type: v.string() })),
      body: v.optional(v.nullable(v.string())),
    }),
  );
  const existing = comments.find(
    (c) => c.user?.type === "Bot" && c.body?.includes(DictReviewMarker),
  );
  if (existing) {
    if (existing.body !== body) {
      await gh("PATCH", `/issues/comments/${existing.id}`, { body });
    }
  } else {
    await gh("POST", `/issues/${prNumber}/comments`, { body });
  }
}

function loadModerators(): Set<string> {
  const configPath = path.join(
    process.cwd(),
    ".github",
    "dict-moderators.json",
  );
  if (!fs.existsSync(configPath)) return new Set();
  const parsed = v.parse(
    v.object({ moderators: v.array(v.string()) }),
    JSON.parse(fs.readFileSync(configPath, "utf8")),
  );
  return new Set(parsed.moderators.map((m) => m.toLowerCase()));
}

async function getRequiredChecksStatus(headSha: string) {
  const statusRes = v.parse(
    v.object({
      statuses: v.array(v.object({ context: v.string(), state: v.string() })),
    }),
    await gh("GET", `/commits/${headSha}/status`),
  );
  const claSuccess = statusRes.statuses.some(
    (s) => s.context === "CLA v2.0" && s.state === "success",
  );

  const checksRes = v.parse(
    v.object({
      check_runs: v.array(
        v.object({
          name: v.string(),
          status: v.string(),
          conclusion: v.nullable(v.string()),
        }),
      ),
    }),
    await gh("GET", `/commits/${headSha}/check-runs?per_page=100`),
  );

  const latestConclusion = (name: string) => {
    const runs = checksRes.check_runs.filter((r) => r.name === name);
    const latest = runs[runs.length - 1];
    return latest?.status === "completed" ? latest.conclusion : null;
  };

  return {
    cla: claSuccess,
    core: latestConclusion("core"),
    test: latestConclusion("test"),
  };
}

async function processEvent(reportPath?: string) {
  const eventPath = process.env.GITHUB_EVENT_PATH;
  if (!eventPath) throw new Error("GITHUB_EVENT_PATH is not set");
  const event = JSON.parse(fs.readFileSync(eventPath, "utf8")) as {
    pull_request?: { number: number };
    workflow_run?: {
      id: number;
      name: string;
      event: string;
      conclusion: string | null;
      head_sha: string;
    };
  };

  let report: DictReport | null = null;
  if (reportPath && fs.existsSync(reportPath)) {
    report = parseDictReport(fs.readFileSync(reportPath, "utf8"));
  }

  let prNumber = event.pull_request?.number ?? null;
  if (!prNumber && event.workflow_run) {
    const openPrs = await paged(
      "/pulls?state=open",
      v.object({
        number: v.number(),
        head: v.object({ sha: v.string() }),
        base: v.object({ ref: v.string() }),
      }),
    );
    prNumber = findPrByHead(openPrs, event.workflow_run.head_sha);
  }

  if (!prNumber) {
    console.log("対象の Pull Request が見つからないため終了します。");
    return;
  }

  const pr = v.parse(
    v.object({
      number: v.number(),
      node_id: v.string(),
      state: v.string(),
      draft: v.optional(v.boolean()),
      base: v.object({ ref: v.string() }),
      head: v.object({ sha: v.string() }),
      labels: v.array(v.object({ name: v.string() })),
    }),
    await gh("GET", `/pulls/${prNumber}`),
  );

  if (pr.state !== "open" || pr.base.ref !== "main") {
    console.log(
      `#${prNumber}: open 状態の main 向け PR ではないためスキップします。`,
    );
    return;
  }

  const currentLabels = new Set(pr.labels.map((l) => l.name));

  // API から実際の変更ファイル一覧を再検証する（ラベル改ざん対策）
  const prFiles = (
    await paged(`/pulls/${prNumber}/files`, v.object({ filename: v.string() }))
  ).map((f) => f.filename);

  const dictOnly = isDictOnlyFiles(prFiles);
  const hasTsv = hasConversionCaseTsv(prFiles);

  // 1. 辞書診断コメントの投稿 + RARE要確認ラベルの同期
  if (
    report &&
    report.beforeAfter.length +
      report.rareWarnings.length +
      report.placementSuggestions.length >
      0
  ) {
    await upsertDictComment(prNumber, renderDictReviewComment(report));
    await syncLabel(
      prNumber,
      currentLabels,
      Labels.rareCheck,
      report.rareWarnings.length > 0,
    );
  } else if (report) {
    await syncLabel(prNumber, currentLabels, Labels.rareCheck, false);
  }

  // 2. 辞書のみラベル
  await syncLabel(prNumber, currentLabels, Labels.dictOnly, dictOnly);

  // 3. core 失敗時のステップ別診断ラベル
  if (event.workflow_run?.name === "core") {
    const jobsRes = v.parse(
      v.object({
        jobs: v.array(
          v.object({
            name: v.string(),
            steps: v.optional(
              v.array(
                v.object({
                  name: v.string(),
                  conclusion: v.nullable(v.string()),
                }),
              ),
            ),
          }),
        ),
      }),
      await gh("GET", `/actions/runs/${event.workflow_run.id}/jobs`),
    );
    const coreSteps = jobsRes.jobs.flatMap((j) => j.steps ?? []);
    const dictFormatFailed = coreSteps.some(
      (s) => s.name === "辞書の形式" && s.conclusion === "failure",
    );
    const accuracyFailed = coreSteps.some(
      (s) => s.name === "精度を比較する" && s.conclusion === "failure",
    );

    const actionRequired = prActionRequiredAfterCore(
      currentLabels,
      dictFormatFailed || accuracyFailed,
    );
    await syncLabel(
      prNumber,
      currentLabels,
      Labels.dictFormatError,
      dictFormatFailed,
    );
    await syncLabel(
      prNumber,
      currentLabels,
      Labels.accuracyRegression,
      accuracyFailed,
    );
    if (actionRequired !== null)
      await syncLabel(
        prNumber,
        currentLabels,
        Labels.prActionRequired,
        actionRequired,
      );
  }

  // 4. 必須チェックと「レビュー待ち」ラベル
  const checks = await getRequiredChecksStatus(pr.head.sha);
  const allChecksGreen =
    checks.cla && checks.core === "success" && checks.test === "success";
  const noDiagnosticWarnings =
    !currentLabels.has(Labels.rareCheck) &&
    !currentLabels.has(Labels.dictFormatError) &&
    !currentLabels.has(Labels.accuracyRegression) &&
    (!dictOnly || hasTsv);

  await syncLabel(
    prNumber,
    currentLabels,
    Labels.waitingReview,
    allChecksGreen && noDiagnosticWarnings && !pr.draft,
  );

  // 5. Phase 2: 辞書モデレーター承認 → マージキュー自動投入
  const blockers = [
    Labels.rareCheck,
    Labels.conflict,
    Labels.prActionRequired,
    Labels.prLimit,
  ];
  const hasBlocker = blockers.some((b) => currentLabels.has(b));
  if (
    !pr.draft &&
    currentLabels.has(Labels.dictOnly) &&
    dictOnly &&
    allChecksGreen &&
    !hasBlocker
  ) {
    const reviews = await paged(
      `/pulls/${prNumber}/reviews`,
      v.object({
        user: v.nullable(v.object({ login: v.string() })),
        state: v.string(),
        commit_id: v.nullable(v.string()),
        author_association: v.string(),
      }),
    );
    const moderators = loadModerators();
    if (hasValidModeratorApproval(reviews, pr.head.sha, moderators)) {
      await graphql(
        `mutation($id: ID!) {
          enqueuePullRequest(input: { pullRequestId: $id }) {
            mergeQueueEntry { id }
          }
        }`,
        { id: pr.node_id },
      );
      console.log(`#${prNumber}: マージキューに自動投入しました`);
    }
  }
}

// ---- CLI エントリポイント ----

function isMain(): boolean {
  if (!process.argv[1]) return false;
  try {
    return fs.realpathSync(process.argv[1]) === fs.realpathSync(self);
  } catch {
    return false;
  }
}

if (isMain()) {
  const [mode, ...args] = process.argv.slice(2);
  if (mode === "extract") {
    const [baseSha, headSha, outPath] = args as [string, string, string];
    const entries = extractEntriesFromDiff(baseSha, headSha);
    fs.mkdirSync(path.dirname(outPath), { recursive: true });
    fs.writeFileSync(outPath, JSON.stringify(entries, null, 2), "utf8");
    console.log(`抽出した追加エントリ: ${entries.length} 件`);
  } else if (mode === "build-report") {
    const [entriesPath, basePath, prPath, outPath] = args as [
      string,
      string,
      string,
      string,
    ];
    const entries = JSON.parse(
      fs.readFileSync(entriesPath, "utf8"),
    ) as DictEntryInput[];
    const baseData = fs.existsSync(basePath)
      ? v.parse(
          MeasurementFileSchema,
          JSON.parse(fs.readFileSync(basePath, "utf8")),
        ).entries
      : [];
    const prData = fs.existsSync(prPath)
      ? v.parse(
          MeasurementFileSchema,
          JSON.parse(fs.readFileSync(prPath, "utf8")),
        ).entries
      : [];
    const changedFiles = (process.env.CHANGED_FILES ?? "")
      .split("\n")
      .map((s) => s.trim())
      .filter(Boolean);
    const report = buildDictReport({
      changedFiles,
      entries,
      baseMeasurements: baseData,
      prMeasurements: prData,
    });
    fs.mkdirSync(path.dirname(outPath), { recursive: true });
    fs.writeFileSync(outPath, JSON.stringify(report, null, 2), "utf8");
    console.log(
      `辞書診断レポートを作成しました: ${report.beforeAfter.length} 行, RARE要確認 ${report.rareWarnings.length} 件, 置き場所提案 ${report.placementSuggestions.length} 件`,
    );
  } else if (mode === "process") {
    await processEvent(args[0]);
  } else {
    throw new Error(`未知のモードです: ${mode}`);
  }
}
