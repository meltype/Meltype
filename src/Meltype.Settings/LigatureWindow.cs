// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Meltype.Config;

namespace Meltype.SettingsApp;

/// <summary>
/// 設定「記号の合成」(<see cref="Settings.Ligatures"/>) で変わる記号の表 (<see cref="SymbolLigature.All"/>) を出す窓。
/// 読むだけの表なので説明と同じ見た目にし、選んでいる設定の列だけ文字を濃くする。開きと閉じの記号は 1 行にまとめる。
/// </summary>
internal static class LigatureWindow
{
    private static readonly LigatureStyle[] Styles = [LigatureStyle.Math, LigatureStyle.Japanese, LigatureStyle.Western];

    /// <summary>設定「記号の合成」のすぐ後ろに置く行。</summary>
    public static Border Item(Window owner, SettingsStore store) =>
        Pages.Item("合成する記号", Pages.Hint("設定によって変わる記号の一覧です。"),
            SettingEditors.Button("開く…", async () => await Pages.Popup(owner, "合成する記号", 560,
                Pages.Layout("設定によって変わる記号", "どの列の記号も、設定にかかわらず Space の候補から選べます。", Pages.Card(Table(store.Current.Ligatures))))));

    private static Grid Table(LigatureStyle chosen)
    {
        // 列は狭い窓で縮め、広い窓でも字どうしを見比べられる幅までにする
        var table = new Grid { ColumnDefinitions = { new(GridLength.Auto) { MinWidth = 88 } } };
        foreach (var _ in Styles) table.ColumnDefinitions.Add(new(1, GridUnitType.Star) { MaxWidth = 128 });

        AddRow(new TextBlock { Text = "入力", Classes = { "hint" } }, style => new TextBlock { Text = SettingsCatalog.ChoiceName(typeof(LigatureStyle), style), Classes = { "hint" } });
        foreach (var row in SymbolLigature.All)
        {
            if (SymbolLigature.All.Any(open => open != row && Closing(open) == row.Typed)) continue;
            SymbolLigature[] pair = [row, .. SymbolLigature.All.Where(close => close != row && close.Typed == Closing(row))];
            AddRow(new TextBlock { Text = string.Join(" ", pair.Select(ligature => ligature.Typed)), Classes = { "hint" }, FontFamily = new FontFamily("monospace") }, style =>
            {
                var forms = pair.Select(ligature => ligature.For(style)).OfType<string>().ToList();
                if (forms.Count == 0) return new TextBlock { Text = "変換しない", Classes = { "hint" } };
                var cell = new TextBlock { Text = string.Join(" ", forms), Classes = { "hint", "symbol" } };
                ToolTip.SetTip(cell, string.Join("\n", forms.Select(SymbolName.Of).OfType<SymbolName>().Select(name => $"{name.Name}: {name.Description}")));
                return cell;
            });
        }
        return table;

        static string Closing(SymbolLigature open) => open.Typed.Replace('<', '>').Replace('[', ']');

        void AddRow(TextBlock typed, Func<LigatureStyle, TextBlock> cell)
        {
            table.RowDefinitions.Add(new(GridLength.Auto) { MinHeight = 26 });
            Add(typed, 0);
            for (var i = 0; i < Styles.Length; i++)
            {
                var text = cell(Styles[i]);
                text.Classes.Set("chosen", Styles[i] == chosen);
                Add(text, i + 1);
            }
        }

        void Add(TextBlock text, int column)
        {
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(text, table.RowDefinitions.Count - 1);
            Grid.SetColumn(text, column);
            table.Children.Add(text);
        }
    }
}
