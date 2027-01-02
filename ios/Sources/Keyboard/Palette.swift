// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 配置は Android 版とそろえ、色は iOS の標準のキーボードに合わせる。
enum Palette {
    static let key = UIColor { $0.userInterfaceStyle == .dark ? UIColor(white: 1, alpha: 0.3) : .white }
    static let ink = UIColor.label
    static let muted = UIColor.secondaryLabel
    static let accent = UIColor.systemBlue
    static let accentInk = UIColor.white
    /// キーの上に重ねる言語のメニュー。後ろのキーが透けないようにする
    static let menu = UIColor.secondarySystemGroupedBackground
}
