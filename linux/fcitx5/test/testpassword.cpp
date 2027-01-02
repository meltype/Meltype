// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
// パスワード欄と、パスワード欄から戻った直後の遷移で、周辺文字列を C ABI を越えて送らないことの検証。
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#include <fcitx-config/rawconfig.h>
#include <fcitx-utils/eventdispatcher.h>
#include <fcitx-utils/log.h>
#include <fcitx-utils/testing.h>
#include <fcitx/addonmanager.h>
#include <fcitx/inputcontext.h>
#include <fcitx/inputcontextmanager.h>
#include <fcitx/inputmethodgroup.h>
#include <fcitx/inputmethodmanager.h>
#include <fcitx/instance.h>
#include <testfrontend_public.h>

using namespace fcitx;

namespace {

std::string g_logPath;

bool contains(const std::string &haystack, const std::string &needle) {
    return haystack.find(needle) != std::string::npos;
}

std::vector<std::string> eventsMatching(const std::string &needle) {
    std::ifstream in(g_logPath);
    std::vector<std::string> matched;
    std::string line;
    while (std::getline(in, line)) {
        if (contains(line, needle)) matched.push_back(line);
    }
    FCITX_ASSERT(!matched.empty()) << "イベントが見つかりません: " << needle;
    return matched;
}

void clearLog() {
    std::ofstream out(g_logPath, std::ios::trunc);
}

} // namespace

int main() {
    setupTestingEnvironment(FCITX5_MELTYPE_BINARY_DIR, {FCITX5_MELTYPE_BINARY_DIR, FCITX5_SYSTEM_ADDON_DIR}, {"test"});
    char dir[] = "/tmp/meltype-pwtest-XXXXXX";
    FCITX_ASSERT(mkdtemp(dir));
    const std::filesystem::path tempDir(dir);
    g_logPath = (tempDir / "events.log").string();
    FCITX_ASSERT(setenv("MELTYPE_DIR", FCITX5_MELTYPE_MOCK_DIR, 1) == 0);
    FCITX_ASSERT(setenv("MELTYPE_MOCK_LOG", g_logPath.c_str(), 1) == 0);

    char arg0[] = "testpassword";
    char arg1[] = "--disable=all";
    char arg2[] = "--enable=testfrontend,testui,testim,keyboard,meltype";
    char *argv[] = {arg0, arg1, arg2};
    fcitx::Log::setLogRule("default=5");
    Instance instance(FCITX_ARRAY_SIZE(argv), argv);
    instance.addonManager().registerDefaultLoader(nullptr);
    EventDispatcher dispatcher;
    dispatcher.attach(&instance.eventLoop());

    dispatcher.schedule([&dispatcher, &instance]() {
        auto *frontend = instance.addonManager().addon("testfrontend", true);
        FCITX_ASSERT(frontend);
        FCITX_ASSERT(instance.addonManager().addon("meltype", true)) << "Meltype のアドオンを読めません";
        auto group = instance.inputMethodManager().currentGroup();
        group.inputMethodList().clear();
        group.inputMethodList().push_back(InputMethodGroupItem("keyboard-us"));
        group.inputMethodList().push_back(InputMethodGroupItem("meltype"));
        group.setDefaultInputMethod("");
        instance.inputMethodManager().setGroup(group);
        RawConfig allowIme;
        allowIme["Behavior"]["AllowInputMethodForPassword"] = "True";
        instance.globalConfig().load(allowIme, true);

        // パスワード欄は focusIn〜keyEvent〜focusOut の全イベントで周辺文字列を送らない
        for (const auto &[program, flag] : {std::pair{"pwfield", CapabilityFlag::Password}, std::pair{"kscreenlocker_greet", CapabilityFlag::Sensitive}, std::pair{"quickshell", CapabilityFlag::Sensitive}, std::pair{"qs", CapabilityFlag::Sensitive}, std::pair{"omarchy-shell", CapabilityFlag::Sensitive}}) {
            clearLog();
            auto uuid = frontend->call<ITestFrontend::createInputContext>(program);
            auto *ic = instance.inputContextManager().findByUUID(uuid);
            FCITX_ASSERT(ic);
            ic->setCapabilityFlags(CapabilityFlags{flag, CapabilityFlag::SurroundingText});
            ic->surroundingText().setText("secret123", 6, 3);
            ic->updateSurroundingText();
            ic->focusIn();
            instance.setCurrentInputMethod(ic, "meltype", true);
            frontend->call<ITestFrontend::sendKeyEvent>(uuid, Key("x"), false);
            ic->focusOut();
            frontend->call<ITestFrontend::destroyInputContext>(uuid);

            const auto events = eventsMatching(std::string("\"app\":\"") + program + "\"");
            bool sawKey = false;
            for (const auto &event : events) {
                FCITX_ASSERT(contains(event, "\"before\":null,\"after\":null,\"selection\":null")) << event;
                FCITX_ASSERT(contains(event, "\"Password\"")) << event;
                FCITX_ASSERT(!contains(event, "secret123")) << event;
                if (contains(event, "\"type\":\"KeyPressed\"")) sawKey = true;
            }
            FCITX_ASSERT(sawKey) << program;
        }

        // フォーカス移動とパスワード指定の解除はどちらが先でもよい
        for (bool leaveFirst : {false, true}) {
            clearLog();
            auto uuid = frontend->call<ITestFrontend::createInputContext>("toggleapp");
            auto *ic = instance.inputContextManager().findByUUID(uuid);
            FCITX_ASSERT(ic);
            ic->setCapabilityFlags(CapabilityFlags{CapabilityFlag::Password, CapabilityFlag::SurroundingText});
            ic->surroundingText().setText("secret123", 6, 3);
            ic->updateSurroundingText();
            ic->focusIn();
            instance.setCurrentInputMethod(ic, "meltype", true);
            frontend->call<ITestFrontend::sendKeyEvent>(uuid, Key("x"), false);

            if (leaveFirst) ic->focusOut();
            // パスワードフラグ解除＋カーソル位置だけの更新でも古いパスワード文字列を送らない
            ic->setCapabilityFlags(CapabilityFlags{CapabilityFlag::SurroundingText});
            ic->surroundingText().setCursor(4, 4);
            ic->updateSurroundingText();
            if (leaveFirst) ic->focusIn();
            frontend->call<ITestFrontend::sendKeyEvent>(uuid, Key("y"), false);
            for (const auto &event : eventsMatching("\"app\":\"toggleapp\"")) {
                FCITX_ASSERT(contains(event, "\"before\":null,\"after\":null,\"selection\":null")) << event;
                FCITX_ASSERT(!contains(event, "secret123")) << event;
            }

            // 同じ入力コンテキストに戻っても、文字列が更新されるまでは送らない
            ic->focusOut();
            clearLog();
            if (leaveFirst) {
                ic->surroundingText().setText("fresh text", 10, 10);
                ic->updateSurroundingText();
            }
            ic->focusIn();
            instance.setCurrentInputMethod(ic, "meltype", true);
            frontend->call<ITestFrontend::sendKeyEvent>(uuid, Key("z"), false);
            if (!leaveFirst) {
                for (const auto &event : eventsMatching("\"app\":\"toggleapp\"")) {
                    FCITX_ASSERT(contains(event, "\"before\":null,\"after\":null,\"selection\":null")) << event;
                }
                clearLog();
                ic->surroundingText().setText("fresh text", 10, 10);
                ic->updateSurroundingText();
                frontend->call<ITestFrontend::sendKeyEvent>(uuid, Key("z"), false);
            }
            const auto afterFocus = eventsMatching("\"type\":\"KeyPressed\"");
            FCITX_ASSERT(contains(afterFocus.back(), "\"before\":\"fresh text\",\"after\":\"\",\"selection\":null")) << afterFocus.back();
            ic->focusOut();
            frontend->call<ITestFrontend::destroyInputContext>(uuid);
        }

        // ロック画面以外では Sensitive だけでパスワード欄とみなさない
        for (bool sensitive : {false, true}) {
            clearLog();
            auto uuid = frontend->call<ITestFrontend::createInputContext>("gedit");
            auto *ic = instance.inputContextManager().findByUUID(uuid);
            FCITX_ASSERT(ic);
            CapabilityFlags flags{CapabilityFlag::SurroundingText};
            if (sensitive) flags |= CapabilityFlag::Sensitive;
            ic->setCapabilityFlags(flags);
            ic->surroundingText().setText("mae no moji", 11, 11);
            ic->updateSurroundingText();
            ic->focusIn();
            instance.setCurrentInputMethod(ic, "meltype", true);
            frontend->call<ITestFrontend::sendKeyEvent>(uuid, Key("x"), false);
            const auto events = eventsMatching("\"app\":\"gedit\"");
            FCITX_ASSERT(contains(events.back(), "\"before\":\"mae no moji\",\"after\":\"\",\"selection\":null")) << events.back();
            ic->focusOut();
            frontend->call<ITestFrontend::destroyInputContext>(uuid);
        }

        dispatcher.detach();
        instance.exit();
    });
    const int rc = instance.exec();
    std::error_code ec;
    std::filesystem::remove_all(tempDir, ec);
    return rc;
}
