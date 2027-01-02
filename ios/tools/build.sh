#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Meltype Contributors
#
# iOS 版をビルドする (macOS・Xcode・.NET SDK・XcodeGen が要る)。native/dictionary/meltype.dic を先に用意しておく。
#   ios/tools/build.sh prepare  Core を NativeAOT にし、Meltype.xcodeproj を作る
#   ios/tools/build.sh ipa      prepare のあと、署名していない ios/build/Meltype-unsigned.ipa を作る
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/../.."
root="$PWD"
out="$root/ios/build"

framework() {
  local rid="$1" platform="$2"
  local publish="$out/publish-$rid" bundle="$out/$rid/MeltypeNative.framework"
  # DisableUnsupportedError・PublishAotUsingRuntimePack: iOS のワークロードを使わずに、ふつうの net11.0 のプロジェクトを iOS 向けの NativeAOT にする
  # InvariantGlobalization: iOS には .NET が読める ICU が無い
  # ConcurrentGarbageCollection: 背景の GC のスレッドと作業領域の分だけメモリを減らす
  dotnet publish src/Meltype.Core.CApi -c Release -r "$rid" -o "$publish" \
    -p:PublishAot=true -p:NativeLib=Shared -p:StripSymbols=true \
    -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true \
    -p:InvariantGlobalization=true -p:ConcurrentGarbageCollection=false -p:OptimizationPreference=Size
  rm -rf "$bundle"
  mkdir -p "$bundle"
  cp "$publish"/*MeltypeNative.dylib "$bundle/MeltypeNative"
  install_name_tool -id @rpath/MeltypeNative.framework/MeltypeNative "$bundle/MeltypeNative"
  plutil -create xml1 "$bundle/Info.plist"
  plutil -insert CFBundleExecutable -string MeltypeNative "$bundle/Info.plist"
  plutil -insert CFBundleIdentifier -string app.meltype.ios.native "$bundle/Info.plist"
  plutil -insert CFBundleName -string MeltypeNative "$bundle/Info.plist"
  plutil -insert CFBundlePackageType -string FMWK "$bundle/Info.plist"
  plutil -insert CFBundleShortVersionString -string 1.0 "$bundle/Info.plist"
  plutil -insert CFBundleVersion -string 1 "$bundle/Info.plist"
  plutil -insert MinimumOSVersion -string 16.0 "$bundle/Info.plist"
  plutil -insert CFBundleSupportedPlatforms -json "[\"$platform\"]" "$bundle/Info.plist"
  codesign --force --sign - "$bundle"
}

prepare() {
  test -f native/dictionary/meltype.dic || { echo 'native/dictionary/meltype.dic がありません (native/mozc/README.md)' >&2; exit 1; }
  mkdir -p "$out"
  framework ios-arm64 iPhoneOS
  framework iossimulator-arm64 iPhoneSimulator
  rm -rf "$out/MeltypeNative.xcframework"
  xcodebuild -create-xcframework \
    -framework "$out/ios-arm64/MeltypeNative.framework" \
    -framework "$out/iossimulator-arm64/MeltypeNative.framework" \
    -output "$out/MeltypeNative.xcframework"

  # アイコンは設定アプリと同じ絵から作る
  local icon="$out/Assets.xcassets/AppIcon.appiconset"
  mkdir -p "$icon"
  sips -z 1024 1024 mac/Resources/Settings/icon.png --out "$icon/icon.png" >/dev/null
  echo '{"info":{"author":"xcode","version":1}}' > "$out/Assets.xcassets/Contents.json"
  echo '{"images":[{"filename":"icon.png","idiom":"universal","platform":"ios","size":"1024x1024"}],"info":{"author":"xcode","version":1}}' > "$icon/Contents.json"

  (cd ios && xcodegen generate)
}

ipa() {
  prepare
  xcodebuild -project ios/Meltype.xcodeproj -scheme Meltype -configuration Release -sdk iphoneos \
    -derivedDataPath "$out/derived-device" CODE_SIGNING_ALLOWED=NO build
  rm -rf "$out/Payload" "$out/Meltype-unsigned.ipa"
  mkdir "$out/Payload"
  cp -R "$out/derived-device/Build/Products/Release-iphoneos/Meltype.app" "$out/Payload/"
  (cd "$out" && zip -qry Meltype-unsigned.ipa Payload)
}

case "${1:-}" in
  prepare) prepare ;;
  ipa) ipa ;;
  *) echo "使い方: $0 prepare|ipa" >&2; exit 1 ;;
esac
