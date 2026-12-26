// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Meltype.Config;

namespace Meltype.SettingsApp;

/// <summary>種類だけでは部品が決まらない項目の部品 (<see cref="SettingEditors"/> に項目名で登録する)。</summary>
internal static class CustomEditors
{
    /// <summary>OFF から ON にするときだけ確かめる。キャンセルなら OFF に戻す。</summary>
    public static Editor UpdatePrerelease(EditorContext context)
    {
        ToggleSwitch? toggle = null;
        toggle = SettingEditors.Switch((bool)context.Value!, async on =>
        {
            if (on && !await Dialogs.Ask(context.Owner, "プレリリース版の更新",
                    "プレリリース版は、正式版の前に試してもらうための版です。不具合や動作の不安定さが含まれることがあります。\n\n" +
                    "プレリリース版も更新の対象にしますか？ (あとから OFF に戻せます)", ok: "有効にする"))
            {
                toggle!.IsChecked = false;
                return;
            }
            context.Set(on);
        });
        return new Editor(toggle);
    }

    private const string DefaultFont = "既定";

    /// <summary>この PC のフォントから選ぶ。今は無いフォントを選んでいたら、選んだままにする。</summary>
    public static Editor Font(EditorContext context)
    {
        var current = (string?)context.Value ?? "";
        var names = FontManager.Current.SystemFonts.Select(f => f.Name).Order(StringComparer.CurrentCulture).ToList();
        if (current.Length > 0 && !names.Contains(current)) names.Insert(0, current);
        names.Insert(0, DefaultFont);
        var combo = new ComboBox { ItemsSource = names, SelectedItem = current.Length == 0 ? DefaultFont : current, MinWidth = 200, MaxDropDownHeight = 400 };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is string name) context.Set(name == DefaultFont ? "" : name);
        };
        return new Editor(combo);
    }

    private const string AutoSymbol = "自動";

    /// <summary>
    /// 設定「記号の形」(<see cref="Settings.Symbols"/>): 打った記号ごとに、自動か選べる形 (<see cref="SymbolRow.Forms"/>) のどれかを選ぶ。
    /// 対になる記号は開きと閉じを 1 つで選ぶ。自動を選んだ記号は設定の値から消す。
    /// </summary>
    public static Editor Symbols(EditorContext context)
    {
        var symbols = new Dictionary<string, string>((Dictionary<string, string>)context.Value!);
        var cells = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var row in SymbolRow.All)
        {
            List<string?> forms = [null, .. row.Forms];
            var choice = new ComboBox
            {
                ItemsSource = forms.Select(f => f is null ? AutoSymbol : string.Join(" ", f.ToCharArray())).ToList(),
                SelectedIndex = forms.IndexOf(symbols.GetValueOrDefault(row.Typed)),
                MinWidth = 96,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var label = string.Join(" ", row.Typed.ToCharArray());
            Avalonia.Automation.AutomationProperties.SetName(choice, label);
            // 打った記号は、キーキャップで囲んで出す: 引用符・バッククォート・コロンなどの小さい記号は、文字だけだと
            // どこにあるか目立たず、どのプルダウンの記号か分かりにくい。幅をそろえ、プルダウンの列を縦にそろえる
            var key = Pages.Keycap(label);
            key.Width = 40;
            key.VerticalAlignment = VerticalAlignment.Center;
            key.SetValue(TextElement.FontFamilyProperty, new FontFamily("monospace"));
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0) return;
                if (forms[choice.SelectedIndex] is { } form) symbols[row.Typed] = form;
                else symbols.Remove(row.Typed);
                context.Set(new Dictionary<string, string>(symbols));
            };
            cells.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Avalonia.Thickness(0, 0, 24, 6),
                Children =
                {
                    key,
                    choice,
                },
            });
        }
        return new Editor(cells, Wide: true);
    }

    /// <summary>
    /// 設定「記号の合成」(<see cref="Settings.Ligatures"/>): プルダウンの下に、設定ごとの違いの表 (<see cref="SymbolLigature.All"/>) を出す。
    /// 変えるのはプルダウンだけなので、表は説明と同じ見た目にし、選んでいる設定の列だけ文字を濃くする。開きと閉じの記号は 1 行にまとめる。
    /// </summary>
    public static Editor Ligatures(EditorContext context)
    {
        LigatureStyle[] styles = [LigatureStyle.Math, LigatureStyle.Japanese, LigatureStyle.Western];
        var cells = styles.ToDictionary(style => style, _ => new List<TextBlock>());
        // 列は狭い窓で縮め、広い窓でも字どうしを見比べられる幅までにする
        var table = new Grid { ColumnDefinitions = { new(GridLength.Auto) { MinWidth = 88 } } };
        foreach (var _ in styles) table.ColumnDefinitions.Add(new(1, GridUnitType.Star) { MaxWidth = 104 });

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

        var choice = SettingEditors.Choices(typeof(LigatureStyle), context.Value!, value =>
        {
            context.Set(value);
            Highlight((LigatureStyle)value);
        });
        choice.HorizontalAlignment = HorizontalAlignment.Left;
        Avalonia.Automation.AutomationProperties.SetName(choice, context.Item.Title);
        Highlight((LigatureStyle)context.Value!);
        return new Editor(new StackPanel { Spacing = 16, Children = { choice, new StackPanel { Spacing = 8, Children = { Pages.Hint("設定ごとの違い"), table } } } }, Wide: true);

        static string Closing(SymbolLigature open) => open.Typed.Replace('<', '>').Replace('[', ']');

        void Highlight(LigatureStyle chosen)
        {
            foreach (var (style, column) in cells)
            {
                foreach (var cell in column) cell.Classes.Set("chosen", style == chosen);
            }
        }

        void AddRow(TextBlock typed, Func<LigatureStyle, TextBlock> cell)
        {
            table.RowDefinitions.Add(new(GridLength.Auto) { MinHeight = 26 });
            Add(typed, 0);
            for (var i = 0; i < styles.Length; i++)
            {
                var text = cell(styles[i]);
                cells[styles[i]].Add(text);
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
