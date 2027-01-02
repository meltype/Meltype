// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
// テスト専用の libMeltypeNative.so のスタブ。C ABI を越える ImeEvent の JSON をそのまま記録する。
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <string>

namespace {
int g_host = 1;
}

extern "C" {

int meltype_init(const char *) { return 1; }
void meltype_set_conversion_ready(void (*)()) {}
void meltype_start_key_count() {}
int meltype_take_startup_screen() { return 0; }
void *meltype_ime_create() { return &g_host; }

char *meltype_ime_handle(void *, const char *json) {
    if (const char *path = std::getenv("MELTYPE_MOCK_LOG"); path && *path && json) {
        std::ofstream out(path, std::ios::app);
        out << json << '\n';
    }
    const char *reply = R"({"version":1,"state":{"handlesInput":false,"imeOpen":true,"languageMode":"Japanese","modeIndicatorMs":0,"capture":{"altKeys":false}},"result":{"consumed":false,"commits":[],"view":null}})";
    const size_t len = std::strlen(reply);
    auto *buf = static_cast<char *>(std::malloc(len + 1));
    if (buf) std::memcpy(buf, reply, len + 1);
    return buf;
}

void meltype_ime_destroy(void *) {}
void meltype_free(void *ptr) { std::free(ptr); }
void meltype_shutdown() {}

} // extern "C"
