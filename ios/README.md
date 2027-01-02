# Meltype for iOS — 試作版

iPhone・iPad のキーボード (Custom Keyboard Extension)。判定・変換・学習は、ほかの OS と同じ `Meltype.Core` (NativeAOT) と `meltype.dic` を使う。まだ配布していない。

## できること

- 日本語 QWERTY での日英自動判別・ライブ変換、英字 QWERTY、数字・記号
- 候補の欄 (タップすると、その文節までを確定する)
- 空白キーの長押し + 左右: 変換中は文節の区切り、入力していないときはカーソルを動かす
- 「あ / A」のキーで日本語・英数を切り替える

変換・学習は端末の中だけで行う。「フルアクセス」は求めないので、iOS がキーボードの通信を止める。

## まだ無いもの

12 キー・フリック入力、設定画面、ユーザー辞書の登録、絵文字、触覚フィードバック、物理キーボード、Zenzai (iOS では別のプロセスを起動できない)。

## ビルド

macOS・Xcode・.NET SDK 11・XcodeGen と、`native/dictionary/meltype.dic` ([作り方](../native/mozc/README.md)) が要る。

```bash
ios/tools/build.sh prepare # Core を iOS 向けにし、ios/Meltype.xcodeproj を作る
ios/tools/build.sh ipa     # 署名していない ios/build/Meltype-unsigned.ipa も作る
```

Mac が無いときは、ワークフロー [ios-preview](../.github/workflows/ios-preview.yml) の Artifacts (`meltype-ios`) の `Meltype-unsigned.ipa` を使う。

## 実機で試す

1. `Meltype-unsigned.ipa` を、Sideloadly などで自分の Apple ID で署名して入れる。拡張 (`PlugIns/MeltypeKeyboard.appex`) を外さない。無料の Apple ID では 7 日で使えなくなるので、入れ直す。
2. 「設定」→「一般」→「VPN とデバイス管理」で、自分の Apple ID を信頼する。iOS が求めたら「デベロッパモード」をオンにする。
3. アプリの画面の手順でキーボードを追加し、「ためす」欄で打つ。

試用版は、候補が無いときに候補の欄へメモリの使用量と残りを出す。iOS は上限を超えたキーボードを終わらせるので、いろいろなアプリで打ち、残りが少なくならないかを見る。

## 構成

| 場所 | 役割 |
| --- | --- |
| `Sources/Keyboard/` | キーボード。`InputSession` が打ったキーを Core に送り、応答を入力欄に適用する |
| `Sources/App/` | 追加の手順と「ためす」欄 |
| `Tests/Unit/`・`Tests/UI/` | 本物の Core で打つテスト・「設定」でキーボードを追加して画面のキーを押すテスト |
| `project.yml` | XcodeGen の定義 |
