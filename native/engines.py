#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""テストと DevTools が使う変換エンジン (Mozc の mozc_server と mozc.data、Zenzai の llama-server と zenz のモデル) を用意する。

  python3 native/engines.py            # 無いものをビルド・取得し、場所を JSON で出力する (DevTools の Engines が実行する)
  python3 native/engines.py mozc-key   # Mozc の鍵を出力する (build-mozc.sh がビルドしたものに書き添える)

- Mozc: この worktree の native/mozc/bin/<OS>/ (build-mozc.sh の出力)。そこの engines-key (build-mozc.sh がビルドを始めたときの
  Mozc の鍵) が今の鍵と違えば、build-mozc.sh でビルドし直す。鍵は、Mozc の版・パッチと辞書のファイルの中身の SHA-256。
  build-mozc.sh は Mozc を置く場所 (~/mozc) を worktree の間で共有するので、2 つ同時に動かないようロックを取る。
  Bazel の作業フォルダーも共有するので、ほかの worktree がビルドした後なら、違うところだけをビルドする (Bazel のキャッシュが無いと 10 分ほど)
- Zenzai (Linux だけ): llama-server は native/zenzai/bin/linux-<版>/ (build-llama-server.sh の出力。無ければビルドする)。
  zenz のモデルはユーザーごとのキャッシュに、SHA-256 の名前で置く
- Windows: native/mozc/Build-Mozc.ps1 でビルドした native/mozc/bin/mozc_server.exe。ビルドはしない

ビルドに要る道具が無ければ、理由を標準出力に書いて終了コード 3 で終わる (DevTools の Engines は、変換エンジンを使うテストを skip する)。
環境変数 CI があれば、道具が無いのも失敗 (終了コード 1) にする (CI で変換エンジンのテストが黙って skip されないように)。
"""

from __future__ import annotations

import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
import tempfile
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
# Mozc の鍵に入れるファイル (ROOT からの相対パス)。make-meltype-dictionary.py が読む辞書のファイルを数え漏らさないよう、
# MOZC_FOLDERS のファイルはすべて入れる
MOZC_INPUTS = [
    "native/mozc/MOZC_COMMIT",
    "native/mozc/mozc.patch",
    "native/mozc/UT_DICTIONARIES",
    "native/mozc/merge-ut-dictionary.py",
    "native/mozc/make-meltype-dictionary.py",
    "native/mozc/build-mozc.sh",
]
MOZC_FOLDERS = ["dictionaries/words", "dictionaries/special"]


class EngineError(Exception):
    pass


class MissingTools(Exception):
    pass


def cache_dir() -> Path:
    return Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "meltype"


def mozc_key() -> str:
    files = sorted(p.relative_to(ROOT).as_posix() for folder in MOZC_FOLDERS for p in (ROOT / folder).rglob("*") if p.is_file())
    h = hashlib.sha256()
    for name in MOZC_INPUTS + files:
        path = ROOT / name
        if not path.is_file():
            raise EngineError(f"Mozc の鍵に入れるファイルがありません: {path}")
        h.update(name.encode() + b"\0" + hashlib.sha256(path.read_bytes()).digest())
    return h.hexdigest()


def build(script: str, tools: list[str]) -> None:
    """tools は、script を動かすのに要る PATH のコマンド。"""
    missing = [tool for tool in tools if not shutil.which(tool)]
    if missing:
        raise MissingTools(f"{script} でビルドするのに要る {'・'.join(missing)} がありません")
    print(f"ビルドします: {script}", file=sys.stderr)
    # 標準出力は JSON に使うので、ビルドの出力は標準エラー出力に出す
    if subprocess.run(["bash", ROOT / script], stdout=sys.stderr).returncode:
        raise EngineError(f"ビルドが失敗しました: {script}")


# --- Mozc ------------------------------------------------------------------------------------


def ensure_mozc() -> Path:
    if platform.system() == "Windows":
        server = ROOT / "native/mozc/bin/mozc_server.exe"
        if not server.is_file():
            raise EngineError(f"{server} がありません。native/mozc/Build-Mozc.ps1 でビルドしてください")
        return server
    folder = ROOT / "native/mozc/bin" / ("mac" if platform.system() == "Darwin" else "linux")
    stamp = folder / "engines-key"

    def built() -> bool:
        return stamp.is_file() and stamp.read_text(encoding="utf-8").strip() == mozc_key()

    if not built():
        import fcntl

        lock = cache_dir() / "mozc.lock"
        lock.parent.mkdir(parents=True, exist_ok=True)
        with lock.open("w") as file:
            fcntl.flock(file, fcntl.LOCK_EX)
            # 待っている間に、同じ worktree のほかの engines.py (テストと DevTools を同時に動かしたとき) がビルドしていることがある
            if not built():
                # Linux の Bazel は PATH の cc を C / C++ のコンパイラーに使う (clang でなくてもビルドできる)
                compiler = "xcrun" if platform.system() == "Darwin" else "cc"
                build("native/mozc/build-mozc.sh", [os.environ.get("BAZEL", "bazel"), "git", "perl", compiler])
        if not built():
            raise EngineError("build-mozc.sh がビルドしている間に、Mozc の版・パッチか辞書が変わりました。もう一度実行してください")
    return folder / "mozc_server"


# --- Zenzai ----------------------------------------------------------------------------------


def zenzai_env() -> dict[str, str]:
    lines = (ROOT / "native/zenzai/zenzai.env").read_text(encoding="utf-8").splitlines()
    return dict(line.split("=", 1) for line in lines if line and not line.startswith("#"))


def ensure_zenzai() -> dict[str, str] | None:
    """llama-server と zenz のモデル。llama-server をビルドしない OS (Linux 以外) では None。"""
    if platform.system() != "Linux":
        return None
    env = zenzai_env()
    server = ROOT / "native/zenzai/bin" / f"linux-{env['LLAMA_BUILD']}" / "llama-server"
    if not server.is_file():
        build("native/zenzai/build-llama-server.sh", ["curl", "cmake", "c++", "readelf"])
    return {"server": str(server), "model": str(ensure_model(env))}


def ensure_model(env: dict[str, str]) -> Path:
    """zenz のモデル。native/build-core-linux.sh・CI (linux-zenzai) が native/zenzai/cache に取ったものがあれば使い、無ければ Hugging Face から取る。"""
    model = cache_dir() / "zenz" / f"{env['ZENZ_SHA256']}.gguf"
    if model.is_file():
        return model
    model.parent.mkdir(parents=True, exist_ok=True)
    fetched = ROOT / "native/zenzai/cache" / env["ZENZ_NAME"]
    url = f"https://huggingface.co/Miwa-Keita/zenz-v3.2-small-gguf/resolve/{env['ZENZ_COMMIT']}/ggml-model-Q5_K_M.gguf"
    h = hashlib.sha256()
    with tempfile.NamedTemporaryFile(dir=model.parent, delete=False) as stream:
        with fetched.open("rb") if fetched.is_file() else urllib.request.urlopen(url, timeout=60) as source:
            while chunk := source.read(1 << 20):
                h.update(chunk)
                stream.write(chunk)
    if h.hexdigest() != env["ZENZ_SHA256"]:
        os.unlink(stream.name)
        raise EngineError(f"zenz のモデルの SHA-256 が zenzai.env と合いません: {fetched if fetched.is_file() else url}")
    os.chmod(stream.name, 0o644)
    os.rename(stream.name, model)
    return model


def main(argv: list[str]) -> int:
    try:
        if argv == ["mozc-key"]:
            print(mozc_key())
        elif not argv:
            print(json.dumps({"mozc": str(ensure_mozc()), "zenzai": ensure_zenzai()}))
        else:
            print(__doc__, file=sys.stderr)
            return 2
    except MissingTools as error:
        if os.environ.get("CI"):
            print(f"エラー: {error}", file=sys.stderr)
            return 1
        print(error)
        return 3
    except EngineError as error:
        print(f"エラー: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
