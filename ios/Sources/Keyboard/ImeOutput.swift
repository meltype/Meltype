// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation

// 本体の応答 (src/Meltype.Core/Ime/ImeProtocol.cs の ImeOutput) のうち、iOS で使う項目。
// FrontProtocolTests がこのファイルの項目の名前を、本体が出す項目と突き合わせる。

struct ImeOutput: Decodable {
    let state: ImeState
    let result: SessionResult
}

enum LanguageMode: String, Decodable {
    case japanese = "Japanese"
    case alphanumeric = "Alphanumeric"
}

struct ImeState: Decodable {
    let languageMode: LanguageMode
}

struct SessionResult: Decodable {
    let consumed: Bool
    let commits: [TextEdit]
    let view: CompositionView?
}

struct TextEdit: Decodable {
    let text: String
    let moveCaretBack: Int
}

struct CompositionView: Decodable {
    let text: String
    let converting: Bool
    let clauses: [String]
    let selectedClause: Int
    /// 変換中の文字の中のカーソルを、末尾から何文字 (UTF-16) 前に置くか
    let caretBack: Int
    let candidates: CandidateList?
}

struct CandidateList: Decodable, Equatable {
    let items: [String]
    let selected: Int
}
