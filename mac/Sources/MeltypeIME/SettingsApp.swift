// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import AppKit

/// 設定アプリ (Meltype Settings.app)。install.sh は ~/Applications に、Homebrew は /Applications に入れるので、場所ではなく bundle ID で探す。
enum SettingsApp {
    /// この IME と同じバージョンの設定アプリ。インストール方法を変えたあとや、展開した ZIP が残っているときは、
    /// 同じ bundle ID の別のバージョンもあり、macOS に 1 つ選ばせると古いバージョンが開くことがある (issue #3562)。
    static var url: URL? {
        guard let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String else { return nil }
        return find(version: version, in: NSWorkspace.shared.urlsForApplications(withBundleIdentifier: "io.github.yksr-melt.Meltype.Settings"))
    }

    /// Bundle は読んだ Info.plist をプロセスが終わるまで保持する。更新では IME の起動が設定アプリの入れ替えより先なので、Bundle を使わずに毎回読む。
    static func find(version: String, in urls: [URL]) -> URL? {
        urls.first {
            NSDictionary(contentsOf: $0.appendingPathComponent("Contents/Info.plist"))?["CFBundleShortVersionString"] as? String == version
        }
    }

    /// 設定アプリを開く。もう開いていれば前に出すだけで、arguments は渡らない。
    static func open(_ url: URL, arguments: [String] = []) {
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.arguments = arguments
        // 別の場所の古いバージョンが開いていても、それを前に出さずに url のアプリを開く
        configuration.allowsRunningApplicationSubstitution = false
        NSWorkspace.shared.openApplication(at: url, configuration: configuration)
    }
}
