# Meltype for iOS — 試作版

iPhone・iPad のキーボード (Custom Keyboard Extension)。判定・変換・学習は、ほかの OS と同じ `Meltype.Core` (NativeAOT) と `meltype.dic` を使う。まだ配布していない。

## できること

キーの並びと操作は、数字の段と、文字のキーの長押しで入る記号のほかは Android 版と同じ。色とキーの絵は iOS の標準のキーボードに合わせる。

- 日本語 QWERTY での日英自動判別・ライブ変換、英字 QWERTY、数字・記号 (2 ページ)
- 候補の欄 (タップすると、その文節までを確定する)
- 文字はキーに触れた瞬間に入る。長押しすると、右上に書いた記号がキーの上に出て、指を離すと文字と入れ替わる。指を外へ動かすと文字のまま
- 空白キーの長押し: 文字のページでは「日本語 / English」を選ぶ。変換中は文節の区切り、記号のページではカーソルを左右に動かす

変換・学習は端末の中だけで行う。「フルアクセス」は求めないので、iOS がキーボードの通信を止める。

## まだ無いもの

12 キー・フリック入力、設定画面、ユーザー辞書の登録、物理キーボード。

Android 版にあって、iOS で同じにできないもの: 触覚フィードバックとクリップボード履歴は「フルアクセス」が要る。絵文字は iOS の絵文字キーボードを使う。Zenzai は、iOS では別のプロセスを起動できないので使えない (Android 版にも無い)。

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
