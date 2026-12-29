#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""native/engines.py のテスト。

build-mozc.sh の代わりに、ビルドした回数を数えて、テストが決めた鍵を書き添える偽のスクリプトを置き、Mozc をビルドし直す条件を試す。
本物の Mozc も Bazel も要らない (Linux・macOS)。

python3 native/tests/test_engines.py
"""

import contextlib
import importlib.util
import io
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

SCRIPT = Path(__file__).resolve().parents[1] / "engines.py"

# build-mozc.sh の代わり。native/mozc/built-key (テストが書く) を、ビルドしたものの engines-key にする
BUILD_MOZC = """
here="$(cd "$(dirname "$0")" && pwd)"
case "$(uname -s)" in Darwin) out="$here/bin/mac" ;; *) out="$here/bin/linux" ;; esac
mkdir -p "$out"
echo built >> "$here/builds"
echo mozc_server > "$out/mozc_server"
cp "$here/built-key" "$out/engines-key"
"""


class EnginesTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name) / "repo"
        spec = importlib.util.spec_from_file_location("engines", SCRIPT)
        self.engines = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.engines)
        self.engines.ROOT = self.root
        self.engines.cache_dir = lambda: Path(temporary.name) / "cache"
        for name in self.engines.MOZC_INPUTS:
            self.write(name, name)
        self.write("native/mozc/build-mozc.sh", BUILD_MOZC)
        self.write("dictionaries/words/a.txt", "語\n")
        self.write("dictionaries/special/cheap-zenzai-clone.txt", "補正\n")
        # ビルドの道具 (Bazel・clang など) はあることにする。無いときは test_missing_tools_*
        tools = mock.patch.object(self.engines.shutil, "which", lambda tool: f"/usr/bin/{tool}")
        tools.start()
        self.addCleanup(tools.stop)

    def write(self, name: str, text: str) -> None:
        (self.root / name).parent.mkdir(parents=True, exist_ok=True)
        (self.root / name).write_text(text, encoding="utf-8")

    def builds(self) -> int:
        path = self.root / "native/mozc/builds"
        return len(path.read_text().splitlines()) if path.exists() else 0

    def ensure_mozc_built_with_current_key(self) -> Path:
        self.write("native/mozc/built-key", self.engines.mozc_key())
        return self.engines.ensure_mozc()

    def test_builds_once_for_the_same_key(self):
        server = self.ensure_mozc_built_with_current_key()
        self.ensure_mozc_built_with_current_key()
        self.assertEqual("mozc_server\n", server.read_text())
        self.assertEqual(1, self.builds())

    def test_rebuilds_when_a_dictionary_changes(self):
        self.ensure_mozc_built_with_current_key()
        self.write("dictionaries/special/cheap-zenzai-clone.txt", "別の補正\n")
        self.ensure_mozc_built_with_current_key()
        self.assertEqual(2, self.builds())

    def test_rebuilds_when_a_dictionary_is_added(self):
        self.ensure_mozc_built_with_current_key()
        self.write("dictionaries/words/b.txt", "語\n")
        self.ensure_mozc_built_with_current_key()
        self.assertEqual(2, self.builds())

    def test_fails_when_the_inputs_changed_during_the_build(self):
        self.write("native/mozc/built-key", "ビルドを始めたときの鍵")
        with self.assertRaises(self.engines.EngineError):
            self.engines.ensure_mozc()

    def main_without_tools(self, environment: dict[str, str]) -> tuple[int, str]:
        stdout = io.StringIO()
        with mock.patch.object(self.engines.shutil, "which", lambda tool: None), mock.patch.dict(os.environ, environment), \
                contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(io.StringIO()):
            code = self.engines.main([])
        return code, stdout.getvalue()

    def test_missing_tools_are_reported_for_skipping(self):
        code, output = self.main_without_tools({"CI": ""})
        self.assertEqual(3, code)
        self.assertIn("perl", output)
        self.assertEqual(0, self.builds())

    def test_missing_tools_fail_in_ci(self):
        code, _ = self.main_without_tools({"CI": "true"})
        self.assertEqual(1, code)


if __name__ == "__main__":
    unittest.main()
