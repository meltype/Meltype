// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Meltype.Conversion.Utility;

/// <summary>
/// 数字だけの入力に、漢数字 (二〇二六・二千二十六・弐千弐拾六)・丸数字 (①)・括弧で囲んだ数字 ((1)・（1）)・3 桁区切りの数字 (198,000) を出す (issue #344)。
/// Mozc も同じ候補を出すが、Mac の azooKey は打った数字を漢数字にしないので、どの OS でも出るようにここで出す。
/// 選んだ候補は学習する (1 → 一 を選んだら次も 一: issue #672)。
/// </summary>
internal sealed class KanjiNumberConversion : IUtilityConversion
{
    private const string Digits = "〇一二三四五六七八九";
    // Unicode の丸数字は 0・1〜20・21〜35・36〜50 が別々の範囲にある。
    private const string Circled = "⓪①②③④⑤⑥⑦⑧⑨⑩⑪⑫⑬⑭⑮⑯⑰⑱⑲⑳㉑㉒㉓㉔㉕㉖㉗㉘㉙㉚㉛㉜㉝㉞㉟㊱㊲㊳㊴㊵㊶㊷㊸㊹㊺㊻㊼㊽㊾㊿";
    private const string FormalDigits = "零壱弐参四五六七八九";
    private static readonly ImmutableArray<string> SmallUnits = ["", "十", "百", "千"];
    private static readonly ImmutableArray<string> FormalSmallUnits = ["", "拾", "百", "千"];
    private static readonly ImmutableArray<string> BigUnits = ["", "万", "億", "兆"];

    public UtilityCandidates? Convert(UtilityInput input) =>
        input.Reading is { } reading && Candidates(reading) is { Count: > 0 } candidates
            ? new(candidates, UtilityPlacement.Append) { Learnable = true }
            : null;

    /// <summary>数字だけの文字列 (全角・3 桁ごとの , があってもよい) の候補。数字だけでなければ空。</summary>
    internal static List<string> Candidates(string text)
    {
        var half = string.Concat(text.Replace(",", "").Select(c => c is >= '０' and <= '９' ? (char)(c - '０' + '0') : c));
        if (half.Length is 0 or > 16 || !half.All(char.IsAsciiDigit)) return [];
        var value = ulong.Parse(half, CultureInfo.InvariantCulture);
        var result = new List<string>();
        // 先頭が 0 の数字は番号 (電話番号・郵便番号) なので区切らない。, を打った数は、打った人が区切りを決めている
        if (value >= 1000 && half[0] != '0' && !text.Contains(',')) result.Add(value.ToString("#,0", CultureInfo.InvariantCulture));
        result.Add(string.Concat(half.Select(c => Digits[c - '0'])));
        // 先頭が 0 の数字 (001) は位取りしない
        if (value > 0 && !(half.Length > 1 && half[0] == '0'))
        {
            result.Add(ToKanji(value, Digits, SmallUnits, omitOne: true));
            result.Add(ToKanji(value, FormalDigits, FormalSmallUnits, omitOne: false));
        }
        // 辞書の ① の読みは「まる1」など。数字だけでも出す。01 のような番号の 0 は落とさない。
        if (value < (ulong)Circled.Length && (half.Length == 1 || half[0] != '0')) result.Add(Circled[(int)value].ToString());
        // 箇条書きの番号 ((1)・（1）)。打った数字はそのまま囲む
        result.Add($"({text})");
        result.Add($"（{text}）");
        return result.Distinct().ToList();
    }

    private static string ToKanji(ulong value, string digits, ImmutableArray<string> units, bool omitOne)
    {
        var builder = new StringBuilder();
        var groups = new List<ulong>();
        for (var v = value; v > 0; v /= 10000) groups.Add(v % 10000);
        for (var group = groups.Count - 1; group >= 0; group--)
        {
            var g = (int)groups[group];
            if (g == 0) continue;
            for (var place = 3; place >= 0; place--)
            {
                var digit = g / (int)Math.Pow(10, place) % 10;
                if (digit == 0) continue;
                // 十・百・千 の前の 一 は省く (千二十六)。万・億 の前の 一 と一の位は省かない
                if (!(digit == 1 && place > 0 && omitOne)) builder.Append(digits[digit]);
                builder.Append(units[place]);
            }
            builder.Append(BigUnits[group]);
        }
        return builder.ToString();
    }
}
