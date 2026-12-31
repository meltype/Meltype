// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
}

android {
    namespace = "app.meltype.keyboard"
    compileSdk = 36
    defaultConfig {
        applicationId = "app.meltype.keyboard"
        minSdk = 26
        targetSdk = 36
        versionCode = System.getenv("MELTYPE_VERSION_CODE")?.toIntOrNull() ?: 1
        versionName = System.getenv("MELTYPE_VERSION_NAME") ?: "0.1.0"
        ndk { abiFilters += listOf("arm64-v8a", "x86_64") }
    }
    // Bridge to the existing C# Meltype.Core compiled as Android NativeAOT.
    externalNativeBuild {
        cmake {
            path = file("src/main/cpp/CMakeLists.txt")
        }
    }
    androidResources {
        noCompress += "dic"
    }
    buildTypes {
        getByName("debug") {
            applicationIdSuffix = ".debug"
        }
        release {
            isMinifyEnabled = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            // 配布用の署名は、ビルド後に android-release.yml の apksigner で行う。
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

// ライセンスの全文（リポジトリ直下の LICENSE）・android/THIRD-PARTY-NOTICES.md・Mozc 辞書のライセンス通知 (MOZC_NOTICES.txt) を、ビルドのたびにアセットへ写す（複製はコミットしない）。
abstract class CopyNotices : DefaultTask() {
    @get:InputFiles abstract val sources: ConfigurableFileCollection
    @get:InputFiles abstract val mozcNoticeSources: ConfigurableFileCollection
    @get:OutputDirectory abstract val outputDir: DirectoryProperty

    @TaskAction fun copy() {
        val out = outputDir.get().asFile
        out.deleteRecursively(); out.mkdirs()
        sources.files.forEach { it.copyTo(out.resolve(it.name)) }
        val mozcNotices = mozcNoticeSources.files.sortedBy { it.name }.joinToString("\n\n---\n\n") { it.readText(Charsets.UTF_8) }
        if (mozcNotices.isNotEmpty()) out.resolve("MOZC_NOTICES.txt").writeText(mozcNotices, Charsets.UTF_8)
    }
}

androidComponents {
    onVariants { variant ->
        val dictPath = System.getenv("MELTYPE_DIC")?.takeIf { it.isNotEmpty() }
            ?: rootProject.file("../native/dictionary/meltype.dic").absolutePath
        val dictFile = file(dictPath)
        val task = tasks.register<CopyNotices>("copyNotices${variant.name.replaceFirstChar { it.uppercase() }}") {
            sources.from(rootProject.file("../LICENSE"), rootProject.file("THIRD-PARTY-NOTICES.md"))
            mozcNoticeSources.from(
                rootProject.file("../native/mozc/MOZC-LICENSE.txt"),
                rootProject.file("../native/mozc/MOZC-UT-NOTICE.txt"),
            )
            if (dictFile.exists()) sources.from(dictFile)
        }
        variant.sources.assets?.addGeneratedSourceDirectory(task, CopyNotices::outputDir)
    }
}

kotlin {
    jvmToolchain(17)
}

dependencies {
    testImplementation(libs.junit)
    testImplementation(libs.kotlin.test)
}
