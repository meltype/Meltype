# Mozc / Mozc-UT 辞書データ

Meltype は [Mozc](https://github.com/google/mozc) (BSD-3-Clause) の辞書データや Mozc-UT、`dictionaries/` を元に、`MeltCore` 用の単一辞書 `meltype.dic` を生成して同梱します。

| ファイル | 中身 |
| --- | --- |
| `src/` | Mozc の品詞・活用表 (`cforms.def`・`user_pos.def`・`third_party_pos_map.def`) の写し |
| `MOZC_COMMIT` | 辞書データを取得する Mozc の commit (動作を確かめた版に固定) |
| `MOZC-LICENSE.txt` | Mozc 本体および辞書データ (IPAdic / NAIST / ICOT / 沖縄辞書) のライセンス本文 |
| `UT_DICTIONARIES` | `meltype.dic` に組み込む Mozc-UT 辞書の版 (commit と SHA-256) |
| `MOZC-UT-NOTICE.txt` | Mozc-UT 辞書のライセンスと帰属表示 |
| `make-meltype-dictionary.py` | Meltype 辞書の検証・変換用スクリプト |
| `merge-ut-dictionary.py` | Mozc-UT 辞書の統合用スクリプト |
| `build-dictionary.py` | Mozc と Mozc-UT の辞書データを取得して `meltype.dic` を作るスクリプト (下の「`meltype.dic` を手元で作る」) |
| `tests/` | `merge-ut-dictionary.py`・`make-meltype-dictionary.py` のテスト |

## 組み込まれる辞書

`meltype.dic` は、Mozc の辞書データ (`src/data/dictionary_oss`) に次を組み合わせて生成します。

- Meltype の語の辞書 (`dictionaries/words/`) および誤変換を直す語句 (`dictionaries/special/cheap-zenzai-clone.txt`・`zenzai-guesses-wrong.txt`)
- Mozc-UT の辞書 (`UT_DICTIONARIES`)。人名・地名・SudachiDict・NEologd・EDICT2・SKK-JISYO の 6 つで、コストを上げて組み込みます (値の理由は `merge-ut-dictionary.py` の `COST_OFFSET`)。新しい版が出たら `ut-dictionaries-update.yml` が Issue を立てるので、`UT_DICTIONARIES` の commit と SHA-256 を替え、`MOZC-UT-NOTICE.txt` を確かめます

## `meltype.dic` を手元で作る

必要なものは Python 3.10 以降、Git、.NET 11 SDK です。リポジトリのルートから実行します。スクリプトは `MOZC_COMMIT` と `UT_DICTIONARIES` に固定された Mozc と Mozc-UT の辞書データを取得し、Mozc-UT の圧縮ファイルを SHA-256 で検証します。Mozc 本体のビルドは不要です。

Linux・macOS:

```bash
python3 native/mozc/build-dictionary.py
```

Windows PowerShell:

```powershell
py -3 native/mozc/build-dictionary.py
```

Mozc と Mozc-UT のデータは OS の一時ディレクトリに取得し、スクリプトの終了時に削除します。実行するたびに取得します。`native/dictionary/meltype.dic` が生成されます。
