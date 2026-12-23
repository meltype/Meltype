#!/bin/sh
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
#
# Meltype の Linux 版を、パッケージマネージャーにリポジトリ (https://pkg.meltype.moe) を登録して入れる。
#   curl -fsSL https://meltype.moe/install.sh | sh              正式版
#   curl -fsSL https://meltype.moe/install.sh | sh -s -- --pre   プレリリースのチャンネル (正式版とプレリリースのうち新しいほう)
#   --manager <apt|dnf|pacman|flatpak> で、/etc/os-release で選ばずに、指定したパッケージマネージャーで入れる
#   (知らないディストリビューションで、apt などが使えるとき。flatpak は fcitx5 の Flatpak (org.fcitx.Fcitx5) の extension を入れる)
# 実行し直すと、指定したチャンネルに切り替える (--pre が無ければ正式版のチャンネル)。
# 書くファイルの名前と pacman.conf の段落の名前は、設定アプリ (src/Meltype.Core/Config/InstallSource.cs) が読むので変えない。
# curl | sh では stdin がこのスクリプトなので、パッケージマネージャーには確認を聞かせない (-y・--noconfirm)。
# POSIX sh で書く (Debian・Ubuntu の sh は dash)。
set -eu

# 公開鍵のフィンガープリント。pacman はこれで鍵を信頼する (pacman-key --lsign-key)。
# linux/build-pacman-repository.sh・build-flatpak-repository.sh が、署名鍵がこれと同じか確かめる
FINGERPRINT=684117655A8D1861B301E549A8D0AA87CA8920F5
SITE=https://pkg.meltype.moe
GUIDE=https://meltype.moe/guide/linux/

fail() {
  echo "エラー: $1" >&2
  exit 1
}

as_root() {
  if [ "$(id -u)" -eq 0 ]; then
    "$@"
  else
    sudo "$@"
  fi
}

# root で置くファイルを、一時フォルダーの中身から入れ替える (mode は 0644)
put() {
  as_root install -m 0644 "$1" "$2"
}

# ID を ID_LIKE より先に見る (SteamOS は ID_LIKE が arch だが、ルートが読み取り専用で pacman では入れられない)
detect() {
  # shellcheck disable=SC1091
  for id in $(. /etc/os-release && echo "${ID:-} ${ID_LIKE:-}"); do
    case "$id" in
      steamos) echo flatpak; return ;;
      debian | ubuntu) echo apt; return ;;
      fedora | rhel) echo dnf; return ;;
      arch) echo pacman; return ;;
      nixos) fail "NixOS は flake で入れます: $GUIDE" ;;
    esac
  done
  fail "このディストリビューションは自動で選べません。apt・dnf・pacman・flatpak が使えるなら、--manager で指定してください: $GUIDE"
}

install_apt() {
  curl -fsSL -o "$tmp/key.asc" "$SITE/apt/meltype-archive-key.asc"
  as_root install -d -m 0755 /etc/apt/keyrings
  put "$tmp/key.asc" /etc/apt/keyrings/meltype-archive-key.asc
  cat > "$tmp/meltype.sources" << EOF
Types: deb
URIs: $SITE/${path}apt
Suites: stable
Components: main
Architectures: amd64 arm64
Signed-By: /etc/apt/keyrings/meltype-archive-key.asc
EOF
  put "$tmp/meltype.sources" /etc/apt/sources.list.d/meltype.sources
  as_root apt-get update
  as_root env DEBIAN_FRONTEND=noninteractive apt-get install -y meltype
}

# .repo は curl で置く (dnf の config-manager は dnf4 と dnf5 で使い方が違い、RHEL 9 系では入っていないこともある)。
# dnf は登録した両方のリポジトリから新しい版を選ぶので、正式版の meltype.repo はどちらのチャンネルでも置く
install_dnf() {
  curl -fsSL -o "$tmp/meltype.repo" "$SITE/rpm/meltype.repo"
  put "$tmp/meltype.repo" /etc/yum.repos.d/meltype.repo
  if $pre; then
    curl -fsSL -o "$tmp/meltype-pre.repo" "$SITE/pre/rpm/meltype-pre.repo"
    put "$tmp/meltype-pre.repo" /etc/yum.repos.d/meltype-pre.repo
  else
    as_root rm -f /etc/yum.repos.d/meltype-pre.repo
  fi
  # install は入っている版を上げないので、入っていれば upgrade で上げる
  as_root dnf install -y --refresh meltype
  as_root dnf upgrade -y meltype
}

# pacman は先に書いたリポジトリのパッケージを使うので、[meltype] と [meltype-pre] の段落を消してから、選んだ段落を 1 つだけ足す。
# 取ってきた鍵が FINGERPRINT と違えば、lsign が失敗して止まる
install_pacman() {
  curl -fsSL -o "$tmp/key.asc" "$SITE/arch/meltype-archive-key.asc"
  as_root pacman-key --add "$tmp/key.asc"
  as_root pacman-key --lsign-key "$FINGERPRINT"
  # 段落は見出しから次の見出しまで。消した後の末尾の空行は詰める (実行し直すたびに空行が増えないように)
  awk '
    /^\[/ { skip = ($0 == "[meltype]" || $0 == "[meltype-pre]") }
    !skip { lines[n++] = $0 }
    END {
      while (n > 0 && lines[n - 1] == "") n--
      for (i = 0; i < n; i++) print lines[i]
    }
  ' /etc/pacman.conf > "$tmp/pacman.conf"
  # shellcheck disable=SC2016
  printf '\n[%s]\nServer = %s/%sarch/$arch\n' "$name" "$SITE" "$path" >> "$tmp/pacman.conf"
  # cp は入れ替え先の所有者と mode を残す
  as_root cp "$tmp/pacman.conf" /etc/pacman.conf
  as_root pacman -Syu --noconfirm --needed meltype
}

# Flatpak の extension のブランチは fcitx5 の Flatpak の拡張点の版なので、チャンネルは remote で分ける
install_flatpak() {
  if ! flatpak info org.fcitx.Fcitx5 > /dev/null 2>&1; then
    flatpak install -y flathub org.fcitx.Fcitx5
  fi
  flatpak remote-add --if-not-exists meltype "$SITE/flatpak/meltype.flatpakrepo"
  if $pre; then
    flatpak remote-add --if-not-exists meltype-pre "$SITE/pre/flatpak/meltype.flatpakrepo"
  fi
  flatpak install -y --reinstall "$name" org.fcitx.Fcitx5.Addon.Meltype
  if ! $pre && flatpak remotes --columns=name | grep -qx meltype-pre; then
    flatpak remote-delete meltype-pre
  fi
}

# 途中までしか届かなかったスクリプトを実行しないように、最後の行でまとめて呼ぶ
main() {
  pre=false
  manager=
  while [ $# -gt 0 ]; do
    case "$1" in
      --pre) pre=true ;;
      --manager)
        [ $# -ge 2 ] || fail "--manager には apt・dnf・pacman・flatpak のどれかを指定してください"
        manager="$2"
        shift
        ;;
      --manager=*) manager="${1#--manager=}" ;;
      *) fail "知らないオプションです: $1 (使えるのは --pre と --manager)" ;;
    esac
    shift
  done
  case "$manager" in
    '') manager="$(detect)" ;;
    apt | dnf | pacman | flatpak) ;;
    *) fail "--manager には apt・dnf・pacman・flatpak のどれかを指定してください: $manager" ;;
  esac
  command -v "$manager" > /dev/null || fail "$manager がありません"
  if $pre; then
    path=pre/
    name=meltype-pre
  else
    path=
    name=meltype
  fi
  command -v curl > /dev/null || fail "curl がありません"
  tmp="$(mktemp -d)"
  trap 'rm -rf "$tmp"' EXIT
  "install_$manager"
  echo
  echo "Meltype を入れました。ログアウトしてログインし直してから、入力ソース (IBus) か fcitx5 の設定で Meltype を追加してください: $GUIDE"
}

main "$@"
