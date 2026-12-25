#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""native/engines.py のテスト。

Mozc のキットの代わりに、段のコマンドが小さい偽のキットを作って、mozc.data の組み立てと鍵を試す。本物の Mozc も Bazel も要らない。

python3 native/tests/test_engines.py
"""

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "engines.py"

# make-meltype-dictionary.py の代わり。語の辞書と補正の語句のファイルを、Mozc の辞書 (SEED) につなげて書く
MAKE_DICTIONARY = """
import argparse, pathlib
parser = argparse.ArgumentParser()
parser.add_argument("--mozc-src", type=pathlib.Path)
parser.add_argument("--dictionaries", type=pathlib.Path)
args = parser.parse_args()
files = sorted(args.dictionaries.rglob("*.txt"))
(args.mozc_src / "data/dictionary_oss/dictionary_meltype.txt").write_text("".join(f.read_text() for f in files))
"""


def load_module(root: Path, cache: Path):
    spec = importlib.util.spec_from_file_location("engines", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.ROOT = root
    module.cache_dir = lambda: cache
    return module


class EnginesTest(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name) / "repo"
        self.cache = Path(temporary.name) / "cache"
        for name in ["native/mozc/MOZC_COMMIT", "native/mozc/mozc.patch", "native/mozc/UT_DICTIONARIES",
                     "native/mozc/merge-ut-dictionary.py", "native/mozc/build-mozc.sh", "native/mozc/make-mozc-kit.py",
                     "native/engines.py"]:
            self.write(name, name)
        self.write("native/mozc/make-meltype-dictionary.py", MAKE_DICTIONARY)
        self.write("dictionaries/words/a.txt", "語\n")
        self.write("dictionaries/special/cheap-zenzai-clone.txt", "補正\n")
        self.engines = load_module(self.root, self.cache)

    def write(self, name: str, text: str) -> None:
        (self.root / name).parent.mkdir(parents=True, exist_ok=True)
        (self.root / name).write_text(text, encoding="utf-8")

    def make_kit(self) -> Path:
        """Mozc の段の代わりに、SEED と辞書に依存しない入力を Python の道具 ($PYTHON) でつなぐ 2 段のキット。"""
        kit = self.cache / "mozc-kit" / self.engines.kit_key()
        files = kit / "files"
        (files / "data/dictionary_oss").mkdir(parents=True)
        (files / "data/dictionary_oss/dictionary00.txt").write_text("Mozc の語\n")
        (files / "tool").mkdir()
        (files / "tool/join.py").write_text("import sys\nopen(sys.argv[1], 'w').write(''.join(open(f).read() for f in sys.argv[2:]))\n")
        middle = "bazel-out/bin/data/dictionary.txt"
        output = "bazel-out/bin/data_manager/oss/mozc.data"
        (kit / "recipe.json").write_text(json.dumps({
            "commands": [
                {"command": f'set -euo pipefail;"$PYTHON" tool/join.py {middle} data/dictionary_oss/dictionary00.txt '
                            f"data/dictionary_oss/dictionary_meltype.txt", "outputs": [middle]},
                {"command": f"set -euo pipefail;cp {middle} {output}", "outputs": [output]},
            ],
            "output": output,
        }))
        for name in ["mozc_server", *self.engines.LICENSES]:
            (kit / name).write_text(name)
        return kit

    def test_assembles_mozc_data_from_the_dictionaries_of_the_worktree(self):
        self.make_kit()
        server = self.engines.ensure_mozc()
        self.assertEqual("Mozc の語\n補正\n語\n", (server.parent / "mozc.data").read_text())
        self.assertEqual("mozc_server", server.read_text())

    def test_reassembles_when_a_dictionary_changes(self):
        self.make_kit()
        before = self.engines.ensure_mozc()
        self.write("dictionaries/special/cheap-zenzai-clone.txt", "別の補正\n")
        after = self.engines.ensure_mozc()
        self.assertNotEqual(before.parent, after.parent)
        self.assertEqual("Mozc の語\n別の補正\n語\n", (after.parent / "mozc.data").read_text())

    def test_kit_key_changes_with_the_mozc_patch(self):
        before = self.engines.kit_key()
        self.write("native/mozc/mozc.patch", "別のパッチ")
        self.assertNotEqual(before, self.engines.kit_key())

    def test_kit_key_does_not_change_with_engines_py(self):
        # キットを使う側を直しても、Mozc をビルドし直さなくてよい (mozc.data は組み立て直す)
        kit, data = self.engines.kit_key(), self.engines.data_key()
        self.write("native/engines.py", "直した engines.py")
        self.assertEqual(kit, self.engines.kit_key())
        self.assertNotEqual(data, self.engines.data_key())

    def test_failed_step_leaves_no_mozc_data(self):
        kit = self.make_kit()
        recipe = json.loads((kit / "recipe.json").read_text())
        recipe["commands"][1]["command"] = "set -euo pipefail;false"
        (kit / "recipe.json").write_text(json.dumps(recipe))
        with self.assertRaises(self.engines.EngineError):
            self.engines.ensure_mozc()
        self.assertEqual([], [p for p in (self.cache / "mozc").iterdir() if not p.name.startswith(".")])


if __name__ == "__main__":
    unittest.main()
