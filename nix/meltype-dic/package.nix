# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
#
# V2 変換エンジン (Meltype.Engine) 用の辞書 meltype.dic。
# Mozc のデータ (native/mozc/MOZC_COMMIT)・Mozc-UT 辞書 (native/mozc/UT_DICTIONARIES)・
# Meltype の辞書 (dictionaries/) から meltype-devtools --build-dictionary で生成する。
{
  lib,
  stdenvNoCC,
  fetchFromGitHub,
  fetchurl,
  linkFarm,
  bzip2,
  meltypeVersion,
  meltype-devtools,
}:
let
  commit = lib.trim (builtins.readFile ../../native/mozc/MOZC_COMMIT);
  hashes = import ../../native/mozc/MOZC_COMMIT.hash.nix;
  mozcSrc = fetchFromGitHub {
    owner = "google";
    repo = "mozc";
    rev = commit;
    hash = hashes.src;
    fetchSubmodules = true;
  };
  dictionariesSrc = lib.fileset.toSource {
    root = ../..;
    fileset = lib.fileset.unions [
      ../../dictionaries/words
      ../../dictionaries/special
      ../../dictionaries/engine
    ];
  };
  utDictionaries = linkFarm "mozc-ut-dictionaries" (
    map
      (
        line:
        let
          fields = lib.splitString "\t" line;
          name = builtins.elemAt fields 0;
          utCommit = builtins.elemAt fields 1;
        in
        {
          name = "mozcdic-ut-${name}.txt.bz2";
          path = fetchurl {
            url = "https://raw.githubusercontent.com/utuhiro78/mozcdic-ut-${name}/${utCommit}/mozcdic-ut-${name}.txt.bz2";
            sha256 = builtins.elemAt fields 2;
          };
        }
      )
      (
        builtins.filter (line: line != "" && !lib.hasPrefix "#" line) (
          lib.splitString "\n" (builtins.readFile ../../native/mozc/UT_DICTIONARIES)
        )
      )
  );
in
stdenvNoCC.mkDerivation {
  pname = "meltype-dic";
  version = meltypeVersion;

  dontUnpack = true;
  dontConfigure = true;

  nativeBuildInputs = [
    bzip2
    meltype-devtools
  ];

  buildPhase = ''
    runHook preBuild
    mkdir -p "$TMPDIR/ut"
    for f in ${utDictionaries}/*.txt.bz2; do
      base="$(basename "$f" .bz2)"
      bzip2 -dc "$f" > "$TMPDIR/ut/$base"
    done
    meltype-devtools --build-dictionary "${mozcSrc}/src/data" "${dictionariesSrc}/dictionaries" "$TMPDIR/meltype.dic" "$TMPDIR/ut"
    runHook postBuild
  '';

  installPhase = ''
    runHook preInstall
    install -Dm644 "$TMPDIR/meltype.dic" "$out/meltype.dic"
    runHook postInstall
  '';

  meta = {
    description = "Meltype V2 変換エンジン用辞書 (meltype.dic)";
    homepage = "https://github.com/meltype/Meltype";
    license = with lib.licenses; [
      gpl3Plus
      bsd3
    ];
    platforms = [
      "x86_64-linux"
      "aarch64-linux"
    ];
  };
}
