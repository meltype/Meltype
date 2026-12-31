// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Meltype.Config;

namespace Meltype.SettingsApp;

/// <summary>
/// 設定「記号の合成」(<see cref="Settings.Ligatures"/>) で変わる記号 (<see cref="SymbolLigature.All"/>) の一覧を出す窓。
/// どの設定でも同じ記号を主に見せ、設定によって変わる記号の表は、その差分なので説明と同じ見た目にして下に置く。
/// </summary>
internal static class LigatureWindow
{
    private static readonly LigatureStyle[] Styles = [LigatureStyle.Math, LigatureStyle.Japanese, LigatureStyle.Western];

    /// <summary>表の中に、形だけでは見分けられない別の字があるもの。横に名前を出す。</summary>
    private const string Lookalikes = "…⋯∥‖–—―";

    /// <summary>設定「記号の合成」のすぐ後ろに置く行。</summary>
    public static Border Item(Window owner, SettingsStore store) =>
        Pages.Item("合成する記号", Pages.Hint("変換できる記号の一覧です。"),
            SettingEditors.Button("開く…", async () => await Pages.Popup(owner, "合成する記号", 640, Content(store.Current.Ligatures))));

    private static StackPanel Content(LigatureStyle chosen) =>
        Pages.Layout("合成する記号",
            chosen == LigatureStyle.Off ? "「しない」のときは、変換候補から選んだときだけ変わります。" : "",
            Pages.Card(Common()),
            Pages.Hint("設定によって変わる記号 (ほかの列の記号も変換候補から選べます)"),
            Table(chosen));

    /// <summary>どの設定でも同じ記号。</summary>
    private static WrapPanel Common()
    {
        var list = new WrapPanel { ItemWidth = 116, ItemHeight = 32 };
        foreach (var row in SymbolLigature.All.Where(row => row.IsCommon))
        {
            var form = row.Math!;
            var symbol = new TextBlock { Text = form, Classes = { "symbol" }, VerticalAlignment = VerticalAlignment.Center };
            var typed = new TextBlock { Text = row.Typed, Classes = { "hint" }, FontFamily = new FontFamily("monospace"), Width = 40, VerticalAlignment = VerticalAlignment.Center };
            // 文字の無い所でも説明を出すために、背景を透明で塗る
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Children = { typed, symbol } };
            ToolTip.SetTip(cell, Tip([form]));
            list.Children.Add(cell);
        }
        return list;
    }

    private static string Tip(IEnumerable<string> forms) =>
        string.Join("\n", forms.Select(SymbolName.Of).OfType<SymbolName>().Select(name => $"{name.Name}: {name.Description}"));

    private static Grid Table(LigatureStyle chosen)
    {
        // 列は狭い窓で縮め、広い窓でも字どうしを見比べられる幅までにする
        var table = new Grid { ColumnDefinitions = { new(GridLength.Auto) { MinWidth = 88 } } };
        foreach (var _ in Styles) table.ColumnDefinitions.Add(new(1, GridUnitType.Star) { MaxWidth = 172 });

        AddRow(new TextBlock { Text = "入力", Classes = { "hint" } }, style => new TextBlock { Text = SettingsCatalog.ChoiceName(typeof(LigatureStyle), style), Classes = { "hint" } });
        foreach (var row in SymbolLigature.All.Where(row => !row.IsCommon))
        {
            if (SymbolLigature.All.Any(open => open != row && Closing(open) == row.Typed)) continue;
            SymbolLigature[] pair = [row, .. SymbolLigature.All.Where(close => close != row && close.Typed == Closing(row))];
            AddRow(new TextBlock { Text = string.Join(" ", pair.Select(ligature => ligature.Typed)), Classes = { "hint" }, FontFamily = new FontFamily("monospace") }, style =>
            {
                var forms = pair.Select(ligature => ligature.For(style)).OfType<string>().ToList();
                if (forms.Count == 0) return new TextBlock { Text = "変換しない", Classes = { "hint" } };
                var cell = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent };
                cell.Children.Add(new TextBlock { Text = string.Join(" ", forms), Classes = { "hint", "symbol" }, MinWidth = 44, VerticalAlignment = VerticalAlignment.Center });
                if (forms is [var form] && Lookalikes.Contains(form[0]) && SymbolName.Of(form) is { } name)
                    cell.Children.Add(new TextBlock { Text = name.Name, Classes = { "hint" }, VerticalAlignment = VerticalAlignment.Center });
                ToolTip.SetTip(cell, Tip(forms));
                return cell;
            });
        }
        return table;

        static string Closing(SymbolLigature open) => open.Typed.Replace('<', '>').Replace('[', ']');

        void AddRow(TextBlock typed, Func<LigatureStyle, Control> cell)
        {
            table.RowDefinitions.Add(new(GridLength.Auto) { MinHeight = 26 });
            Add(typed, 0);
            for (var i = 0; i < Styles.Length; i++)
            {
                var control = cell(Styles[i]);
                (control is StackPanel { Children: [var symbol, ..] } ? symbol : control).Classes.Set("chosen", Styles[i] == chosen);
                Add(control, i + 1);
            }
        }

        void Add(Control control, int column)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(control, table.RowDefinitions.Count - 1);
            Grid.SetColumn(control, column);
            table.Children.Add(control);
        }
    }
}
