#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""native/mozc/make-meltype-dictionary.py のテスト。

Mozc の代わりに、id.def と辞書だけを持つ小さな偽の Mozc を作って試す。本物の Mozc は要らない。

python3 native/mozc/tests/test_make_meltype_dictionary.py
"""

import importlib.util
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "make-meltype-dictionary.py"

ID_DEF = "\n".join([
    "1841 名詞,サ変接続,*,*,*,*,*",
    "1851 名詞,一般,*,*,*,*,*",
    "1920 名詞,固有名詞,一般,*,*,*,*",
    "2043 名詞,数,*,*,*,*,*",
    "2591 感動詞,*,*,*,*,*,*",
]) + "\n"


def load_module():
    spec = importlib.util.spec_from_file_location("make_meltype_dictionary", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class MakeMeltypeDictionaryTest(unittest.TestCase):
    def setUp(self):
        self.module = load_module()
        self.temp = tempfile.TemporaryDirectory()
        root = Path(self.temp.name)
        self.mozc = root / "mozc" / "src"
        dictionary = self.mozc / "data" / "dictionary_oss"
        dictionary.mkdir(parents=True)
        (dictionary / "id.def").write_text(ID_DEF, encoding="utf-8")
        # Mozc の辞書にある語 (はたけ → 畑)
        (dictionary / "dictionary00.txt").write_text("はたけ\t1851\t1851\t5000\t畑\n", encoding="utf-8")
        self.dictionaries = root / "dictionaries"
        self.words = self.dictionaries / "words"
        self.words.mkdir(parents=True)
        self.special = self.dictionaries / "special"
        self.special.mkdir()
        for name in self.module.FIX_NAMES:
            (self.special / name).write_text("", encoding="utf-8")

    def tearDown(self):
        self.temp.cleanup()

    def write_words(self, name: str, *lines: str) -> None:
        (self.words / name).write_text("\n".join(lines) + "\n", encoding="utf-8")

    def run_script(self) -> list[str]:
        self.assertEqual(self.module.main(["--mozc-src", str(self.mozc), "--dictionaries", str(self.dictionaries)]), 0)
        return (self.mozc / "data" / "dictionary_oss" / "dictionary_meltype.txt").read_text(encoding="utf-8").splitlines()

    def test_writes_words_that_mozc_does_not_have(self):
        self.write_words(
            "general.txt",
            "# コメント",
            "#",
            "競プロ\tCLASS NOUN\tREADING きょうぷろ",
            "ブルアカ\tCLASS PROPER_NOUN\tREADING ぶるあか",
            "一学期\tCLASS NUMBER\tREADING いちがっき",
            "やないの\tCLASS INTERJECTION\tREADING やないの",
            "畑\tCLASS NOUN\tREADING はたけ",
            "歯たけ\tCLASS NOUN\tREADING はたけ",
        )
        self.assertEqual(self.run_script(), [
            "きょうぷろ\t1851\t1851\t5000\t競プロ",
            "ぶるあか\t1920\t1920\t5000\tブルアカ",
            "いちがっき\t2043\t2043\t5000\t一学期",
            "やないの\t2591\t2591\t5000\tやないの",
            "はたけ\t1851\t1851\t5000\t歯たけ",
        ])

    def test_skips_words_meltype_adds_as_candidates_or_gives_to_the_user_dictionary(self):
        self.write_words(
            "general.txt",
            "氣\tCLASS NOUN\tVARIANT\tREADING き",
            "誤解生む\tCLASS VERB_GODAN_M\tREADING ごかいうむ",
            "ー＞\tCLASS NOUN\tREADING ー＞",
        )
        self.assertEqual(self.run_script(), [])

    def test_writes_words_spelled_in_letters(self):
        self.write_words("it.txt", "Linux\tCLASS NOUN\tSPELLING linux\tREADING りなっくす")
        self.assertEqual(self.run_script(), ["りなっくす\t1851\t1851\t7000\tLinux"])

    def test_writes_symbols_after_other_words(self):
        self.write_words("general.txt", "β\tCLASS SYMBOL\tREADING べーた RARE", "価格\tCLASS NOUN\tREADING かがく MISSPELLED\tREADING かかく")
        self.assertEqual(self.run_script(), ["べーた\t1851\t1851\t11000\tβ", "かがく\t1851\t1851\t7000\t価格", "かかく\t1851\t1851\t5000\t価格"])

    def test_writes_rare_readings_after_mozc_words(self):
        self.write_words("names.generated.txt", "愛旭\tCLASS PROPER_NOUN\tREADING あいあき RARE")
        self.assertEqual(self.run_script(), ["あいあき\t1920\t1920\t7000\t愛旭"])

    def test_writes_shortened_readings_after_the_short_word(self):
        self.write_words(
            "laws.txt",
            "民泊法\tCLASS PROPER_NOUN\tREADING みんぱくほう RARE",
            "住宅宿泊事業法\tCLASS PROPER_NOUN\tREADING みんぱくほう RARE SHORTENED",
        )
        self.assertEqual(self.run_script(), ["みんぱくほう\t1920\t1920\t7000\t民泊法", "みんぱくほう\t1920\t1920\t9000\t住宅宿泊事業法"])

    def test_writes_the_same_word_once_with_the_lower_cost(self):
        self.write_words("it.txt", "競プロ\tCLASS NOUN\tREADING きょうぷろ RARE")
        self.write_words("general.txt", "競プロ\tCLASS NOUN\tREADING きょうぷろ")
        self.assertEqual(self.run_script(), ["きょうぷろ\t1851\t1851\t5000\t競プロ"])

    def test_writes_engine_fixes_even_if_mozc_has_them(self):
        # 変換エンジンの補正の語句は、Mozc が知っているけど区切り方・スコアリングを間違える語句
        (self.special / "cheap-zenzai-clone.txt").write_text("\n".join([
            "# コメント",
            "畑\tCLASS NOUN\tREADING はたけ",
            "やないの\tCLASS INTERJECTION\tREADING やないの",
            "揚げ足取る\tCLASS VERB_GODAN_R\tREADING あげあしとる",
        ]) + "\n", encoding="utf-8")
        self.write_words("general.txt", "やないの\tCLASS INTERJECTION\tREADING やないの")
        self.assertEqual(self.run_script(), [
            "やないの\t2591\t2591\t3500\tやないの",
            "はたけ\t1851\t1851\t3500\t畑",
        ])


if __name__ == "__main__":
    unittest.main()
