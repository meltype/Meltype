#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""meltype-tty の、端末のバイト列をキーに分ける処理・パスワード欄の判定・重ねる表示・子の出力との重なりを、共有ライブラリなしで確かめる。"""

import ctypes
import importlib.machinery
import importlib.util
import json
import os
import pty
import select
import signal
import termios
import time
import traceback
import unittest
from pathlib import Path
from unittest import mock

source = Path(__file__).resolve().parent / "meltype-tty"
loader = importlib.machinery.SourceFileLoader("meltype_tty", str(source))
tty_front = importlib.util.module_from_spec(importlib.util.spec_from_loader("meltype_tty", loader))
loader.exec_module(tty_front)


def keys_of(data):
    keys, rest = tty_front.split_keys(data)
    assert rest == "", rest
    return keys


class SplitKeysTests(unittest.TestCase):
    def test_characters_and_controls(self):
        self.assertEqual(keys_of("a \r\x7f\x03"), [
            ("a", {"ch": ord("a")}), (" ", {"vk": 0x20, "ch": 0x20}), ("\r", {"vk": 0x0D}),
            ("\x7f", {"vk": 0x08}), ("\x03", {"vk": ord("C"), "ctrl": True})])

    def test_escape_sequences(self):
        self.assertEqual(keys_of("\x1b[D\x1b[Z\x1b[3~"), [
            ("\x1b[D", {"vk": 0x25, "shift": False}), ("\x1b[Z", {"vk": 0x09, "shift": True}),
            ("\x1b[3~", {"vk": 0x2E, "shift": False})])

    def test_unknown_sequence_is_passed_as_is(self):
        self.assertEqual(keys_of("\x1b[15;5~"), [("\x1b[15;5~", None)])

    def test_paste_is_passed_as_is(self):
        self.assertEqual(keys_of("\x1b[200~kyouha\x1b[201~a"), [("\x1b[200~kyouha\x1b[201~", None), ("a", {"ch": ord("a")})])

    def test_split_reads_are_joined(self):
        keys, rest = tty_front.split_keys("a\x1b[")
        self.assertEqual((keys, rest), ([("a", {"ch": ord("a")})], "\x1b["))
        self.assertEqual(keys_of(rest + "D"), [("\x1b[D", {"vk": 0x25, "shift": False})])
        keys, rest = tty_front.split_keys("\x1b[200~kyou")
        self.assertEqual((keys, rest), ([], "\x1b[200~kyou"))

    def test_mouse_report_is_passed_as_is(self):
        self.assertEqual(keys_of("\x1b[M !!a"), [("\x1b[M !!", None), ("a", {"ch": ord("a")})])

    def test_escape_and_alt(self):
        self.assertEqual(keys_of("\x1b"), [("\x1b", {"vk": 0x1B})])
        self.assertEqual(keys_of("\x1bx"), [("\x1bx", {"ch": ord("x"), "alt": True})])


class TraitsTests(unittest.TestCase):
    def test_password_prompt_and_return_to_shell(self):
        master, child = os.openpty()
        try:
            attrs = termios.tcgetattr(child)
            # sudo・ssh・getpass: エコーを止めて 1 行ずつ読む。
            attrs[3] = (attrs[3] | termios.ICANON) & ~termios.ECHO
            termios.tcsetattr(child, termios.TCSANOW, attrs)
            self.assertEqual(tty_front.field_traits(master), ["Terminal", "Password"])
            # ふつうの行入力 (cat など) に戻る。
            attrs[3] |= termios.ECHO
            termios.tcsetattr(child, termios.TCSANOW, attrs)
            self.assertEqual(tty_front.field_traits(master), ["Terminal"])
            # vim・less・readline: エコーも行入力も止める。
            attrs[3] &= ~(termios.ECHO | termios.ICANON)
            termios.tcsetattr(child, termios.TCSANOW, attrs)
            self.assertEqual(tty_front.field_traits(master), ["Terminal"])
        finally:
            os.close(master)
            os.close(child)

    def test_unavailable_terminal_mode_is_treated_as_password(self):
        reader, writer = os.pipe()
        try:
            self.assertEqual(tty_front.field_traits(reader), ["Terminal", "Password"])
        finally:
            os.close(reader)
            os.close(writer)


class OverlayTests(unittest.TestCase):
    def test_width_counts_wide_characters(self):
        view = {"text": "かな", "clauses": [], "converting": False, "candidates": None,
                "typedKeys": "", "spellingSuggestion": None, "hint": None}
        self.assertEqual(tty_front.overlay(view)[1], 4)

    def test_candidates(self):
        view = {"text": "漢字", "clauses": ["漢字"], "selectedClause": 0, "converting": True,
                "candidates": {"items": ["漢字", "感じ"], "numbered": True, "selected": 0}}
        self.assertEqual(tty_front.overlay(view)[1], 4 + len(" 1.") + 4 + len(" 2.") + 4)

    def test_control_characters_are_not_written(self):
        # 候補の制御文字 (改行・ESC・C1) は端末に出さない。ZWJ を含む絵文字はそのまま
        view = {"text": "a\x1b[2J", "clauses": ["曲\n名"], "selectedClause": 0, "converting": True,
                "candidates": {"items": ["曲\x9b2J", "👩‍💻"], "numbered": False, "selected": 0}}
        shown, _ = tty_front.overlay(view)
        self.assertNotIn("\n", shown)
        self.assertNotIn("\x9b", shown)
        self.assertNotIn("\x1b[2J", shown)
        self.assertIn("曲名", shown)
        self.assertIn("👩‍💻", shown)


class FakeCore:
    """共有ライブラリの代わり。a で「あ」を打ち始め、b でそれを「確定」と確定して「い」を打ち始める。確定を頼まれたら、変換中の文字を「頼まれた確定」と確定する。"""

    def __init__(self):
        self.text = ""
        self.reply = None

    def handle(self, _host, event):
        event = json.loads(event)
        character = event.get("key", {}).get("ch")
        commits = []
        if character == ord("a"):
            self.text = "あ"
        elif character == ord("b"):
            commits, self.text = ["確定"], "い"
        elif event["type"] == "CommitRequested" and self.text:
            commits, self.text = ["頼まれた確定"], ""
        view = {"text": self.text, "clauses": [], "selectedClause": 0, "converting": False, "candidates": None,
                "typedKeys": None, "spellingSuggestion": None, "hint": None}
        result = {"consumed": character in (ord("a"), ord("b")), "view": view if self.text else None,
                  "commits": [{"text": text, "moveCaretBack": 0} for text in commits]}
        # 呼び出し元が読み終わるまで、返した文字列を残す
        self.reply = ctypes.create_string_buffer(json.dumps({"result": result}).encode())
        return ctypes.addressof(self.reply)


class ChildOutputTests(unittest.TestCase):
    """本物の pty で main を動かす。子は cat で、確定した文字のエコーが子の出力として返ってくる。"""

    def setUp(self):
        pid, self.terminal = pty.fork()
        if pid == 0:
            try:
                library = mock.Mock()
                library.meltype_ime_handle.side_effect = FakeCore().handle
                with mock.patch.object(tty_front.ctypes, "CDLL", return_value=library):
                    tty_front.main(["--", "cat"])
            except BaseException:
                traceback.print_exc()
            finally:
                os._exit(0)
        self.addCleanup(os.waitpid, pid, 0)
        self.addCleanup(os.kill, pid, signal.SIGKILL)
        self.addCleanup(os.close, self.terminal)
        # main は端末を raw にするときに、それまでの入力を捨てるので、raw になってから打つ
        deadline = time.monotonic() + 10
        while termios.tcgetattr(self.terminal)[3] & termios.ICANON:
            self.assertLess(time.monotonic(), deadline, "main が端末を raw にしない")
            time.sleep(0.01)

    def type_until(self, keys, *expected):
        """keys を打ち、打った後の端末の出力に expected がこの順に出るまで待つ。"""
        os.write(self.terminal, keys.encode())
        output = b""
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            if select.select([self.terminal], [], [], 0.1)[0]:
                output += os.read(self.terminal, 65536)
            rest = output.decode(errors="ignore")
            for text in expected:
                _, found, rest = rest.partition(text)
                if not found:
                    break
            else:
                return
        self.fail(f"{expected} がこの順に出ない: {output.decode(errors='replace')!r}")

    def test_composition_is_shown_again_after_child_output(self):
        self.type_until("a", "あ")
        # 「い」を描いた後に「確定」のエコーが届いて消えるので、エコーの後にもう一度描く
        self.type_until("b", "確定", "い")

    def test_paste_after_child_output_follows_the_composition(self):
        self.type_until("a", "あ")
        self.type_until("b", "確定")
        self.type_until("\x1b[200~貼り付け\x1b[201~", "頼まれた確定", "貼り付け")


if __name__ == "__main__":
    unittest.main()
