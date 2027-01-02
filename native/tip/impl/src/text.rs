// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

//! TSF の文字列 (UTF-16)。本体の文字数 (caretBack) も UTF-16 の単位なので、応答の文字列は読んだ時点で UTF-16 にする。

use serde::{Deserialize, Deserializer};

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Wide(pub Vec<u16>);

impl Wide {
    pub fn len(&self) -> usize {
        self.0.len()
    }

    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    pub fn as_slice(&self) -> &[u16] {
        &self.0
    }

    /// JSON に載せる文字列。対になっていないサロゲートは U+FFFD にする
    pub fn to_string_lossy(&self) -> String {
        String::from_utf16_lossy(&self.0)
    }

    /// 終端の 0 を付けたもの (Win32 の文字列を受け取る関数に渡す)
    pub fn to_terminated(&self) -> Vec<u16> {
        self.0.iter().copied().chain(std::iter::once(0)).collect()
    }

    /// 部品をこの順につなげる。確保は 1 回だけ (つなぐたびに作り直さない)
    pub fn concat<'a>(parts: impl IntoIterator<Item = &'a Wide> + Clone) -> Wide {
        let mut text = Wide(Vec::with_capacity(parts.clone().into_iter().map(|part| part.len()).sum()));
        for part in parts {
            text.0.extend_from_slice(part.as_slice());
        }
        text
    }
}

impl From<&str> for Wide {
    fn from(text: &str) -> Self {
        Wide(text.encode_utf16().collect())
    }
}

impl From<&[u16]> for Wide {
    fn from(text: &[u16]) -> Self {
        Wide(text.to_vec())
    }
}

impl<'de> Deserialize<'de> for Wide {
    fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        String::deserialize(deserializer).map(|s| Wide::from(s.as_str()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn concat_joins_the_parts_in_order() {
        let (ka, n, ji) = (Wide::from("か"), Wide::from("ん"), Wide::from("じ"));
        assert_eq!(Wide::concat([&ka, &n, &ji]), Wide::from("かんじ"));
    }

    #[test]
    fn concat_accepts_no_part_and_empty_parts() {
        assert!(Wide::concat(std::iter::empty()).is_empty());
        let empty = Wide::default();
        let a = Wide::from("あ");
        assert_eq!(Wide::concat([&empty, &a, &empty]), a);
    }
}
