// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
//
// ウィクショナリー日本語版 (CC BY-SA 4.0) から、日本語の意味の表 dictionaries/special/meanings.generated.txt を作る。
// 変換中に選んでいる候補の意味を出すのに使う (箸 → 食物を挟む二本一組の棒 …)。
//   node tools/make-meanings.ts raw-wiktextract-data.jsonl.gz dictionaries/special/translations.generated.txt dictionaries/special/meanings.txt > dictionaries/special/meanings.generated.txt
// jsonl.gz は kaikki.org (wiktextract) がウィクショナリー日本語版から取り出したもの:
//   https://kaikki.org/jawiktionary/raw-wiktextract-data.jsonl.gz
// translations.generated.txt (JMdict のよく使う語) は、かなの記事の意味をどの漢字に付けるかを決めるのに使う。
// meanings.txt (手書きの意味) にある語は入れない。
// 形式: 書き方 [TAB] 読み (その意味がその読みのときだけ。無ければ空) [TAB] 意味
import fs from "node:fs";
import readline from "node:readline";
import zlib from "node:zlib";

const [jsonl, translations, handwritten] = process.argv.slice(2) as [
  string,
  string,
  string,
];
const toHiragana = (s: string): string =>
  s.replace(/[ァ-ヶ]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 0x60));
// 意味は漢字かカタカナの入る候補にだけ出す (MeaningDictionary.Lookup) ので、ひらがなだけの見出しは表に入れない。
const isShown = (word: string): boolean => /[\p{Script=Han}ァ-ヺ]/u.test(word);

// 送り仮名だけが違う書き方 (入口・入り口) は、かなを除くと同じになる。
const withoutKana = (word: string): string =>
  word.replace(/[ぁ-んァ-ヶー]/g, "");

const common = new Map<string, string>(); // よく使う語 → 品詞と英訳
for (const line of fs.readFileSync(translations, "utf8").split("\n")) {
  if (!line || line.startsWith("#")) continue;
  const [word, ...translation] = line.split("\t") as [string, ...string[]];
  common.set(word, (common.get(word) ?? "") + translation.join("\t") + "\n");
}

// 一度に出す意味は 2 つまで (MeaningDictionary.MaxSenses) で、読みで選ぶので、読みごとに 2 つあれば足りる。
const MaxSensesPerReading = 2,
  MaxLength = 60;

interface Sense {
  reading: string;
  gloss: string;
  /** かなの記事で、この意味の書き方として示してある漢字 (なく の記事の 泣く・鳴く)。示していなければ空。 */
  writings: string[];
  /** 意味の頭の括弧の中 ((書く)文字を表記する)。書き方のことも、ただの説明のこともある。 */
  lead: string[];
  /** 何番目の記事か (同じ見出しでも、語源の違う語は別の記事になっている) と、その品詞 */
  entry: number;
  pos: string;
}

// 意味の文を短くする: 最初の文 (。まで) だけ、長ければ切る。(サ変) などの文法の印は外す。
function clean(
  gloss: string,
  entryWritings: string[],
): Omit<Sense, "entry" | "pos"> {
  let g = gloss.replace(/\s+/g, " ").trim();
  let writings = entryWritings;
  const written = g.match(/^【([^】]+)】\s*/);
  if (written) {
    writings = written[1]!.split(/[、，,・\/\s]+/);
    g = g.slice(written[0].length);
  }
  let reading = "";
  const lead = g.match(/^[（(]([^）)]+)[）)]/)?.[1]?.split(/[、，,・]/) ?? [];
  const marked = g.match(/^[（(]([ぁ-んァ-ヶー・]+)[）)]\s*/);
  if (marked) {
    reading = toHiragana(marked[1]!.replace(/・/g, ""));
    g = g.slice(marked[0].length);
  }
  g = g.replace(/^([（(][^）)]{1,12}[）)]\s*)+/, "");
  g = g.replace(/^[#*:\s]+/, ""); // 記事の箇条書きの記号が残ったもの
  const end = g.indexOf("。");
  if (end >= 0) g = g.slice(0, end + 1);
  if ([...g].length > MaxLength)
    g = [...g].slice(0, MaxLength - 1).join("") + "…";
  return { reading, gloss: g, writings, lead };
}

/** kaikki.org の jsonl の 1 行のうち、使う項目 */
interface Entry {
  lang_code: string;
  word: string;
  pos?: string;
  senses?: { glosses?: string[] }[];
  forms?: { form: string; tags?: string[] }[];
}

const senses = new Map<string, Sense[]>(); // 書き方 → [{ reading, gloss }]
const redirects = new Map<string, Set<string>>(); // 別の書き方の記事に送るだけの書き方 → 送り先 (美しい → うつくしい)
const listed: [string, string][] = []; // かなの記事に載っている書き方と、その記事
let entries = 0;
const input = readline.createInterface({
  input: fs.createReadStream(jsonl).pipe(zlib.createGunzip()),
});
for await (const line of input) {
  const entry = JSON.parse(line) as Entry;
  if (entry.lang_code !== "ja" || !entry.word) continue;
  const word = entry.word;
  entries++;
  const entryWritings = (entry.forms ?? [])
    .filter(
      (f) =>
        (f.tags?.includes("canonical") || f.tags?.includes("kanji")) &&
        isShown(f.form),
    )
    .map((f) => f.form.replace(/^.*【/, "")); // 「とおい【遠い」のように見出しごと入っているものがある
  // 記事の無い書き方 (噂) も、かなの記事 (うわさ) に書き方として載っていれば、そこに送る
  if (!isShown(word))
    for (const writing of entryWritings) listed.push([writing, word]);
  for (const sense of entry.senses ?? []) {
    for (const raw of sense.glosses ?? []) {
      if (!raw) continue;
      const redirect = raw
        .trim()
        .match(
          /^(?:[（(][^）)]*[）)]\s*)?「?([^、。「」\s]+?)」?\s*(?:の(?:漢字|別|異|旧字体|カタカナ|片仮名|ひらがな|平仮名|学術的|古い)?表記(?:ゆれ|揺れ)?|の(?:旧字体|異体字|別形|誤記|略)|\s*(?:を)?参照(?:のこと)?)。?$/,
        );
      if (redirect) {
        // 略は、送り先の意味と同じとは限らない (メジャー → メジャーリーグ) ので、意味を借りない
        if (!/の略。?$/.test(raw.trim()) && redirect[1] !== word)
          redirects.set(
            word,
            (redirects.get(word) ?? new Set()).add(redirect[1]!),
          );
        continue;
      }
      if (/参照(?:のこと)?。?$/.test(raw.trim())) continue;
      // 活用した形の説明 (「しいる」の連用形。) は、語の意味ではない
      if (
        /の(?:未然形|連用形|終止形|連体形|仮定形|命令形|已然形)[^。]*。?$/.test(
          raw.trim(),
        )
      )
        continue;
      const cleaned = clean(raw, entryWritings);
      const { gloss } = cleaned;
      if (gloss.length < 2) continue;
      const list = senses.get(word) ?? [];
      if (!list.some((s) => s.gloss === gloss))
        list.push({ ...cleaned, entry: entries, pos: entry.pos ?? "" });
      senses.set(word, list);
    }
  }
}

const out = [
  "# Meltype 候補の意味 (書き方 [TAB] 読み [TAB] 意味)。読みはその意味がその読みのときだけ (橋: はし / きょう)。",
  "# ウィクショナリー日本語版 (Wiktionary の執筆者) の記事から、kaikki.org (wiktextract) が取り出したデータを元に tools/make-meanings.ts で作成。",
  "# ウィクショナリーは Creative Commons Attribution-ShareAlike 4.0 (CC BY-SA 4.0) で公開されている: https://ja.wiktionary.org/",
];
const redirected = new Set(redirects.keys());
for (const [writing, kana] of listed)
  if (!redirected.has(writing))
    redirects.set(writing, (redirects.get(writing) ?? new Set()).add(kana));

// かなの記事 → そこに送る書き方。同じかなに送る書き方が複数 (会う・合う・遭う) あると、かなの記事の意味がどの漢字のものか分からない。
const writings = new Map<string, string[]>();
for (const [word, targets] of redirects)
  for (const target of targets)
    writings.set(target, [...(writings.get(target) ?? []), word]);

/** JMdict の品詞 (n / na / i / v / adv)。よく使う語でなければ空。 */
const kindsOf = (word: string): Set<string> =>
  new Set(
    (common.get(word) ?? "")
      .split("\n")
      .map((line) => line.split("\t")[0]!)
      .filter(Boolean),
  );

/** word の意味として使える、送り先の記事の意味。どの漢字のものか分からなければ空。 */
function borrowed(word: string, target: string): Sense[] {
  const list = senses.get(target) ?? [];
  if (isShown(target)) return list;
  const all = writings.get(target)!;
  const writingsOf = (s: Sense): string[] =>
    s.lead.some((w) => all.includes(w)) ? s.lead : s.writings;
  const own = list.filter((s) => writingsOf(s).includes(word));
  if (own.length > 0) return own;
  // よく使う書き方が 1 つだけ (美しい) なら、めったに使わない書き方 (美くしい) があっても、その書き方の意味とみなす
  // 品詞の違う語 (重い と 思い) は競わない
  const kinds = kindsOf(word);
  const rivals = common.has(word)
    ? all.filter((w) => [...kindsOf(w)].some((kind) => kinds.has(kind)))
    : all;
  if (!rivals.every((w) => withoutKana(w) === withoutKana(word))) return [];
  const inflects = common.has(word)
    ? [...kinds].every((kind) => kind === "i" || kind === "v")
    : /[うくぐすつぬぶむるい]$/.test(word);
  const rest = list.filter(
    (s) =>
      writingsOf(s).length === 0 &&
      (!inflects || s.pos === "verb" || s.pos === "adj"),
  );
  // 同じ品詞の記事が 2 つ以上ある (くま: 熊・隈) なら、同音の別の語
  const entryOf = new Map(rest.map((s) => [s.pos, s.entry]));
  return rest.every((s) => entryOf.get(s.pos) === s.entry) ? rest : [];
}

/** 送り先の記事の意味をまとめたもの。読みの違うかなの記事に送る (強い → つよい・こわい) なら、その読みの印を付ける。 */
function fromRedirects(word: string): Sense[] {
  const targets = [...(redirects.get(word) ?? [])];
  return targets.flatMap((target) =>
    borrowed(word, target).map((s) =>
      targets.length > 1 && /^[ぁ-んー]+$/.test(target)
        ? { ...s, reading: target }
        : s,
    ),
  );
}

const meanings = new Map<string, Sense[]>();
for (const word of new Set([...senses.keys(), ...redirects.keys()])) {
  const list = senses.get(word) ?? fromRedirects(word);
  if (isShown(word) && list.length > 0) meanings.set(word, list);
}
// 記事の無い送り仮名違い (割当て) には、ある書き方 (割り当て) の意味を付ける。JMdict の英訳も同じなら同じ語とみなす。
const spellings = new Map<string, string>();
const spelling = (word: string, translation: string): string =>
  `${withoutKana(word)}\t${translation}`;
for (const [word, translation] of common)
  if (withoutKana(word) && meanings.has(word))
    spellings.set(spelling(word, translation), word);
for (const [word, translation] of common) {
  const same = spellings.get(spelling(word, translation));
  if (same && !meanings.has(word)) meanings.set(word, meanings.get(same)!);
}

for (const line of fs.readFileSync(handwritten, "utf8").split("\n"))
  meanings.delete(line.split("\t")[0]!);

// 同じ語幹の語 (書く・書す) は先に書いた語が引かれる (MeaningDictionary) ので、よく使う語を先に書く。
const rank = (word: string): string => (common.has(word) ? "0" : "1") + word;
const byRank = (a: string, b: string): number => (rank(a) < rank(b) ? -1 : 1);
for (const word of [...meanings.keys()].sort(byRank)) {
  const perReading = new Map<string, number>();
  for (const { reading, gloss } of meanings.get(word)!) {
    const n = (perReading.get(reading) ?? 0) + 1;
    perReading.set(reading, n);
    if (n <= MaxSensesPerReading) out.push(`${word}\t${reading}\t${gloss}`);
  }
}
process.stdout.write(out.join("\n") + "\n");
console.error(`${meanings.size} 語`);
