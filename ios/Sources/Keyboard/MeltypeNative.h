// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

// src/Meltype.Core.CApi/Exports.cs の関数のうち、iOS 版が使うもの。

#ifndef MELTYPE_NATIVE_H
#define MELTYPE_NATIVE_H

int meltype_init(const char *app_directory);
void meltype_set_conversion_ready(void (*notify)(void));
void *meltype_ime_create(void);
char *meltype_ime_handle(void *host, const char *json);
void meltype_free(void *text);

#endif
