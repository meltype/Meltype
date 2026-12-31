#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""Meltype の語の辞書 (dictionaries/words/) の Mozc の辞書に無い語と、変換エンジンの補正の語句 (FIX_NAMES) を、Mozc の辞書の形で書き出す。

出力は Mozc の data/dictionary_oss/dictionary_meltype.txt で、実行するたびに丸ごと書き直す。
ビルドスクリプト (build-mozc.sh / Build-Mozc.ps1) は、このファイルを空にして mozc_server をビルドしてから、
このスクリプトで書いて Mozc のデータ (mozc.data) だけをビルドする。Meltype は mozc_server を起動したら
mozc.data を読ませる (MozcServer.cs)。辞書を変えても mozc_server は変わらない。

Mozc に渡す語は、語の性質で決める (#3048):
- 活用しない日本語の語 (POS_OF_CLASS)。活用する語は Mozc の辞書に活用した形を 1 つずつ書く必要があるので、
  Mozc のユーザー辞書に渡す (UserDictionary.cs)
- VARIANT の読みは渡さない (かなで打っても最初の候補にしない。Meltype が候補に足す)
- 読みと表記の組が Mozc の辞書にある語は渡さない (Mozc が知っているけどスコアリングを間違える語は、Zenzai・文脈のスコアリングの役割)。
  例外は変換エンジンの補正の語句で、Mozc が知っているけど区切り方・スコアリングを間違える語句を、Mozc の辞書にあっても渡す

コストは、変換エンジンの補正の語句が FIX_COST、語の辞書の記号が SYMBOL_COST、SHORTENED の読みが SHORTENED_COST、RARE・MISSPELLED の読みと英字の語が RARE_COST、ほかの読みが COST。
同じ読みの語とどちらが先に出るかは、Zenzai・文脈のスコアリングで決める。

使い方:
  python3 native/mozc/make-meltype-dictionary.py --mozc-src ~/mozc/src --dictionaries dictionaries
"""

import argparse
import importlib.util
import re
import sys
from pathlib import Path

OUTPUT_RELATIVE = Path("data/dictionary_oss/dictionary_meltype.txt")
# 小さいほど出やすい。Mozc の辞書の名詞はおよそ 6000〜9000。Mozc は短い語をつないで変換する (いちがっき → 一楽器、
# おどろきや → 驚き + や) ので、それに勝つ値にする。6000 では 一学期 が 一楽器 に負け、5000 で勝った (#3048)
COST = 5000
# RARE の読み (分野の辞書の語) は、同じ読みの Mozc の語より後ろに出す。
# 5000 では 神土駅 (ごうどえき。今の駅名は 神戸駅) が Mozc の 神戸駅 に、花留 (かる) が 穫る に勝った。
# 7000 で、分野の辞書の語は読み全体の変換の 77% で最初の候補になり、9000 では最初の候補にも候補の一覧にも出ない語が 5% から 10% に増えた
# 英字の語も同じコストにする。5000 では GIF (ぎふ) が 岐阜 に、TAS (たす) が 足す に、Svelte (すべると) が 滑ると に勝った
RARE_COST = 7000
# 略称の読み (SHORTENED)。正式な語 (住宅宿泊事業法) を、略称そのものの語 (民泊法) の後ろに出す。Mozc の辞書にある略称は、8000 では 列番 (8001) に勝った。
# 略称そのものが 1 語でないと、Mozc が 民泊 + 法 とつないだ変換はこのコストより重く、正式な語が最初の候補になる
SHORTENED_COST = 9000
# 記号 (CLASS SYMBOL)。候補には出し (べーたを → βを)、最初の候補にはしない。
# 7000 では くさいを が 臭いを でなく Ξを に、9000 では 三点リーダー が … になった。11000 でも、読みに「を」を付けた 80 組中 77 組で候補に出る
SYMBOL_COST = 11000
# 変換エンジンの補正の語句。Mozc のユーザー辞書に渡していたときに正しかった変換が、正しいままになる値にする (3500 で issue-cases.tsv の例が外れなかった)。
# 4000 では 今日はやないの が 今日は柳井の に、5000 ではほかに やべ が 矢部 に、日清 が 日進 になった
FIX_COST = 3500
# 変換エンジンの補正の語句のファイル (dictionaries/special/。WordDictionary.EngineFixNames と同じ)
FIX_NAMES = ["cheap-zenzai-clone.txt", "zenzai-guesses-wrong.txt"]
# 活用しない語の CLASS と、Mozc の品詞 (id.def)。活用する語 (動詞・形容詞) は UserDictionary.cs が Mozc のユーザー辞書に渡す。
POS_OF_CLASS = {
    "SYMBOL": "名詞,一般,*,*,*,*,*",
    "NOUN": "名詞,一般,*,*,*,*,*",
    "PROPER_NOUN": "名詞,固有名詞,一般,*,*,*,*",
    "SURU_NOUN": "名詞,サ変接続,*,*,*,*,*",
    "NUMBER": "名詞,数,*,*,*,*,*",
    "INTERJECTION": "感動詞,*,*,*,*,*,*",
}
HIRAGANA = re.compile(r"^[ぁ-ゖゝゞー]+$")
ASCII_LETTER = re.compile(r"[A-Za-z]")
ASCII = re.compile(r"[!-~]")
# ASCII とかなが混ざる読み (IgGそがいやく・みとうjr・み=ご。WordDictionary.IsAsciiKana)。英字を小文字にした読みも入れる
# (Meltype は打った大文字・小文字のまま Mozc に頼み、Mozc は大文字・小文字を区別して引く。WordDictionary.MozcReadings)
ASCII_KANA = re.compile(r"^[ぁ-ゖゝゞー!-~]+$")
KANA = re.compile(r"[ぁ-ゖー]")


def is_ascii_kana(reading: str) -> bool:
    return bool(ASCII_KANA.match(reading) and ASCII.search(reading) and KANA.search(reading))


def load_merge_ut():
    """merge-ut-dictionary.py (id.def と Mozc の辞書を読む関数) を読み込む。"""
    path = Path(__file__).resolve().parent / "merge-ut-dictionary.py"
    spec = importlib.util.spec_from_file_location("merge_ut_dictionary", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def is_comment(line: str) -> bool:
    # 表記が # で始まる語 (#⃣) があるので、コメントは # だけの行と「# 」で始まる行 (WordDictionary.cs と同じ)
    return line in ("", "#") or line.startswith("# ")


def read_words(paths: list[Path]) -> list[tuple[str, str, str, int]]:
    """paths の語の辞書の語のうち、Mozc に渡す (読み, 表記, CLASS, コスト)。"""
    result = []
    for path in paths:
        for line in path.read_text(encoding="utf-8").splitlines():
            if is_comment(line):
                continue
            surface, *fields = line.split("\t")
            word_class = next((f[len("CLASS "):] for f in fields if f.startswith("CLASS ")), None)
            if word_class not in POS_OF_CLASS or "VARIANT" in fields:
                continue
            for field in fields:
                if not field.startswith("READING "):
                    continue
                reading, *flags = field[len("READING "):].split(" ")
                if is_ascii_kana(reading):
                    keys = {reading, reading.lower()}
                elif not HIRAGANA.match(reading):
                    continue
                else:
                    keys = {reading}
                if word_class == "SYMBOL":
                    cost = SYMBOL_COST
                elif "SHORTENED" in flags:
                    cost = SHORTENED_COST
                elif "RARE" in flags or "MISSPELLED" in flags or ASCII_LETTER.search(surface):
                    cost = RARE_COST
                else:
                    cost = COST
                result.extend((key, surface, word_class, cost) for key in keys)
    return result


def words_for_mozc(dictionaries: Path, existing: set[tuple[str, str]]) -> list[tuple[str, str, str, int]]:
    """Mozc に渡す (読み, 表記, CLASS, コスト)。読みと表記の組が同じなら 1 つだけ (2 つの辞書にある語は、安いほうのコスト)。"""
    paths = sorted((dictionaries / "words").glob("*.txt"))
    # 辞書のフォルダーを取り違えると、Meltype の語の無い mozc.data が黙ってできる
    if not paths:
        raise SystemExit(f"エラー: 語の辞書 (words/*.txt) がありません: {dictionaries}")
    costed = [word for word in read_words(paths) if (word[0], word[1]) not in existing]
    costed += [(r, s, c, FIX_COST) for r, s, c, _ in read_words([dictionaries / "special" / name for name in FIX_NAMES])]
    result: dict[tuple[str, str], tuple[str, int]] = {}
    for reading, surface, word_class, cost in costed:
        if (reading, surface) not in result or cost < result[(reading, surface)][1]:
            result[(reading, surface)] = (word_class, cost)
    return [(reading, surface, word_class, cost) for (reading, surface), (word_class, cost) in result.items()]


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Meltype の語の辞書と変換エンジンの補正の語句を、Mozc の辞書の形で書き出す。")
    parser.add_argument("--mozc-src", required=True, type=Path, help="Mozc の src ディレクトリ (例: ~/mozc/src)")
    parser.add_argument("--dictionaries", required=True, type=Path, help="Meltype の辞書のディレクトリ (dictionaries。words/ と special/ を読む)")
    args = parser.parse_args(argv)

    merge_ut = load_merge_ut()
    mozc_src = args.mozc_src.expanduser().resolve()
    by_pos = merge_ut.load_id_def(mozc_src)
    pos_ids = {}
    for word_class, pos in POS_OF_CLASS.items():
        if pos not in by_pos:
            print(f"エラー: Mozc の id.def に「{pos}」がありません (Mozc の品詞の名前が変わった可能性があります)。", file=sys.stderr)
            return 1
        pos_ids[word_class] = by_pos[pos]
    words = words_for_mozc(args.dictionaries, merge_ut.read_mozc_entries(mozc_src))
    output = mozc_src / OUTPUT_RELATIVE
    with open(output, "w", encoding="utf-8", newline="\n") as stream:
        for reading, surface, word_class, cost in words:
            pos_id = pos_ids[word_class]
            stream.write(f"{reading}\t{pos_id}\t{pos_id}\t{cost}\t{surface}\n")
    print(f"{output} に {len(words)} 語を書きました。")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
