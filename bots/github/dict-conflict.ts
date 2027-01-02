// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
//
// 辞書ファイルの末尾追記コンフリクトを安全条件のもとで自動解消する。
//   node bots/github/dict-conflict.ts resolve <PR番号>
//
// 書き込み権限で動くため、PR のコードは一切実行しない。
// 以下の 4 条件をすべて満たす場合のみマージコミットを作成して PR ブランチへ push する:
//   1. PR の maintainer_can_modify === true（または同一リポジトリのブランチ）
//   2. コンフリクトしているファイルがすべて dictionaries/words/*.txt または dictionaries/special/*.txt（*.generated.txt は除外）
//   3. 該当ファイルに対する PR 側の差分が行の追加のみ（既存行の削除・変更が無い）
//   4. PR 側で追加しようとしている語・読みが、main 側で新しく増えた行と重複していない
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import * as v from "valibot";
import { checkDictionary } from "../../tools/check-dictionaries.ts";
import { codeCell } from "./markdown.ts";

const api = process.env.GITHUB_API_URL ?? "https://api.github.com";
const repo = process.env.GITHUB_REPOSITORY;
const self = fileURLToPath(import.meta.url);

const WordSpecialFiles = new Set([
  "cheap-zenzai-clone.txt",
  "zenzai-guesses-wrong.txt",
  "emoji.txt",
  "emoji-cldr.generated.txt",
]);

const ValidWordClasses = new Set([
  "NOUN",
  "PROPER_NOUN",
  "SURU_NOUN",
  "NUMBER",
  "COUNTER",
  "SYMBOL",
  "INTERJECTION",
  "ADVERB",
  "VERB_GODAN_K",
  "VERB_GODAN_G",
  "VERB_GODAN_S",
  "VERB_GODAN_T",
  "VERB_GODAN_N",
  "VERB_GODAN_B",
  "VERB_GODAN_M",
  "VERB_GODAN_R",
  "VERB_GODAN_W",
  "VERB_ICHIDAN",
  "ADJ_I",
]);

const ValidReadingFlags = new Set(["RARE", "SHORTENED", "MISSPELLED"]);
const HiraganaReading = /^[ぁ-ゖー゛゜ゔ]+$/;

const PullDetail = v.object({
  number: v.number(),
  state: v.string(),
  maintainer_can_modify: v.optional(v.boolean()),
  user: v.object({ login: v.string() }),
  base: v.object({
    ref: v.string(),
    repo: v.object({ full_name: v.string() }),
  }),
  head: v.object({
    ref: v.string(),
    sha: v.string(),
    repo: v.nullable(
      v.object({
        full_name: v.string(),
        clone_url: v.string(),
      }),
    ),
  }),
});

type ExecError = {
  stdout?: string | Buffer;
  stderr?: string | Buffer;
  status: number | null;
};

/** 自動解消の対象となる辞書ファイルか（*.generated.txt は除外）。 */
export function isAutoResolvableDictFile(file: string): boolean {
  if (file.endsWith(".generated.txt")) return false;
  return /^dictionaries\/(words|special)\/[^/]+\.txt$/.test(file);
}

/** 語の辞書の形式（surface TAB CLASS ...）のファイルか。 */
export function isWordFormatDictFile(file: string): boolean {
  if (file.startsWith("dictionaries/words/")) return true;
  if (file.startsWith("dictionaries/special/"))
    return WordSpecialFiles.has(path.posix.basename(file));
  return false;
}

/** unified diff (-U0) が行の追加のみか（既存行の削除・変更・ファイル削除が無い）。 */
export function isAdditionsOnlyDiff(diffText: string): boolean {
  let sawAdd = false;
  let inHunk = false;
  for (const line of diffText.split("\n")) {
    if (line.startsWith("Binary files ")) return false;
    if (line.startsWith("deleted file mode ")) return false;
    if (line.startsWith("@@ ")) {
      inHunk = true;
      continue;
    }
    if (!inHunk) continue;
    if (line.startsWith("-")) return false;
    if (line.startsWith("+")) sawAdd = true;
  }
  return sawAdd;
}

/** unified diff (-U0) から追加された行を抽出する。 */
export function extractAddedLines(diffText: string): string[] {
  const added: string[] = [];
  let inHunk = false;
  for (const line of diffText.split("\n")) {
    if (line.startsWith("@@ ")) {
      inHunk = true;
      continue;
    }
    if (!inHunk) continue;
    if (line.startsWith("+")) added.push(line.slice(1).replace(/\r$/, ""));
  }
  return added;
}

/** 行群から重複判定用の語・読みキーを抽出する。 */
export function extractDictKeys(file: string, lines: string[]): Set<string> {
  const keys = new Set<string>();
  const wordFormat = isWordFormatDictFile(file);
  for (const raw of lines) {
    const line = raw.replace(/\r$/, "").trim();
    if (!line) continue;
    if (wordFormat) {
      if (line.startsWith("#") && !line.includes("\tCLASS ")) continue;
      const fields = line.split("\t");
      const surface = fields[0]?.trim();
      if (surface) keys.add(`surface:${surface}`);
      for (const field of fields.slice(1)) {
        const m = field.match(/^READING\s+(\S+)/);
        if (m?.[1]) keys.add(`reading:${m[1]}`);
      }
    } else {
      const hash = line.indexOf("#");
      const body = (hash >= 0 ? line.slice(0, hash) : line).trim();
      if (!body) continue;
      keys.add(`entry:${body.toLowerCase()}`);
      const firstToken = body.split(/[\t ]+/)[0];
      if (firstToken) keys.add(`token:${firstToken.toLowerCase()}`);
    }
  }
  return keys;
}

/** PR 側で追加される語・読みが、main 側で新規追加された行と重複しているキー一覧を返す。 */
export function findDuplicateKeys(
  file: string,
  mainAddedLines: string[],
  prAddedLines: string[],
): string[] {
  const mainKeys = extractDictKeys(file, mainAddedLines);
  const prKeys = extractDictKeys(file, prAddedLines);
  const duplicates: string[] = [];
  for (const key of prKeys) {
    if (mainKeys.has(key)) duplicates.push(key);
  }
  return duplicates;
}

export type ResolveResult =
  | { ok: true; resolved: string; blocks: number }
  | { ok: false; reason: string };

/**
 * コンフリクトマーカー（<<<<<<< ～ >>>>>>>）を、両側の追加行を残す形で解消する。
 * diff3 のベース区間（|||||||）が空でない場合（既存行の変更を伴う場合）は安全のため拒否する。
 */
export function resolveConflictMarkers(content: string): ResolveResult {
  const hadTrailingNewline = content.endsWith("\n");
  const lines = content.replace(/\r\n/g, "\n").split("\n");
  if (hadTrailingNewline) lines.pop();

  const out: string[] = [];
  let blocks = 0;
  let i = 0;

  while (i < lines.length) {
    const line = lines[i]!;
    if (!line.startsWith("<<<<<<<")) {
      if (
        line.startsWith("=======") ||
        line.startsWith(">>>>>>>") ||
        line.startsWith("|||||||")
      ) {
        return {
          ok: false,
          reason: `${i + 1} 行目に不正なコンフリクトマーカーがあります`,
        };
      }
      out.push(line);
      i++;
      continue;
    }

    blocks++;
    i++;
    const ours: string[] = [];
    const base: string[] = [];
    const theirs: string[] = [];
    let section: "ours" | "base" | "theirs" = "ours";
    let closed = false;

    while (i < lines.length) {
      const cur = lines[i]!;
      if (cur.startsWith("<<<<<<<")) {
        return {
          ok: false,
          reason: `${i + 1} 行目にネストしたコンフリクトマーカーがあります`,
        };
      }
      if (cur.startsWith("|||||||")) {
        if (section !== "ours")
          return {
            ok: false,
            reason: `${i + 1} 行目に予期しないベースマーカーがあります`,
          };
        section = "base";
        i++;
        continue;
      }
      if (cur.startsWith("=======")) {
        if (section === "theirs")
          return {
            ok: false,
            reason: `${i + 1} 行目に重複した区切りマーカーがあります`,
          };
        section = "theirs";
        i++;
        continue;
      }
      if (cur.startsWith(">>>>>>>")) {
        if (section !== "theirs")
          return {
            ok: false,
            reason: `${i + 1} 行目に区切りの無い終了マーカーがあります`,
          };
        closed = true;
        i++;
        break;
      }
      if (section === "ours") ours.push(cur);
      else if (section === "base") base.push(cur);
      else theirs.push(cur);
      i++;
    }

    if (!closed) {
      return {
        ok: false,
        reason: "閉じられていないコンフリクトマーカーがあります",
      };
    }
    if (base.some((l) => l.trim().length > 0)) {
      return {
        ok: false,
        reason: "既存行の変更を含むコンフリクトのため自動解消できません",
      };
    }
    out.push(...ours, ...theirs);
  }

  if (blocks === 0) {
    return { ok: false, reason: "コンフリクトマーカーが見つかりませんでした" };
  }
  return {
    ok: true,
    resolved: out.join("\n") + (hadTrailingNewline ? "\n" : ""),
    blocks,
  };
}

/** 語の辞書の 1 行の構文を検証する（WordDictionaryFile.ParseLine 相当）。 */
export function validateWordDictionaryLine(raw: string): string | null {
  const line = raw.replace(/\r$/, "");
  if (line.length === 0) return null;
  if (line.startsWith("#") && !line.includes("\tCLASS ")) return null;
  const fields = line.split("\t");
  if (fields.length < 2) return "表記<Tab>CLASS ... の形式ではありません";
  if (fields[0]!.length === 0) return "表記が空です";
  let hasClass = false;
  for (const field of fields.slice(1)) {
    const parts = field.split(" ").filter(Boolean);
    if (parts.length < 2) return `項目「${field}」の形式が不正です`;
    const [kind, value, ...flags] = parts as [string, string, ...string[]];
    if (kind === "CLASS") {
      if (hasClass) return "CLASS が重複しています";
      if (flags.length > 0 || !ValidWordClasses.has(value))
        return `未知の CLASS「${value}」です`;
      hasClass = true;
    } else if (kind === "SPELLING") {
      if (flags.length > 1 || (flags.length === 1 && flags[0] !== "RARE"))
        return `SPELLING のフラグが不正です: ${flags.join(" ")}`;
    } else if (kind === "READING") {
      if (!HiraganaReading.test(value))
        return `読み「${value}」がひらがなではありません`;
      for (const f of flags) {
        if (!ValidReadingFlags.has(f))
          return `未知の READING フラグ「${f}」です`;
      }
    } else {
      return `未知の項目「${kind}」です`;
    }
  }
  if (!hasClass) return "CLASS がありません";
  return null;
}

/** 解消後の辞書ファイルが構文的に壊れていないか検証する。 */
export function validateResolvedDictionary(
  file: string,
  content: string,
): string[] {
  const errors: string[] = [];
  if (isWordFormatDictFile(file)) {
    const lines = content.split("\n");
    lines.forEach((line, idx) => {
      const err = validateWordDictionaryLine(line);
      if (err) errors.push(`${file}:${idx + 1}: ${err}`);
    });
    return errors;
  }
  const result = checkDictionary(path.posix.basename(file), content);
  for (const e of result.errors) {
    errors.push(`${file}${e.line ? `:${e.line}` : ""}: ${e.message}`);
  }
  return errors;
}

// ---- GitHub API & git helpers ----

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

function git(args: string[], cwd?: string, allowFail = false) {
  try {
    return {
      ok: true,
      out: execFileSync("git", args, {
        cwd,
        encoding: "utf8",
        stdio: ["ignore", "pipe", "pipe"],
        maxBuffer: 64 << 20,
      }),
      err: "",
      status: 0,
    };
  } catch (e) {
    if (!allowFail) throw e;
    const err = e as ExecError;
    return {
      ok: false,
      out: err.stdout?.toString() ?? "",
      err: err.stderr?.toString() ?? "",
      status: err.status,
    };
  }
}

function mergeTreeConflicts(base: string, head: string): string[] {
  const res = git(
    ["merge-tree", "--write-tree", "--name-only", "--no-messages", base, head],
    undefined,
    true,
  );
  if (res.ok) return [];
  if (res.status !== 1)
    throw new Error(`git merge-tree failed (${res.status}): ${res.err}`);
  return res.out
    .split("\n")
    .slice(1)
    .map((s) => s.trim())
    .filter(Boolean);
}

/**
 * cwd で main をコミットせずに merge する。元の行 (diff3 の |||||||) を出させ、main 側が既存の行を直したコンフリクトを
 * resolveConflictMarkers が断れるようにする (git の既定では元の行が出ず、直す前の行と直した行の両方が残る)。
 */
export function mergeMain(cwd: string, mainSha: string) {
  return git(
    [
      "-c",
      "merge.conflictStyle=diff3",
      "merge",
      "--no-commit",
      "--no-ff",
      mainSha,
    ],
    cwd,
    true,
  );
}

/** PR の辞書コンフリクトを安全条件つきで自動解消し、PR ブランチに push する。 */
export async function resolvePrDictConflict(prNumber: number): Promise<void> {
  const pr = v.parse(PullDetail, await gh("GET", `/pulls/${prNumber}`));
  const comment = async (body: string) => {
    await gh("POST", `/issues/${prNumber}/comments`, {
      body: `<!-- meltype-bot --><!-- fix-conflict -->\n${body}`,
    });
  };

  if (pr.state !== "open" || pr.base.ref !== "main") {
    await comment(
      "この PR は open 状態の main 向け PR ではないため、自動解消を行いません。",
    );
    return;
  }

  const sameRepo = pr.head.repo?.full_name === pr.base.repo.full_name;
  if (!sameRepo && pr.maintainer_can_modify !== true) {
    await comment(
      "自動解消できませんでした: PR の `Allow edits by maintainers`（メンテナーによる編集許可）が有効になっていません。",
    );
    return;
  }
  if (!pr.head.repo) {
    await comment(
      "自動解消できませんでした: PR のヘッドリポジトリが見つかりません。",
    );
    return;
  }

  git([
    "fetch",
    "--quiet",
    "--no-tags",
    "origin",
    "+refs/heads/main:refs/remotes/origin/main",
    `+refs/pull/${prNumber}/head:refs/meltype-pr/${prNumber}`,
  ]);

  const mainSha = git(["rev-parse", "refs/remotes/origin/main"]).out.trim();
  const prSha = git(["rev-parse", `refs/meltype-pr/${prNumber}`]).out.trim();
  const conflicts = mergeTreeConflicts(mainSha, prSha);

  if (conflicts.length === 0) {
    await comment("この PR は現在 main とコンフリクトしていません。");
    return;
  }

  const nonDict = conflicts.filter((f) => !isAutoResolvableDictFile(f));
  if (nonDict.length > 0) {
    await comment(
      [
        "自動解消の対象外ファイルにコンフリクトがあるため、処理を中止しました:",
        ...nonDict.map((f) => `- ${codeCell(f)}`),
      ].join("\n"),
    );
    return;
  }

  const mergeBase = git(["merge-base", mainSha, prSha]).out.trim();

  for (const file of conflicts) {
    const prDiff = git([
      "diff",
      "-U0",
      `${mergeBase}..${prSha}`,
      "--",
      file,
    ]).out;
    if (!isAdditionsOnlyDiff(prDiff)) {
      await comment(
        `自動解消できませんでした: ${codeCell(file)} に既存行の削除または変更が含まれています（行の追加のみ自動解消の対象です）。`,
      );
      return;
    }
    const mainDiff = git([
      "diff",
      "-U0",
      `${mergeBase}..${mainSha}`,
      "--",
      file,
    ]).out;
    const dupes = findDuplicateKeys(
      file,
      extractAddedLines(mainDiff),
      extractAddedLines(prDiff),
    );
    if (dupes.length > 0) {
      await comment(
        [
          `自動解消できませんでした: ${codeCell(file)} で追加する語・読みが main 側の新規追加行と重複しています:`,
          ...dupes.slice(0, 10).map((d) => `- ${codeCell(d)}`),
        ].join("\n"),
      );
      return;
    }
  }

  // 一時 worktree 内でマージを実行（PR のコードは一切実行しない）
  const worktreeDir = fs.mkdtempSync(
    path.join(os.tmpdir(), "meltype-fix-conflict-"),
  );
  try {
    git(["worktree", "add", "--detach", worktreeDir, prSha]);
    git(["config", "user.name", "meltype-bot"], worktreeDir);
    git(
      ["config", "user.email", "meltype-bot@users.noreply.github.com"],
      worktreeDir,
    );

    const mergeRes = mergeMain(worktreeDir, mainSha);
    if (mergeRes.ok) {
      await comment("コンフリクトは発生しませんでした。");
      return;
    }

    for (const file of conflicts) {
      const fullPath = path.join(worktreeDir, file);
      const raw = fs.readFileSync(fullPath, "utf8");
      const resolved = resolveConflictMarkers(raw);
      if (!resolved.ok) {
        await comment(
          `自動解消できませんでした (${codeCell(file)}): ${resolved.reason}`,
        );
        return;
      }
      const syntaxErrors = validateResolvedDictionary(file, resolved.resolved);
      if (syntaxErrors.length > 0) {
        await comment(
          [
            `自動解消後の構文チェックでエラーが検出されたため、push を中止しました (${codeCell(file)}):`,
            ...syntaxErrors.slice(0, 10).map((e) => `- ${codeCell(e)}`),
          ].join("\n"),
        );
        return;
      }
      fs.writeFileSync(fullPath, resolved.resolved, "utf8");
      git(["add", "--", file], worktreeDir);
    }

    const unmerged = git(
      ["diff", "--name-only", "--diff-filter=U"],
      worktreeDir,
    ).out.trim();
    if (unmerged.length > 0) {
      await comment(
        `未解消のコンフリクトが残ったため、push を中止しました: ${codeCell(unmerged)}`,
      );
      return;
    }

    git(
      [
        "commit",
        "-m",
        "Merge branch 'main' (auto-resolve dictionary conflicts)",
      ],
      worktreeDir,
    );

    const token = process.env.GITHUB_TOKEN;
    if (!token) throw new Error("GITHUB_TOKEN is not set");
    const authHeader = `AUTHORIZATION: basic ${Buffer.from(`x-access-token:${token}`).toString("base64")}`;
    const pushRes = git(
      [
        "-c",
        `http.extraheader=${authHeader}`,
        "push",
        pr.head.repo.clone_url,
        `HEAD:refs/heads/${pr.head.ref}`,
      ],
      worktreeDir,
      true,
    );
    if (!pushRes.ok) {
      await comment(
        `自動解消のコミットは作成できましたが、PR ブランチへの push に失敗しました。権限設定を確認してください。`,
      );
      throw new Error(`git push failed: ${pushRes.err}`);
    }

    await comment(
      [
        "辞書ファイルの末尾追記コンフリクトを自動解消しました。",
        "",
        "解消したファイル:",
        ...conflicts.map((f) => `- ${codeCell(f)}`),
      ].join("\n"),
    );
  } finally {
    git(["worktree", "remove", "--force", worktreeDir], undefined, true);
    fs.rmSync(worktreeDir, { recursive: true, force: true });
  }
}

function isMain(): boolean {
  if (!process.argv[1]) return false;
  try {
    return fs.realpathSync(process.argv[1]) === fs.realpathSync(self);
  } catch {
    return false;
  }
}

if (isMain()) {
  const [mode, prArg] = process.argv.slice(2);
  if (mode === "resolve" && prArg && /^\d+$/.test(prArg)) {
    await resolvePrDictConflict(Number(prArg));
  } else {
    throw new Error(
      "使い方: node bots/github/dict-conflict.ts resolve <PR番号>",
    );
  }
}
