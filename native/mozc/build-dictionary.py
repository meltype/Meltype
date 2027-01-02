# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""固定版の Mozc 辞書を取得し、meltype.dic を生成する。"""

from __future__ import annotations

import bz2
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import urllib.request


ROOT = Path(__file__).resolve().parents[2]


def run(*args: str, cwd: Path | None = None) -> None:
    subprocess.run(args, cwd=cwd, check=True)


def fetch_sources(sources: Path, commit: str) -> tuple[Path, Path]:
    mozc_dir = sources / "mozc-data" / commit
    if not (mozc_dir / "src/data/dictionary_oss").is_dir():
        if mozc_dir.exists():
            shutil.rmtree(mozc_dir)
        mozc_dir.mkdir(parents=True)
        run("git", "init", "--quiet", str(mozc_dir))
        run("git", "-C", str(mozc_dir), "remote", "add", "origin", "https://github.com/google/mozc.git")
        run("git", "-C", str(mozc_dir), "config", "core.sparseCheckout", "true")
        sparse_checkout = mozc_dir / ".git/info/sparse-checkout"
        sparse_checkout.write_text("src/data/\n", encoding="utf-8")
        run("git", "-C", str(mozc_dir), "fetch", "--depth", "1", "origin", commit)
        run("git", "-C", str(mozc_dir), "checkout", "--quiet", "FETCH_HEAD")

    ut_dir = sources / "ut"
    ut_dir.mkdir(parents=True, exist_ok=True)
    manifest = ROOT / "native/mozc/UT_DICTIONARIES"
    for raw in manifest.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        name, ut_commit, expected_hash = line.split("\t")
        compressed = ut_dir / f"mozcdic-ut-{name}.txt.bz2"
        expanded = ut_dir / f"mozcdic-ut-{name}.txt"
        actual_hash = hashlib.sha256(compressed.read_bytes()).hexdigest() if compressed.is_file() else ""
        if actual_hash != expected_hash:
            url = f"https://raw.githubusercontent.com/utuhiro78/mozcdic-ut-{name}/{ut_commit}/mozcdic-ut-{name}.txt.bz2"
            temporary = compressed.with_suffix(compressed.suffix + ".download")
            try:
                urllib.request.urlretrieve(url, temporary)
                actual_hash = hashlib.sha256(temporary.read_bytes()).hexdigest()
                if actual_hash != expected_hash:
                    raise RuntimeError(f"SHA-256 mismatch for {name}: {actual_hash} != {expected_hash}")
                os.replace(temporary, compressed)
                expanded.unlink(missing_ok=True)
            finally:
                temporary.unlink(missing_ok=True)
        if not expanded.is_file():
            temporary = expanded.with_suffix(expanded.suffix + ".tmp")
            try:
                with bz2.open(compressed, "rb") as source, temporary.open("wb") as destination:
                    shutil.copyfileobj(source, destination)
                os.replace(temporary, expanded)
            finally:
                temporary.unlink(missing_ok=True)

    return mozc_dir, ut_dir


def main() -> int:
    commit = (ROOT / "native/mozc/MOZC_COMMIT").read_text(encoding="utf-8").strip()
    output = ROOT / "native/dictionary/meltype.dic"
    output.parent.mkdir(parents=True, exist_ok=True)
    # 取得データをホームに残さず、Mozc の commit ごとの蓄積を防ぐ。
    with TemporaryDirectory(prefix="meltype-dic-") as temporary:
        mozc_dir, ut_dir = fetch_sources(Path(temporary), commit)
        run(
            "dotnet",
            "run",
            "-c",
            "Release",
            "--project",
            str(ROOT / "src/Meltype.Core.DevTools"),
            "--",
            "--build-dictionary",
            str(mozc_dir / "src/data"),
            str(ROOT / "dictionaries"),
            str(output),
            str(ut_dir),
            cwd=ROOT,
        )
    print(f"Created {output}")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, RuntimeError, subprocess.CalledProcessError) as error:
        print(f"build-dictionary: {error}", file=sys.stderr)
        raise SystemExit(1) from error
