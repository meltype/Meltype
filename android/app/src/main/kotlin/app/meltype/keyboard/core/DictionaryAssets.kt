// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard.core

import java.io.File
import java.io.IOException
import java.io.InputStream

/**
 * APK アセットの meltype.dic をアプリ専用領域に展開して管理する。
 * UI スレッドからは [readyFile] だけを呼び、展開 ([extract]) は必ず背景スレッドで行う。
 */
internal object DictionaryAssets {
    const val FILE_NAME = "meltype.dic"
    private const val STAMP_NAME = "meltype.dic.stamp"
    private const val TEMP_NAME = "meltype.dic.tmp"

    /**
     * 展開済みで、現在の APK スタンプと一致する辞書ファイルがあれば返す。
     * 未展開または更新直後なら null を返し、I/O ブロックはしない。
     */
    fun readyFile(dir: File, currentStamp: String?): File? {
        if (currentStamp == null) return null
        val target = File(dir, FILE_NAME)
        val stampFile = File(dir, STAMP_NAME)
        if (!target.isFile || target.length() <= 0L || !stampFile.isFile) return null
        return if (runCatching { stampFile.readText() }.getOrNull() == currentStamp) target else null
    }

    /**
     * アセットから辞書を原子的に展開して返す。既に最新なら再展開しない。
     * 複数スレッドから呼ばれても一時ファイルが競合しないよう直列化する。
     */
    @Synchronized
    @Throws(IOException::class)
    fun extract(dir: File, currentStamp: String?, openAsset: () -> InputStream): File {
        readyFile(dir, currentStamp)?.let { return it }
        if (!dir.isDirectory && !dir.mkdirs() && !dir.isDirectory) {
            throw IOException("Cannot create dictionary directory: ${dir.absolutePath}")
        }
        val target = File(dir, FILE_NAME)
        val stampFile = File(dir, STAMP_NAME)
        val temp = File(dir, TEMP_NAME)
        try {
            openAsset().use { input ->
                temp.outputStream().use { output -> input.copyTo(output) }
            }
            if (!temp.renameTo(target)) {
                temp.copyTo(target, overwrite = true)
                temp.delete()
            }
        } finally {
            if (temp.exists()) temp.delete()
        }
        if (currentStamp != null) {
            runCatching { stampFile.writeText(currentStamp) }
        } else {
            stampFile.delete()
        }
        return target
    }
}
