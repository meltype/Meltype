#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""build-mozc.sh がビルドした Mozc から、テストと DevTools が mozc.data を組み立てる Mozc のキットを作り、キャッシュに置く (native/engines.py)。

  python3 native/mozc/make-mozc-kit.py --mozc-src <Mozc の src> --built <mozc_server を置いたフォルダー> -- <Bazel のオプション>

キットの中身はこのファイルで決まるので、このファイルはキットの鍵に入る (engines.KIT_INPUTS)。キットを使う側 (native/engines.py) を
変えても、キットを作り直さなくてよい。
"""

from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import engines  # noqa: E402  (native/engines.py)

# make-meltype-dictionary.py が書く Mozc の辞書。これに依存する action を、キットで実行する段にする
SEED = "data/dictionary_oss/dictionary_meltype.txt"
DATASET = "//data_manager/oss:mozc_dataset_for_oss"


def make_kit(mozc_src: Path, bazel: str, options: list[str], built: Path) -> Path:
    """Bazel でビルドした Mozc (mozc_src) から、mozc.data の辞書に依存する段を実行する材料を集めて、キットにする。

    段は Bazel の action graph (aquery) から、SEED に依存する action を選ぶ (Mozc の BUILD を写さないので、Mozc の版が変わっても追従する)。
    段の入力のうち SEED に依存しないものを execroot からの相対パスのままキットに写し、コマンドもそのまま実行する。
    Python の道具 (py_binary) は、Bazel の起動スクリプトの代わりに、runfiles の _main にある .py を python で実行する。
    """
    def bazel_output(*command: str) -> str:
        return subprocess.run([bazel, *command, *options], cwd=mozc_src, check=True, capture_output=True, text=True).stdout

    graph = json.loads(bazel_output("aquery", f"deps({DATASET})", "--output=jsonproto"))
    execroot = Path(bazel_output("info", "execution_root").strip())
    fragments = {f["id"]: f for f in graph["pathFragments"]}

    def path_of(fragment: int) -> str:
        parts = []
        while fragment:
            parts.append(fragments[fragment]["label"])
            fragment = fragments[fragment].get("parentId")
        return "/".join(reversed(parts))

    artifacts = {a["id"]: path_of(a["pathFragmentId"]) for a in graph["artifacts"]}
    sets = {s["id"]: s for s in graph.get("depSetOfFiles", [])}
    expanded: dict[int, set[str]] = {}

    def files(set_id: int) -> set[str]:
        if set_id not in expanded:
            s = sets[set_id]
            expanded[set_id] = {artifacts[a] for a in s.get("directArtifactIds", [])}.union(
                *(files(child) for child in s.get("transitiveDepSetIds", [])))
        return expanded[set_id]

    actions = [{"inputs": set().union(*(files(s) for s in a.get("inputDepSetIds", []))),
                "outputs": [artifacts[o] for o in a.get("outputIds", [])],
                "arguments": a.get("arguments", []), "mnemonic": a["mnemonic"]} for a in graph["actions"]]
    # SEED に依存する action を集めてから、入力ができる順に並べる
    tainted, steps = {SEED}, []
    while ready := [a for a in actions if a not in steps and a["inputs"] & tainted]:
        steps += ready
        tainted.update(o for a in ready for o in a["outputs"])
    ordered: list[dict] = []
    while len(ordered) < len(steps):
        pending = {o for a in steps if a not in ordered for o in a["outputs"]}
        batch = [a for a in steps if a not in ordered and not a["inputs"] & pending]
        if not batch:
            raise engines.EngineError("mozc.data を組み立てる段の順序を決められません")
        ordered += batch
    if not ordered or not any(o.endswith("/mozc.data") for o in ordered[-1]["outputs"]):
        raise engines.EngineError(f"{SEED} から mozc.data までの段が見つかりません (Mozc の BUILD の形が変わった可能性があります)")

    final = engines.cache_dir() / "mozc-kit" / engines.kit_key()
    kit = engines.staging(final)
    copied: set[str] = set()

    def copy(relative: str, source: Path) -> None:
        if relative not in copied:
            copied.add(relative)
            (kit / "files" / relative).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, kit / "files" / relative)

    commands = []
    for step in ordered:
        if step["mnemonic"] != "Genrule" or step["arguments"][:2] != ["/bin/bash", "-c"]:
            raise engines.EngineError(f"genrule でない段は実行できません: {step['mnemonic']} {step['outputs']}")
        command = step["arguments"][2].replace("source external/bazel_tools/tools/genrule/genrule-setup.sh;", "")
        for relative in sorted(step["inputs"] - tainted):
            source = execroot / relative
            # genrule の準備のスクリプトと、Bazel が道具に渡す共有ライブラリ・runfiles のフォルダー (下で .py だけを写す) は要らない
            if relative.startswith("external/bazel_tools/") or "/_solib" in relative or relative.endswith(".runfiles"):
                continue
            if source.is_dir():
                raise engines.EngineError(f"段の入力がフォルダーです: {relative}")
            runfiles = execroot / f"{relative}.runfiles"
            if runfiles.is_dir() and source.read_bytes()[:2] == b"#!":
                # py_binary の起動スクリプト。_main の .py (Mozc のソース) を写して python で実行する
                main = runfiles / "_main"
                script = relative.split("/bin/", 1)[1] + ".py"
                if not (main / script).is_file():
                    raise engines.EngineError(f"{relative} の .py が見つかりません: {script}")
                for py in main.rglob("*.py"):
                    name = py.relative_to(main).as_posix()
                    if ".venv" not in name and "_stage2_bootstrap" not in name:
                        copy(name, py)
                command = re.sub(rf"(?<![\w/.-]){re.escape(relative)}(?=\s)", f'"$PYTHON" {script}', command)
                continue
            copy(relative, source)
        commands.append({"command": "set -euo pipefail;" + command, "outputs": step["outputs"]})
    (kit / "recipe.json").write_text(json.dumps({
        "commands": commands,
        "output": next(o for o in ordered[-1]["outputs"] if o.endswith("/mozc.data")),
    }, ensure_ascii=False, indent=1), encoding="utf-8")
    for name in [engines.server_name(), *engines.LICENSES]:
        shutil.copy2(built / name, kit / name)
    # mozc.data を組み立てるときにハードリンクするので、書き換えられないようにする
    for path in (kit / "files").rglob("*"):
        if path.is_file():
            path.chmod(path.stat().st_mode & ~0o222)
    return engines.publish(kit, final)


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--mozc-src", type=Path, required=True)
    parser.add_argument("--bazel", default="bazel")
    parser.add_argument("--built", type=Path, required=True, help="mozc_server とライセンスを置いたフォルダー")
    parser.add_argument("options", nargs="*", help="Bazel のオプション (-- の後に書く)")
    args = parser.parse_args(argv)
    try:
        print(make_kit(args.mozc_src, args.bazel, args.options, args.built))
    except engines.EngineError as error:
        print(f"エラー: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
