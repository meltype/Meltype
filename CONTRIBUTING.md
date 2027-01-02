<a name="meltype-への貢献"></a>
<img src="docs/images/headings/contributing/title.svg" alt="Meltype への貢献" height="80">


不具合の報告・辞書の追加・改善の提案を歓迎します。
参加するときは [行動規範](CODE_OF_CONDUCT.md) を守ってください。

コードを書かない貢献も歓迎します。使っていて気づいた誤変換を 1 つ報告するだけでも助かります。

<a name="はじめての方へ"></a>
## はじめての方へ

やりたいことに合わせて、次の節を読んでください。全部を読む必要はありません。

| やりたいこと | 読むところ | 開発環境 |
|---|---|---|
| 不具合や誤変換を知らせる、改善を提案する | [不具合の報告](#不具合の報告) | 不要 |
| 辞書に語を足してほしい | [辞書の追加](#辞書の追加) (Issue で頼む) | 不要 |
| 辞書やコードを自分で直す | [Pull Request を送るまでの流れ](#流れ) | 必要 |

<a name="用語"></a>
### この文書に出てくる言葉

| 言葉 | 意味 |
|---|---|
| Issue | 不具合の報告や提案を 1 件ずつ書く、GitHub の掲示板 |
| Pull Request (PR) | 自分の変更を Meltype に取り込んでもらうための申し込み |
| Draft | まだ作業中の Pull Request |
| メンテナー | Issue や Pull Request を確認し、取り込むかを判断する人 |
| bot | ラベル付けやコマンドの実行を自動で行うプログラム |
| ラベル | Issue や Pull Request の状態を示す札 (`要トリアージ` など) |
| CLA | 貢献したものを作者がどう使えるかを決める同意書 ([詳しく](#コードの貢献と貢献者ライセンス同意-cla)) |

<a name="流れ"></a>
### Pull Request を送るまでの流れ

1. 相談が要るかを確かめます。新しい機能や設定を追加する場合は、作る前に Issue で相談してください。バグ修正・辞書の追加・小さな改善はそのまま進めて構いません。
2. 直したい Issue がある場合は、[担当になってから](#issuepull-request-の扱い)作業を始めてください。
3. GitHub でリポジトリを fork して clone し、作業用のブランチを作ります。
4. [開発の始め方](#開発の始め方)を見て、開発環境を整えます。
5. 変更したらテストを実行し、判定や変換を変えた場合は実際に打って確かめます。
6. fork に push して Pull Request を作ります。[書き方](#書き方)はできる範囲で構いません。
7. 初回は CLA への同意が必要です。bot のコメントを読んで[同意の 1 行](#コードの貢献と貢献者ライセンス同意-cla)をコメントします。
8. チェックと確認を待ちます。[自動のチェック](#pull-request-のチェック)が失敗したら、「Details」で内容を確かめて直します。分からないときは、Pull Request のコメントで聞いてください。

<br>

<a name="不具合の報告"></a>
<img src="docs/images/headings/contributing/01.svg" alt="不具合の報告" height="53"><br>


GitHub のアカウントが無い場合は、[公式サイトの報告フォーム](https://meltype.moe/report/)から報告できます。
Meltype の最初のページで「不具合の報告・提案」→「誤判定を報告…」を選ぶと、Meltype の版と実行環境が入力された状態で「変換・判定の間違い」の報告を始められます。

[Issue](https://github.com/meltype/Meltype/issues/new/choose) はひな形 (不具合 / 変換・判定の間違い / 提案) を選んで書いてください。
不具合や誤変換の報告では、次の 3 つが特に大事です。

1. どのアプリで (メモ帳 / Chrome / Discord など)
2. 何と打って (例: `kyouhagoogle` と打って Enter)
3. どうなったか (例: 「今日はごおｇぇ」になった)

あわせて、設定の「ファイルにログを書く」を ON にしてから問題を再現し、「Meltype」→「打鍵数・ログ」→「ログ」→「コピー」で取れるログを貼ってもらえると助かります。
打った文字がログに残るのは、「ログに入力した文字を残す」を ON にしたときだけです。アプリ名や入力欄の名前も含まれるので、貼る前に、見られて困る部分は消してください。

セキュリティの問題 (悪用できそうな不具合) は Issue に書かず、[非公開の報告フォーム](https://github.com/meltype/Meltype/security/advisories/new)から報告してください。

<br>

<a name="辞書の追加"></a>
<img src="docs/images/headings/contributing/02.svg" alt="辞書の追加" height="53"><br>


数語の追加は、Issue の「[変換・判定の間違い](https://github.com/meltype/Meltype/issues/new?template=2-misdetection.yml)」で送ってください。「しゃおみ → Xiaomi」のように、読みと出てほしい表記を書くだけで構いません。

分野ごとの辞書は、次の 3 段階で作ります。1 つの段階だけでも参加できます。特に 1・2 の Issue を歓迎します (「[分野の辞書の提案・調査](https://github.com/meltype/Meltype/issues/new?template=3-field-dictionary.yml)」で送ってください)。

1. **欲しい分野の提案** (Issue)
2. **分野の調査** (Issue): 分野に含める範囲、単語を集める元の資料とそのライセンス、分野で使う単語を調べます。単語は、次のものも含めて、できるだけ網羅してください。
   - 固有名詞 (関連する企業・サービスの名前を含む)
   - その分野でだけ、一般と違う字で書く単語 (建築の「納まり」(一般には「収まり」)、麻雀の「和了 (あがり)」、文章の編集の「ひらく」(漢字をかなにすること。一般には「開く」) など)
3. **辞書ファイルの作成** (Pull Request): `dictionaries/words/` に追加します。

`dictionaries/` の中身は、次のように分かれています。

| フォルダー | 中身 |
|---|---|
| `dictionaries/words/` | 語の辞書。1 行に 1 語を `表記<Tab>CLASS 品詞<Tab>READING 読み` の形で書く (詳しい形式は [WordDictionary.cs](src/Meltype.Core/Libraries/Lexicon/WordDictionary.cs)) |
| `dictionaries/special/` | 英単語の一覧や絵文字など、用途ごとに形式が違う辞書 |

名前に `.generated.` が入ったファイルは、手で編集しないでください。先頭のコメントにある生成元のスクリプトで作り直します。変更したら、次のコマンドで形式を確かめられます。

```bash
node tools/check-dictionaries.ts
dotnet test --project src/Meltype.Core.Tests --filter-class '*WordDictionaryTests'
```

外部の辞書から作る分野の辞書 (`dictionaries/words/*.generated.txt`) は、GPL-3.0 と両立するライセンス (CC0・CC BY・CC BY-SA・Apache-2.0・GPL-2.0-or-later・修正 BSD など) のものだけを同梱します。ファイルを分野ごとに分け、出典とライセンスを先頭のコメントと [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) に書いてください。再配布できないものや条件が分からないものは同梱しません。使いたい場合は、各自で `candidates.txt` の形式に変換して、Meltype のデータのフォルダーに置いてください。

<br>

<a name="issuepull-request-の扱い"></a>
<img src="docs/images/headings/contributing/09.svg" alt="Issue・Pull Request の扱い" height="53"><br>


**担当になる手順**: Issue に `要トリアージ` が付いていないことを確かめ、`/self-assign` とだけコメントします。

Issue と Pull Request の本文・コメントは日本語で書いてください。日本語が難しい場合は、機械翻訳で構いません。

`要トリアージ` は、メンテナーがまだ確認していない Issue に付くラベルです。このラベルが付いている間は、着手しないでください。
対応したい場合は、その Issue にコメントで伝えてください。メンテナーが進めると決めてラベルを外したら、`/self-assign` とコメントして担当になってから、作業を始めてください ([bot のコマンド](#bot-のコマンド))。

- 「[やらないこと](#やらないこと)」に当たる要望は、理由を添えてすぐに閉じます。
- 情報が足りない報告には `情報待ち` を付けて質問します。返事が無い場合は閉じます ([期限](#期限))。

<br>

<a name="開発の始め方"></a>
## 開発の始め方

先に [Git](https://git-scm.com/) と [mise](https://mise.jdx.dev/) を入れてください。必要なツール (.NET 11 SDK・Node.js・pnpm) は、リポジトリのフォルダーで次のコマンドを実行すると、mise がまとめて入れます。

```bash
mise install
dotnet build Meltype.sln
dotnet test --project src/Meltype.Core.Tests   # 判定・変換のコアのテスト (Windows・Mac・Linux)
# Windows の場合は、次ですべてのテストも実行できます
dotnet test --solution Meltype.sln
```

打ったときの結果は、アプリを入れなくてもコマンドで確かめられます。漢字に変換するには、先に[変換辞書 `meltype.dic`](native/mozc/README.md#meltypedic-を手元で作る) を用意してください。辞書が無くても、`--judge-only` を付ければ日本語か英語かの判定だけを試せます。

```bash
dotnet run --project src/Meltype.Core.DevTools -- --repro kyouhagoogle enter   # 表示と確定結果
dotnet run --project src/Meltype.Core.DevTools -- --judge-only --repro kyouhagoogle enter   # 判定だけで打つ
dotnet run --project src/Meltype.Core.DevTools -- --segments kyouhagoogle      # 日本語と英語の区切り
```

| 知りたいこと | 文書 |
|---|---|
| フォルダーの構成、ビルド、仕組み | [docs/dev/DEVELOPMENT.md](docs/dev/DEVELOPMENT.md) |
| OS ごとのビルド | [Android](android/README.md)・[Mac](mac/README.md)・[Linux](linux/README.md)・[TTY](tui/README.md) |
| コードの書き方、設計の決まり (AI のエージェントもこれを読みます) | [AGENTS.md](AGENTS.md) |

Windows 版のアプリや IME まで手元でビルドする場合は、Visual Studio の C++ 開発ツールと rustup も必要です ([詳しく](docs/dev/DEVELOPMENT.md))。

<br>

<a name="pull-request-を送る場合"></a>
<img src="docs/images/headings/contributing/07.svg" alt="Pull Request を送る場合" height="53"><br>

全体の手順は[Pull Request を送るまでの流れ](#流れ)にあります。ここでは、送るときの決まりを説明します。

Issue を直す Pull Request を送るときは、作業を始める前に `/self-assign` でその Issue の担当になってください。
同じ Issue を何人もが同時に直してしまうのを防ぐためです。
本文の `Fixes #123` (Issue の URL でも可) などで指定した Issue にほかの担当者 (Assignees) がいて、作成者が担当に入っていない場合、bot は Pull Request を Draft にして理由をコメントします (確認は 1 時間ごと)。担当者のいない Issue なら、そのままです。担当に入ったら「Ready for review」で戻してください。

- **1 つの Pull Request は 1 つの目的にしてください。** その目的に必要な実装・テスト・文書は、一緒に入れて構いません。複数の目的をまとめた統合 PR は受け付けません。
- **同時にレビューする Pull Request は、1 人 2 件までです (Draft も数えます)。** メンテナー (GitHub の `OWNER`・`MEMBER`・`COLLABORATOR`) の Pull Request は対象外です。
- **コンフリクトは、できれば自分で直してください。** 直し方が分からないときや、メンテナー側の変更で起きたときは、コメントでメンテナーに頼めます。頼まれていないブランチを、メンテナーが書き換えることはありません。
- **書き方や形式は、できる範囲で構いません。** 足りないところはメンテナーが整えます。形式の不備を理由に断ることはありません。

2 件を超えた分の Pull Request には、作成が新しいものから順に、bot が `PR上限超過` を付けます。これは順番待ちの印で、先の Pull Request がマージかクローズされると外れます。Draft は作業中の下書きにだけ使ってください。

<a name="書き方"></a>
### 書き方

本文は[テンプレート](.github/PULL_REQUEST_TEMPLATE.md)に沿って書きます。

- **タイトル**: 先頭に、変更した場所のタグを付けます (例: `Core/Composition:`・`native/tip:`・`packaging:`・`bot:`)。
- **テストの例**: 判定や変換を直したときは、`src/Meltype.Core.Tests/Typing/ConversionCases/` に、直した挙動の名前の新しい TSV を作り、「打ったもの<Tab>期待する結果」を 1 行に 1 つ書きます ([足し方](src/Meltype.Core.Tests/AGENTS.md#tsv-の例の足し方))。チェック「core」が、Pull Request のコードで確かめます。

```
kyouhagoogle	今日はgoogle
midika	身近
midi	midi
```

直した例だけでなく、影響を受けそうで、今は正しく動いている例も入れると安心です。

Pull Request が 1 つの目的にまとまっているかなどは、メンテナーが判断します。対応が必要な場合は、理由をコメントして `PR要対応` を付けます。

<a name="期限"></a>
### 期限

`PR要対応` の Pull Request と `情報待ち` の Issue は、**bot が期限を通知してから 14 日間、投稿者の反応 (返信・本文の変更・push) が無ければ閉じます。** 閉じた後で対応できるようになったら、再オープンを依頼してください。

<br>

<a name="pull-request-のチェック"></a>
<img src="docs/images/headings/contributing/06.svg" alt="Pull Request のチェック" height="53"><br>


Pull Request を作ると、変更した内容に応じて次のチェックが自動で実行されます。

| チェック | 実行されるとき | 内容 |
|---|---|---|
| test | いつも | Windows 版のテスト、ダミー配布物のインストール・更新・アンインストール、C# のフォーマットと静的解析 |
| core | いつも | 判定・変換のコアのテスト、ソースファイルの先頭の表記 (下の「[ソースファイルの先頭の表記](#ソースファイルの先頭の表記)」)、JavaScript・TypeScript のフォーマットと型検査、GitHub の bot のテスト、Meltype IME の Rust のフォーマットと静的解析。`dictionaries/` か `tools/` を変更したときは辞書の形式、判定・変換に関わる変更があるときは変更前後の精度の比較 (期待どおりだった例が外れたら失敗) |
| mac / linux / tui | その OS に関係するコード (`mac/`・`linux/`・`tui/`・`src/Meltype.Core.CApi/` など) を変更したとき | その OS 向けのビルドとテスト |
| web | `web/`・`docs/` の文書と画像などを変更したとき | Web のテスト |
| CLA | いつも | 貢献者ライセンス同意 (下の「[コードの貢献と貢献者ライセンス同意](#コードの貢献と貢献者ライセンス同意-cla)」) |
| nix | `flake.nix`・`nix/`・`linux/` などを変更したとき | Nix の flake のビルド |
| codeql | いつも | セキュリティの解析、依存の脆弱性 |

結果は各チェックの「Details」→「Summary」に表で表示されます。

フォーマットは次のコマンドで直せます。

```bash
dotnet format whitespace --folder          # C#
pnpm install && pnpm run format            # JavaScript・TypeScript (リポジトリのルートで)
cd native/tip/impl && cargo fmt            # Rust
```

<br>

<a name="コードの貢献と貢献者ライセンス同意-cla"></a>
<img src="docs/images/headings/contributing/03.svg" alt="コードの貢献と貢献者ライセンス同意 (CLA)" height="53"><br>


Meltype は GNU GPL v3 で公開しています。ただし、GPL v3 の条件では使えない方 (非公開で利用したい方) には、作者が個別に相談を受けて利用を認めることがあります。
これを続けられるように、Pull Request を送る方には[貢献者ライセンス契約 (CLA) v2.0](CLA.md) への同意をお願いしています。要点は次のとおりです (正確な権利と義務は本文を確認してください)。

- 貢献の著作権はあなたに残ります。作者への許諾は非独占的です。
- 作者は貢献を GPL 以外の条件でも (有償・ソースを公開しない製品を含む) 利用・配布・再許諾できます。
- 過去の貢献にも、同意した時から適用されます。今後の貢献への適用は、通知すれば止められます。すでに許諾したものは取り消せません。
- ほかの人の素材 (コード・辞書など) を含めるときは、その出典とライセンスを示してください。

Pull Request を作ると、チェックの実行後に、bot が CLA の全文と同意文をコメントします。全文を読んで同意できる場合は、その Pull Request に次の 1 行をコメントしてください。

```
本契約で定める過去・現在・将来の貢献への適用を含め、Meltype CLA v2.0 の全文に同意します。
```

同意は本文の版とあわせて記録される (`cla-signatures` ブランチ) ので、次の Pull Request からは不要です。チェック「CLA v2.0」は必須で、Merge Queue でも同意を再確認します。メンテナーにも同意をお願いしています (作者本人と自動化用の Bot は確認の対象外です)。
前の版 (v1) に同意した方も、改めて同意をお願いします。新しい Pull Request は必要ありません。以前の自分の Pull Request (クローズ済みでも可) に同じ 1 行をコメントすれば記録されます。

同意のない Pull Request は取り込めません。会社・学校の業務として作ったものなど、ほかの人の許可が要る貢献は、先に Issue で相談してください。

<a name="ソースファイルの先頭の表記"></a>
<img src="docs/images/headings/contributing/s01.svg" alt="ソースファイルの先頭の表記" height="40">


新しく作るソースファイルの先頭には、ライセンスと著作権の行を入れてください。著作権の名前は、だれが書いても `Meltype Contributors` にします。著作権そのものは書いた人に残り (CLA 第8条)、だれがどこを書いたかは Git の履歴に残ります。

```
// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
```

Pull Request では、チェック「core」のステップ「ライセンス表記」が確認します。手元では `node tools/check-license-headers.ts` で確認できます。

<br>

<a name="ai-の利用について"></a>
<img src="docs/images/headings/contributing/04.svg" alt="AI の利用について" height="53"><br>


Meltype の開発には AI (Claude Code など) を使っています (コミットの `Co-Authored-By` に書いています)。
貢献に AI を使うことも歓迎します。そのうえで、次のことをお願いします。

<a name="pull-request"></a>
<img src="docs/images/headings/contributing/s02.svg" alt="Pull Request" height="40">


- **内容を理解し、責任を持てるものだけを送ってください。** 何をなぜ変えたかを自分の言葉で説明し、質問に答えられるようにしてください。
  AI の出力を、確かめずにそのまま送らないでください。
- **自分で動かして確かめてください。** テストを実行し、判定や変換を変えた場合は実際に打って確かめてください (打った例を[テストに足す](#書き方)と、チェック「core」でも確認されます)。
- **AI を使ったら、必ず Pull Request に書いてください。** 使った部分 (コードの下書き・テスト・文書・辞書など) を一言書けば十分です。書いてあれば、AI を使ったことを理由に断ることはありません。
  **AI を使ったと書かれていない Pull Request が AI で作られたものに見える場合は、メンテナーの判断で、確認せずにクローズすることがあります。**
  使っていないのにクローズされた場合は、そう伝えてもらえれば再オープンします。Issue も同じ扱いです (AI で作った報告をそのまま大量に送らないでください)。
- **CLA は AI を使った部分にも適用されます。** 自分が許諾できる範囲かを確かめてください (CLA 第9条)。AI がほかのプロジェクトのコードをそのまま出力していないか (特に、GPL と両立しないライセンスのもの)、注意してください。
- **新しい機能や設定を追加したいときは、作る前に Issue (提案) で相談してください。** 方針に合わないと、作ってもらっても取り込めないことがあります。バグ修正・辞書の追加・小さな改善は、そのまま Pull Request を送って構いません。
- 全体の書き換えや文体だけの修正など、大量の機械的な変更は、先に Issue で相談してください。

<a name="辞書"></a>
<img src="docs/images/headings/contributing/s03.svg" alt="辞書" height="40">


- **ほかの辞書や IME の辞書を、AI に書き出させて追加しないでください。** 市販の IME (ATOK・Microsoft IME など) や、ライセンスが合わない辞書の内容を写したものは取り込めません。
- AI に語の候補を挙げてもらうのは構いません。ただし、読みと表記が正しいか、よく使われる語かは、自分で確かめてください。
- 大きな辞書を作るときは、元にしたデータとライセンスを Pull Request に書き、生成スクリプト (`tools/`) も一緒に送ってください (今の辞書も JMdict・ウィクショナリー・Unicode CLDR などから、出典を明記して作っています)。

<a name="issue報告"></a>
<img src="docs/images/headings/contributing/s04.svg" alt="Issue・報告" height="40">


- AI に文章を整えてもらうのは構いませんが、**実際に起きたことを書いてください。** 打ったもの・出たもの・期待した結果は、AI に推測させず、そのまま書いてください。
- ログや打った文章を AI のサービスに貼る前に、パスワードや個人的な文章など、見られて困るものが入っていないか確かめてください。

<a name="meltype-自体と-ai"></a>
<img src="docs/images/headings/contributing/s05.svg" alt="Meltype 自体と AI" height="40">


Meltype の日英判定と変換は手元の端末の中で行い、クラウド変換は使いません。外部サービスと連携する機能では、その機能に必要な最小限の情報だけを送ります (例: GitHub の Issue や Pull Request のタイトルを取得するために、リポジトリ名と番号を送る)。学習データと診断ログは、[原則](#原則)のとおりに扱います。

<br>

<a name="運営の方針"></a>
<img src="docs/images/headings/contributing/08.svg" alt="運営の方針" height="53"><br>


提案や Pull Request を取り込むかは、この方針に合うかで判断します。

**目指すこと**: ローマ字で打つだけで、日本語と英語を切り替えずに入力できるようにする。

**使う人**: 最終的には、職業や分野を問わず、だれでも。

<a name="原則"></a>
<img src="docs/images/headings/contributing/s07.svg" alt="原則" height="40">


1. 何も設定しなくても正しく動く (入れたらすぐ使える)
2. 好みは設定で調整できる。ただし、そのために打ち方を変えさせない
3. 打った内容は記録しない。外部のサービスには、必要最小限の情報だけを送る
4. 対応の優先順位は Windows > Linux > Mac
5. 主役は IME (日本語を入力する機能)。そのうえで、見た目のおしゃれさも大事にする

原則 3 の「記録しない」には、次の例外があります。どれも手元の端末にだけ保存します。

| 記録 | 扱い |
|---|---|
| 学習データ | 外に送らない |
| 診断ログ | 既定は OFF。送るかどうかは使う人が決める。古いものは消す |
| 異常終了と自動更新の記録 | 送るかどうかは使う人が決める |

<a name="やらないこと"></a>
<img src="docs/images/headings/contributing/s08.svg" alt="やらないこと" height="40">

> [!NOTE]
> 現時点の方針です。今後変わる可能性があります。

- 変換エンジンを一から作らない (Mozc・Zenzai を利用する)
- クラウド変換は使わない。AI 変換 (Zenzai) は同梱のモデルを使って PC の中で動かし、打った文字を外へ送らない (既定は ON)
- 有料版は作らない。広告はできるだけ避け、やむを得ず載せるときは事前に知らせる

<br>

<a name="bot-のコマンド"></a>
<img src="docs/images/headings/contributing/05.svg" alt="bot のコマンド" height="53"><br>


Issue や Pull Request で、コメントの行の先頭にコマンドを書くと、bot が GitHub Actions で実行して結果をコメントします。1 つのコメントに書けるコマンドは 1 つです。ただし、`/repro` は 1 行に 1 つずつ 10 個まで書けます。`/learn` と `/context` は、`/repro` か `/ca` と同じコメントに書きます。

| コマンド | すること | 使える人 |
|---|---|---|
| `/repro <打ったキー> [space\|enter\|none]` | 最新のコード (と最新のリリース) で、Mozc だけと Mozc + Zenzai で打ってみて、結果を返す | だれでも |
| `/repro <SHA> <打ったキー> [space\|enter\|none]` | Pull Request の前・Pull Request・main のコードで打ち、Pull Request で結果が変わったかを返す | メンテナー |
| `/ca <打ったキー>` | Space で変換して、文節の区切りと最初の文節の候補 (9 件まで) を、Mozc だけと Mozc + Zenzai で出す (最新のコードと最新のリリース) | だれでも |
| `/learn <打ったキー> [→ <確定した語>]` | 同じコメントの `/repro`・`/ca` の前に、別の入力欄で打って確定し、学習させる。確定した語を書くと、Space で変換して候補から選ぶ。5 行まで | だれでも |
| `/context <前の文>` | 同じコメントの `/repro`・`/ca` を、入力欄の <前の文> の後ろで打つ (変換エンジンに文脈として渡る)。200 文字まで | だれでも |
| `/test <SHA>` | Pull Request のコードでテストを流す | メンテナー |
| `/pack <SHA>` | Pull Request のコードで Windows のテスト版のインストーラー (setup.exe) を作る | メンテナー |
| `/jht <出てほしい文> [/ 読み]` | 考えられるローマ字の打ち方で変換を試す | だれでも |
| `/test-jht <SHA> <文> [/ 読み]` | Pull Request のコードで `/jht` | メンテナー |
| `/release <版>`・`/pre-release <版>` | タグとリリースの下書きを作り、配布物のビルドを始める (コメントの 1 行目に書く) | メンテナー (admin / maintain) |
| `/self-assign` | 自分を Issue の Assignees に入れる (担当になる)。`要トリアージ` の間はメンテナーだけ | だれでも |
| `/help` | コマンドの一覧 | だれでも |

学習した後に起きる誤変換は、`/learn` で学習させてから試します。たとえば、`niti` を（日）と確定した後で `26niti` が 26（日）になるかは、次のように書きます。最新のリリースが学習に対応していない場合、その版は学習なしで打ちます。

```
/learn niti → （日）
/repro 26niti space
```

前の文によって変わる変換は、`/context` で入力欄の前の文を指定して試します。前後の空白も含めるときは、`` /context `I love ` `` のように `` ` `` で囲みます。最新のリリースが前の文に対応していない場合、その版は前の文なしで打ちます。

```
/context AI
/repro nijigadeta space
```

`<SHA>` には、中身を確認した commit の SHA (40 桁) を指定します。Pull Request の現在の head と違う場合は実行しません。

「変換・判定の間違い」の Issue で「打ったもの」が英字のキーの場合は、作成時に bot が自動で `/repro` と同じ確認をします。漢字の変換は再現せず、日本語か英語かの判定だけを確認します。

<a name="自動の仕分け"></a>
<img src="docs/images/headings/contributing/s06.svg" alt="自動の仕分け" height="40">


新しい報告には、bot が次のラベルを自動で付けます。

- `要トリアージ`: メンテナーがまだ確認していない (確認したら外す)
- `再現済み`: bot が不具合を再現できた
