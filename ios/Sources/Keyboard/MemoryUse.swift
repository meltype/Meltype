// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation
import os

/// iOS がキーボードの拡張を終わらせるかを決めるメモリの使用量。辞書をメモリに割り当てた分は、書き換えないので入らない。
enum MemoryUse {
    private static var info: task_vm_info_data_t? {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<natural_t>.size)
        let result = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count) }
        }
        return result == KERN_SUCCESS ? info : nil
    }

    /// あとどれだけ使えるか (シミュレーターでは 0)
    static var available: UInt64 { UInt64(os_proc_available_memory()) }

    static var summary: String {
        func megabytes(_ bytes: UInt64) -> String { String(format: "%.1f MB", Double(bytes) / 1_048_576) }
        let now = info
        return "メモリ \(megabytes(now?.phys_footprint ?? 0))・最大 \(megabytes(UInt64(now?.ledger_phys_footprint_peak ?? 0)))・残り \(megabytes(available))"
    }
}
