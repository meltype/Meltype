# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
#
# Meltype.Core の調査の CLI (src/Meltype.Core.DevTools。--repro・--jht など)。Discord の bot (meltype/meltype-discord-bot) が、ビルド済みの版で打つのに使う。
# 同じ版の辞書 (meltype.dic)・Zenzai で打つよう、MELTYPE_DIC などを環境変数で渡す。
# deps.json は NuGet のパッケージの lock。Core・DevTools の PackageReference を変えたら作り直す:
#   nix build .#meltype-devtools.fetch-deps && ./result nix/meltype-devtools/deps.json
{
  lib,
  buildDotnetModule,
  dotnetCorePackages,
  meltypeVersion,
}:
buildDotnetModule {
  pname = "meltype-devtools";
  version = meltypeVersion;

  src = lib.fileset.toSource {
    root = ../..;
    fileset = lib.fileset.unions [
      ../../.editorconfig
      ../../global.json
      ../../nuget.config
      ../../src/Directory.Build.props
      ../../src/Meltype.Base
      ../../src/Meltype.Core
      ../../src/Meltype.Engine
      ../../src/Meltype.Core.DevTools
      ../../dictionaries/words
      ../../dictionaries/special
      ../../native/mozc/src
    ];
  };

  projectFile = "src/Meltype.Core.DevTools/Meltype.Core.DevTools.csproj";
  nugetDeps = ./deps.json;
  dotnet-sdk = dotnetCorePackages.sdk_11_0;
  dotnet-runtime = dotnetCorePackages.runtime_11_0;
  dotnetFlags = [ "-p:TreatWarningsAsErrors=true" ];
  executables = [ "Meltype.Core.DevTools" ];

  postFixup = ''
    mv $out/bin/Meltype.Core.DevTools $out/bin/meltype-devtools
  '';

  meta = {
    description = "Meltype.Core の調査の CLI (--repro など)";
    homepage = "https://github.com/meltype/Meltype";
    license = lib.licenses.gpl3Plus;
    mainProgram = "meltype-devtools";
    platforms = [
      "x86_64-linux"
      "aarch64-linux"
    ];
  };
}
