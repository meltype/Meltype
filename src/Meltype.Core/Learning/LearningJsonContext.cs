// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json.Serialization;

namespace Meltype.Learning;

/// <summary>学習データ (conversions.json・contextual-conversions.json・translations.json・utility-formats.json) の JSON の読み書き (issue #151)。</summary>
[JsonSerializable(typeof(Dictionary<string, ConversionHistory.SavedReading>), TypeInfoPropertyName = "Conversions")]
[JsonSerializable(typeof(ContextualLearning.Snapshot), TypeInfoPropertyName = "ContextualConversions")]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, int>>), TypeInfoPropertyName = "Translations")]
internal sealed partial class LearningJsonContext : JsonSerializerContext;
