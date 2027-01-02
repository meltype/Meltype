# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
#
# meltype-devtools に MELTYPE_DIC・MELTYPE_ZENZAI_SERVER・MELTYPE_ZENZAI_MODEL の既定値を渡すラッパー。
{
  lib,
  runCommand,
  makeWrapper,
  meltype-devtools-unwrapped,
  meltype-dic,
  llama-server,
  zenz-model,
}:
runCommand "meltype-devtools-${meltype-devtools-unwrapped.version}"
  {
    nativeBuildInputs = [ makeWrapper ];
    meta = meltype-devtools-unwrapped.meta;
  }
  ''
    mkdir -p "$out/bin"
    makeWrapper "${meltype-devtools-unwrapped}/bin/meltype-devtools" "$out/bin/meltype-devtools" \
      --set-default MELTYPE_DIC "${meltype-dic}/meltype.dic" \
      --set-default MELTYPE_ZENZAI_SERVER "${lib.getExe' llama-server "llama-server"}" \
      --set-default MELTYPE_ZENZAI_MODEL "${zenz-model}"
  ''
