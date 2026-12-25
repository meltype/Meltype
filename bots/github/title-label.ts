// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
// Web の Issue テンプレートは labels を付けるが、gh issue create では付かないため、題名のタグから補う。

const LabelsByTitleTag = new Map([
  ["不具合", "bug"],
  ["誤判定", "誤判定"],
  ["提案", "提案"],
  ["機能提案", "提案"],
  ["改善提案", "提案"],
  ["辞書", "辞書"],
  ["TODO", "TODO"],
  // [要望] は既存 Issue で「提案」と「feature」に分かれているため、誤ラベルを避けて対象外にする。
]);

/** Issue 題名の先頭タグに対応するラベル。対象外の題名にはラベルを足さない。 */
export function labelFromTitle(title: string): string | null {
  const tag = /^\[([^\]\r\n]+)\]/.exec(title)?.[1];
  return tag === undefined ? null : (LabelsByTitleTag.get(tag) ?? null);
}
