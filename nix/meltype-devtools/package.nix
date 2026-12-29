# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
#
# Meltype.Core の調査の CLI (src/Meltype.Core.DevTools。--repro・--jht など)。Discord の bot (meltype/meltype-discord-bot) が、ビルド済みの版で打つのに使う。
# リポジトリの外で動くので、同じ版の Mozc・Zenzai で打つよう、mozc_server・llama-server・モデルの場所を --engines の JSON で渡す
# (native/engines.py が出力するものと同じ形。src/Meltype.Core.DevTools/EngineFiles.cs)。
# deps.json は NuGet のパッケージの lock。Core・DevTools の PackageReference を変えたら作り直す:
#   nix build .#meltype-devtools.fetch-deps && ./result nix/meltype-devtools/deps.json
{
  lib,
  writeText,
  buildDotnetModule,
  dotnetCorePackages,
  meltypeVersion,
  mozc-server,
  llama-server,
  zenz-model,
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
      ../../src/Meltype.MozcZenzaiEngine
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

  # makeWrapperArgs は空白で分けられるので、フラグと値を別々に足す
  makeWrapperArgs = [
    "--add-flags"
    "--engines"
    "--add-flags"
    (writeText "meltype-engines.json" (
      builtins.toJSON {
        mozc = "${mozc-server}/mozc_server";
        zenzai = {
          server = lib.getExe' llama-server "llama-server";
          model = "${zenz-model}";
        };
      }
    ))
  ];

  postFixup = ''
    mv $out/bin/Meltype.Core.DevTools $out/bin/meltype-devtools
  '';

  meta = {
    description = "Meltype.Core の調査の CLI (--repro など)";
    homepage = "https://github.com/meltype/Meltype";
    license = lib.licenses.gpl3Plus;
    mainProgram = "meltype-devtools";
    platforms = mozc-server.meta.platforms;
  };
}
