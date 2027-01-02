// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation

/// プロセスで 1 つの Meltype.Core。iOS は同じプロセスでキーボードの画面を何度も作り直すので、画面ごとには作らない。
/// 辞書と設定の読み込みで最初の表示を待たせないように、準備だけを背景のスレッドで行う。準備のあとはメインスレッドだけから使う。
final class MeltypeCore {
    static let shared = MeltypeCore()

    private enum State {
        case idle
        case loading(waiting: [() -> Void])
        case ready(host: UnsafeMutableRawPointer)
        case failed
    }

    private var state = State.idle
    /// 背景の変換の結果が届いた
    var conversionReady: (() -> Void)?

    private init() {}

    var hasFailed: Bool {
        if case .failed = state { true } else { false }
    }

    /// 準備が終わってから action を呼ぶ (終わっていれば、すぐ)。準備の前に打ったキーの順番を保つ。準備に失敗しても呼ぶ (send は nil を返す)。
    func whenReady(_ action: @escaping () -> Void) {
        switch state {
        case .ready, .failed:
            action()
        case .loading(let waiting):
            state = .loading(waiting: waiting + [action])
        case .idle:
            state = .loading(waiting: [action])
            DispatchQueue.global(qos: .userInteractive).async {
                let host = Self.open()
                DispatchQueue.main.async { self.finish(host) }
            }
        }
    }

    private func finish(_ host: UnsafeMutableRawPointer?) {
        guard case .loading(let waiting) = state else { return }
        state = host.map { .ready(host: $0) } ?? .failed
        waiting.forEach { $0() }
    }

    private static func open() -> UnsafeMutableRawPointer? {
        guard let dictionary = dictionaryDirectory,
              let support = try? FileManager.default.url(for: .applicationSupportDirectory, in: .userDomainMask, appropriateFor: nil, create: true)
        else { return nil }
        // .NET は最初の呼び出しで起動し、そのときに GC の設定を読む。空いた領域を残さず詰めて iOS に返す
        // (既定では、使っている 24 MB に対して 50 MB 前後を確保したままにする。iOS はメモリの上限を超えたキーボードを終わらせる)
        setenv("DOTNET_GCConserveMemory", "9", 1)
        // Core は最初に使うときに保存先を決めるので、meltype_init より前に渡す
        setenv("MELTYPE_DATA_DIR", support.appendingPathComponent("Meltype").path, 1)
        guard meltype_init(dictionary.path) == 1 else { return nil }
        meltype_set_conversion_ready {
            DispatchQueue.main.async { MeltypeCore.shared.conversionReady?() }
        }
        return meltype_ime_create()
    }

    /// meltype.dic (70 MB) はキーボードの拡張にだけ入れ、アプリの「ためす」欄も同じファイルを読む。
    private static var dictionaryDirectory: URL? {
        [Bundle.main.resourceURL, Bundle.main.builtInPlugInsURL?.appendingPathComponent("MeltypeKeyboard.appex")]
            .compactMap { $0 }
            .first { FileManager.default.fileExists(atPath: $0.appendingPathComponent("meltype.dic").path) }
    }

    /// 出来事 (ImeEvent) を送って応答を受け取る。本体が処理できなければ nil。
    func send(_ event: [String: Any]) -> ImeOutput? {
        guard case .ready(let host) = state,
              let data = try? JSONSerialization.data(withJSONObject: event),
              let pointer = meltype_ime_handle(host, String(decoding: data, as: UTF8.self)) else { return nil }
        defer { meltype_free(pointer) }
        do {
            return try JSONDecoder().decode(ImeOutput.self, from: Data(bytes: pointer, count: strlen(pointer)))
        } catch {
            NSLog("Meltype: 応答を読めませんでした: %@", String(describing: error))
            return nil
        }
    }
}
