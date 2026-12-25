#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
"""テストと DevTools が使う変換エンジン (Mozc の mozc_server と mozc.data、Zenzai の llama-server と zenz のモデル) を用意する。

  python3 native/engines.py             # 無いものを取得・組み立て、場所を JSON で出力する (DevTools の Engines が実行する)
  python3 native/engines.py kit         # Mozc のキットを取得する。無ければ終了コード 1 (CI はビルドしてキットを作る)
  python3 native/engines.py pack <dir>  # CI がリリース engines に公開する asset を作る

作ったものは、元にしたファイルの中身の SHA-256 (鍵) の名前のフォルダーで、ユーザーごとのキャッシュに置く。
同じ中身の worktree どうしは同じフォルダーを使い、中身を変えた worktree はほかの worktree のものを使わない。

- Mozc のキット (mozc-kit/<鍵>/): mozc_server と、mozc.data のうち辞書に依存する段 (Bazel の action) を Bazel なしで
  実行する材料 (道具・辞書に依存しない入力・コマンド)。Mozc のビルドは Bazel のキャッシュが無いと 10 分かかるので、CI が main の
  キットをリリース engines に公開する。mozc.patch などを変えた worktree は、build-mozc.sh でビルドするとキャッシュにキットができる
  (native/mozc/make-mozc-kit.py)
- mozc.data (mozc/<鍵>/): キットの段を worktree の辞書で実行して組み立てる (40 秒前後)。Core は mozc_server の隣の mozc.data を読む
- Zenzai (zenzai/<鍵>/・zenz/<SHA-256>.gguf): llama-server は build-llama-server.sh のビルドか CI が公開したもの、モデルは Hugging Face から取る
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
RELEASE = "https://github.com/meltype/Meltype/releases/download/engines"
# キットの鍵に入れるファイル (ROOT からの相対パス)。キットの中身は、これと Mozc をビルドする環境 (CI は manylinux のコンテナ) で決まる
KIT_INPUTS = [
    "native/mozc/MOZC_COMMIT",
    "native/mozc/mozc.patch",
    "native/mozc/UT_DICTIONARIES",
    "native/mozc/merge-ut-dictionary.py",
    "native/mozc/build-mozc.sh",
    "native/mozc/make-mozc-kit.py",
]
# mozc.data の鍵に、キットの鍵と一緒に入れるファイル。make-meltype-dictionary.py が読む辞書のファイルを数え漏らさないよう、
# DATA_FOLDERS のファイルはすべて入れる
DATA_INPUTS = ["native/mozc/make-meltype-dictionary.py", "native/mozc/merge-ut-dictionary.py", "native/engines.py"]
DATA_FOLDERS = ["dictionaries/words", "dictionaries/special"]
ZENZAI_INPUTS = ["native/zenzai/zenzai.env", "native/zenzai/build-llama-server.sh"]
LICENSES = ["MOZC-CREDITS.html", "MOZC-LICENSE.txt", "MOZC-UT-NOTICE.txt"]


class EngineError(Exception):
    pass


def platform_name() -> str:
    machine = {"x86_64": "x64", "amd64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(platform.machine().lower())
    system = {"Linux": "linux", "Darwin": "mac", "Windows": "windows"}.get(platform.system())
    if not machine or not system:
        raise EngineError(f"対応していない OS・CPU です: {platform.system()} {platform.machine()}")
    return f"{system}-{machine}"


def server_name() -> str:
    return "mozc_server.exe" if platform.system() == "Windows" else "mozc_server"


def cache_dir() -> Path:
    if platform.system() == "Windows":
        return Path(os.environ["LOCALAPPDATA"]) / "Meltype" / "cache"
    return Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "meltype"


def digest(names: list[str], extra: list[str]) -> str:
    """ROOT からの相対パス names のファイルの名前と中身と、extra の文字列の SHA-256 (先頭 16 文字)。"""
    h = hashlib.sha256()
    for text in extra:
        h.update(text.encode() + b"\0")
    for name in names:
        path = ROOT / name
        if not path.is_file():
            raise EngineError(f"鍵に入れるファイルがありません: {path}")
        h.update(name.encode() + b"\0" + hashlib.sha256(path.read_bytes()).digest())
    return h.hexdigest()[:16]


def kit_key() -> str:
    return digest(KIT_INPUTS, [platform_name()])


def data_key() -> str:
    files = sorted(p.relative_to(ROOT).as_posix() for folder in DATA_FOLDERS for p in (ROOT / folder).rglob("*") if p.is_file())
    return digest(DATA_INPUTS + files, [kit_key()])


def zenzai_key() -> str:
    return digest(ZENZAI_INPUTS, [platform_name()])


def zenzai_env() -> dict[str, str]:
    lines = (ROOT / "native/zenzai/zenzai.env").read_text(encoding="utf-8").splitlines()
    return dict(line.split("=", 1) for line in lines if line and not line.startswith("#"))


def staging(final: Path) -> Path:
    """final と同じフォルダーの、作りかけのフォルダー。できたら publish で final にする (途中で止まっても、できたように見せない)。"""
    final.parent.mkdir(parents=True, exist_ok=True)
    return Path(tempfile.mkdtemp(dir=final.parent, prefix=".partial-"))


def publish(temporary: Path, final: Path) -> Path:
    if final.exists():
        shutil.rmtree(final)
    temporary.rename(final)
    return final


def link(source: Path, target: Path) -> None:
    """source を target にハードリンクする (できなければコピー)。"""
    target.parent.mkdir(parents=True, exist_ok=True)
    try:
        os.link(source, target)
    except OSError:
        shutil.copy2(source, target)


def link_tree(source: Path, destination: Path) -> None:
    for path in source.rglob("*"):
        if path.is_file():
            link(path, destination / path.relative_to(source))


def download(name: str, destination: Path) -> bool:
    """リリース engines の asset name (tar.gz) を destination に展開する。無ければ False。"""
    try:
        response = urllib.request.urlopen(f"{RELEASE}/{name}", timeout=60)
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return False
        raise
    temporary = staging(destination)
    with response, tempfile.TemporaryFile() as archive:
        shutil.copyfileobj(response, archive)
        archive.seek(0)
        with tarfile.open(fileobj=archive, mode="r:gz") as tar:
            tar.extractall(temporary, filter="data")
    publish(temporary, destination)
    return True


# --- Mozc ------------------------------------------------------------------------------------


def ensure_kit() -> Path:
    key = kit_key()
    kit = cache_dir() / "mozc-kit" / key
    if (kit / "recipe.json").is_file() or download(f"mozc-kit-{key}-{platform_name()}.tar.gz", kit):
        return kit
    raise EngineError(
        f"Mozc のキット (鍵 {key}) が、キャッシュにもリリース engines にもありません。mozc.patch・MOZC_COMMIT などを変えた worktree は、"
        "native/mozc/build-mozc.sh でビルドしてください (キャッシュにキットができます。Bazel のキャッシュが無いと 10 分ほどかかります)")


def ensure_mozc() -> Path:
    if platform.system() == "Windows":
        # Windows のキットはまだ無い (Build-Mozc.ps1 はキットを作らない)。Build-Mozc.ps1 がビルドした mozc_server.exe と mozc.data を使う
        server = ROOT / "native/mozc/bin" / server_name()
        if not server.is_file():
            raise EngineError(f"{server} がありません。native/mozc/Build-Mozc.ps1 でビルドしてください")
        return server
    folder = cache_dir() / "mozc" / data_key()
    if (folder / "mozc.data").is_file():
        return folder / server_name()
    kit = ensure_kit()
    recipe = json.loads((kit / "recipe.json").read_text(encoding="utf-8"))
    work = staging(folder)
    try:
        link_tree(kit / "files", work)
        subprocess.run([sys.executable, ROOT / "native/mozc/make-meltype-dictionary.py", "--mozc-src", work, "--dictionaries", ROOT / "dictionaries"],
                       check=True, stdout=subprocess.DEVNULL)
        environment = {**os.environ, "PYTHON": sys.executable, "PYTHONPATH": str(work)}
        for step in recipe["commands"]:
            for output in step["outputs"]:
                (work / output).parent.mkdir(parents=True, exist_ok=True)
            result = subprocess.run(["bash", "-c", step["command"]], cwd=work, env=environment, capture_output=True, text=True)
            if result.returncode:
                raise EngineError(f"mozc.data を組み立てる段が失敗しました: {step['outputs']}\n{result.stderr[-2000:]}")
        built = staging(folder)
        (work / recipe["output"]).rename(built / "mozc.data")
        for name in [server_name(), *LICENSES]:
            link(kit / name, built / name)
        publish(built, folder)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    return folder / server_name()


# --- Zenzai ----------------------------------------------------------------------------------


def ensure_zenzai() -> dict[str, str] | None:
    """llama-server と zenz のモデル。llama-server の取得が無い OS (Linux 以外) では None。"""
    if platform.system() != "Linux":
        return None
    return {"server": str(ensure_llama_server() / "llama-server"), "model": str(ensure_model(zenzai_env()))}


def ensure_llama_server() -> Path:
    env = zenzai_env()
    key = zenzai_key()
    folder = cache_dir() / "zenzai" / key
    if not (folder / "llama-server").is_file():
        built = ROOT / "native/zenzai/bin" / f"linux-{env['LLAMA_BUILD']}"
        if (built / "llama-server").is_file():
            temporary = staging(folder)
            link_tree(built, temporary)
            publish(temporary, folder)
        elif not download(f"llama-server-{key}-{platform_name()}.tar.gz", folder):
            raise EngineError(f"Zenzai の llama-server (鍵 {key}) がリリース engines にありません。native/zenzai/build-llama-server.sh でビルドしてください")
    return folder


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


def pack(destination: Path) -> None:
    """キャッシュのキットと llama-server を、リリース engines の asset (tar.gz) にする。"""
    destination.mkdir(parents=True, exist_ok=True)
    name = platform_name()
    archives = [(ensure_kit(), f"mozc-kit-{kit_key()}-{name}.tar.gz")]
    if platform.system() == "Linux":
        archives.append((ensure_llama_server(), f"llama-server-{zenzai_key()}-{name}.tar.gz"))
    for folder, archive in archives:
        with tarfile.open(destination / archive, "w:gz") as tar:
            for path in sorted(folder.iterdir()):
                tar.add(path, arcname=path.name)
        print(destination / archive)


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command")
    sub.add_parser("kit", help="Mozc のキットを取得する。無ければ終了コード 1")
    packing = sub.add_parser("pack", help="リリース engines に公開する asset を作る")
    packing.add_argument("destination", type=Path)
    args = parser.parse_args(argv)
    try:
        if args.command == "kit":
            ensure_kit()
        elif args.command == "pack":
            pack(args.destination)
        else:
            print(json.dumps({"mozc": str(ensure_mozc()), "zenzai": ensure_zenzai()}))
    except EngineError as error:
        print(f"エラー: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
