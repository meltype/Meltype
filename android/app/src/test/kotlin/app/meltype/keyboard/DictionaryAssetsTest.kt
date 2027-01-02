// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import app.meltype.keyboard.core.DictionaryAssets
import java.io.ByteArrayInputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull

class DictionaryAssetsTest {
    private fun tempDir(): File =
        Files.createTempDirectory("dictionary-assets-test-").toFile().apply { deleteOnExit() }

    @Test fun readyFileReturnsNullUntilExtractedWithMatchingStamp() {
        val dir = tempDir()
        assertNull(DictionaryAssets.readyFile(dir, "1:100"))

        val payload = "meltype-dic-v1".encodeToByteArray()
        val extracted = DictionaryAssets.extract(dir, "1:100") { ByteArrayInputStream(payload) }
        assertContentEquals(payload, extracted.readBytes())
        assertEquals(extracted, DictionaryAssets.readyFile(dir, "1:100"))
        assertNull(DictionaryAssets.readyFile(dir, "2:200"))
        assertNull(DictionaryAssets.readyFile(dir, null))
    }

    @Test fun extractSkipsCopyWhenStampMatchesAndReExtractsOnUpdate() {
        val dir = tempDir()
        var opens = 0
        val v1 = "v1".encodeToByteArray()
        val v2 = "v2-updated".encodeToByteArray()

        DictionaryAssets.extract(dir, "1:100") {
            opens++
            ByteArrayInputStream(v1)
        }
        assertEquals(1, opens)

        // Same stamp: must not open asset again.
        val cached = DictionaryAssets.extract(dir, "1:100") {
            opens++
            ByteArrayInputStream(v2)
        }
        assertEquals(1, opens)
        assertContentEquals(v1, cached.readBytes())

        // Updated stamp: re-extracts atomically.
        val updated = DictionaryAssets.extract(dir, "2:200") {
            opens++
            ByteArrayInputStream(v2)
        }
        assertEquals(2, opens)
        assertContentEquals(v2, updated.readBytes())
        assertNotNull(DictionaryAssets.readyFile(dir, "2:200"))
    }

    @Test fun extractCleansTempFileAndKeepsPreviousDictionaryOnFailure() {
        val dir = tempDir()
        val v1 = "good-v1".encodeToByteArray()
        val target = DictionaryAssets.extract(dir, "1:100") { ByteArrayInputStream(v1) }

        assertFailsWith<IOException> {
            DictionaryAssets.extract(dir, "2:200") {
                object : InputStream() {
                    override fun read(): Int = throw IOException("disk full")
                }
            }
        }
        assertFalse(File(dir, "meltype.dic.tmp").exists())
        assertContentEquals(v1, target.readBytes())
        assertEquals(target, DictionaryAssets.readyFile(dir, "1:100"))
    }
}
