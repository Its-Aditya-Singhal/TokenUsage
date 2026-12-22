using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace TokenUsage;

/// <summary>A tiny colored circle with the model's icon, used in the settings lists.</summary>
public sealed class IconBadge : FrameworkElement
{
    readonly string icon;
    readonly int color;

    public IconBadge(string icon, int color)
    {
        this.icon = icon;
        this.color = color;
        Width = Height = 14;
        VerticalAlignment = VerticalAlignment.Center;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(7, 7);
        dc.DrawEllipse(Theme.Brush(Theme.PaletteColor(color), 0.9), null, c, 7, 7);
        Icons.Draw(dc, icon, c, 8.5, Brushes.Black, 1.3);
    }
}

public sealed class SettingsPanel : Border
{
    readonly AppModel model;
    readonly StackPanel content = new();
    readonly ScrollViewer scroll;
    readonly TextBlock sidebarTab, costsTab;
    readonly Border saveButton;
    readonly TextBlock saveLabel;
    TextBlock? noteText;
    ContentControl? costsHost, usageHost;

    public SettingsPanel(AppModel model)
    {
        this.model = model;
        Width = Layout.SettingsW;
        Height = Layout.SettingsH;
        CornerRadius = new CornerRadius(28);
        Background = Theme.Panel;
        BorderBrush = Theme.White(0.06);
        BorderThickness = new Thickness(1);
        TextElement.SetForeground(this, Brushes.White);
        TextElement.SetFontFamily(this, Theme.UiFont);
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: tabs and close.
        var header = new DockPanel { Margin = new Thickness(20, 18, 20, 12), LastChildFill = false };
        sidebarTab = TabLabel("Sidebar", AppModel.Tab.Sidebar);
        costsTab = TabLabel("Token costs", AppModel.Tab.Costs);
        costsTab.Margin = new Thickness(14, 0, 0, 0);
        DockPanel.SetDock(sidebarTab, Dock.Left);
        DockPanel.SetDock(costsTab, Dock.Left);
        header.Children.Add(sidebarTab);
        header.Children.Add(costsTab);
        var close = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Theme.White(0.1),
            Cursor = Cursors.Hand, ToolTip = "Close",
            Child = new TextBlock
            {
                Text = Theme.CloseGlyph, FontFamily = Theme.IconFont, FontSize = 8, Foreground = Theme.White(0.7),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        OnClick(close, model.CloseSettings);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = content,
            PanningMode = PanningMode.VerticalOnly,
        };
        content.Margin = new Thickness(20, 0, 20, 12);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        saveLabel = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        saveButton = new Border
        {
            Height = 38, CornerRadius = new CornerRadius(19), Margin = new Thickness(20, 4, 20, 18),
            Cursor = Cursors.Hand, Child = saveLabel,
        };
        OnClick(saveButton, Save);
        Grid.SetRow(saveButton, 2);
        grid.Children.Add(saveButton);

        Child = grid;
        Rebuild();
    }

    public void Save()
    {
        model.SaveChanges();
        UpdateSaveButton();
    }

    // MARK: refresh

    /// <summary>Rebuilds the tab's controls, keeping the scroll position.</summary>
    public void Rebuild()
    {
        var offset = scroll.VerticalOffset;
        content.Children.Clear();
        noteText = null;
        costsHost = usageHost = null;
        sidebarTab.Foreground = model.SettingsTab == AppModel.Tab.Sidebar ? Brushes.White : Theme.White(0.4);
        costsTab.Foreground = model.SettingsTab == AppModel.Tab.Costs ? Brushes.White : Theme.White(0.4);
        if (model.SettingsTab == AppModel.Tab.Sidebar) BuildSidebarTab();
        else BuildCostsTab();
        UpdateSaveButton();
        scroll.UpdateLayout();
        scroll.ScrollToVerticalOffset(offset);
    }

    /// <summary>Called when the model changes underneath (a scan finished, settings saved).</summary>
    public void ModelChanged()
    {
        if (model.CurrentPhase != AppModel.Phase.Settings) return;
        var typing = Keyboard.FocusedElement is TextBox tb && IsAncestorOf(tb);
        if (!typing)
        {
            Rebuild();
            return;
        }
        if (noteText != null) noteText.Text = SidebarNote();
        RefreshCosts();
        UpdateSaveButton();
    }

    void DraftEdited()
    {
        UpdateSaveButton();
        RefreshCosts();
    }

    void UpdateSaveButton()
    {
        var saved = model.Draft.SameAs(model.Settings);
        saveLabel.Text = saved ? "Saved" : "Save changes";
        saveButton.Background = Theme.White(saved ? 0.75 : 0.96);
    }

    void RefreshCosts()
    {
        if (costsHost == null || usageHost == null) return;
        var rows = model.RowsFor(model.Draft);
        costsHost.Content = CostsGrid(rows);
        usageHost.Content = model.ShowUsageDetails ? UsageDetails(rows) : null;
    }

    // MARK: sidebar tab

    void BuildSidebarTab()
    {
        var d = model.Draft;
        Add(Section("Show on the rings", Pills(d.RingDisplay, new[]
        {
            (RingDisplay.Percent, "Percent"), (RingDisplay.MoneyAndPercent, $"{d.Symbol} and %"), (RingDisplay.Tokens, "Tokens"),
        }, v => d.RingDisplay = v)));
        Add(Section("Usage data", Pills(d.Mode,
            Enum.GetValues<DataMode>().Select(m => (m, m.Title())).ToArray(), v =>
            {
                d.Mode = v;
                if (v == DataMode.Live) model.Refresh();
            })));
        Add(Section(d.Mode == DataMode.Demo ? "Demo period" : "Period", Pills(d.Period,
            Enum.GetValues<Period>().Select(p => (p, p.Title())).ToArray(), v => d.Period = v)));
        Add(Section("Currency", Pills(d.Currency,
            Currency.All.Select(c => (c.Code, $"{c.Symbol} {c.Code}")).ToArray(), v => d.Currency = v)));
        Add(Section("Screen", Pills(d.Screen, new[]
        {
            (ScreenChoice.Main, "Main"), (ScreenChoice.Pointer, "Follow pointer"),
        }, v => d.Screen = v)));
        Add(ToggleRow("Budget alerts", null, d.Alerts, on => d.Alerts = on), 10);
        Add(ToggleRow("Shortcut", HotKey.Keys, d.Hotkey, on => d.Hotkey = on), 6);
        if (model.HotkeyConflict && d.Hotkey)
            Add(new TextBlock { Text = "Shortcut is used by another app", FontSize = 11, Foreground = Theme.Warn }, 10);

        noteText = new TextBlock
        {
            Text = SidebarNote(), FontSize = 11.5, Foreground = Theme.White(0.55), TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
        };
        Add(noteText);

        var bottom = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var login = Switch(StartupEntry.IsEnabled, on =>
        {
            StartupEntry.Set(on);
            return StartupEntry.IsEnabled;
        });
        var loginRow = new StackPanel { Orientation = Orientation.Horizontal };
        loginRow.Children.Add(login);
        loginRow.Children.Add(new TextBlock
        {
            Text = "Open at login", FontSize = 11, Foreground = Theme.White(0.6), Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(loginRow, Dock.Left);
        bottom.Children.Add(loginRow);
        var quit = new TextBlock
        {
            Text = "Quit", FontSize = 11, FontWeight = FontWeights.Medium, Foreground = Theme.White(0.5),
            HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.Hand, Background = Brushes.Transparent,
        };
        OnClick(quit, () => Application.Current.Shutdown());
        bottom.Children.Add(quit);
        Add(bottom);
    }

    static UIElement ToggleRow(string label, string? hint, bool initial, Action<bool> set)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Switch(initial, on =>
        {
            set(on);
            return on;
        }));
        row.Children.Add(new TextBlock
        {
            Text = label, FontSize = 12, Foreground = Theme.White(0.8), Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (hint != null)
            row.Children.Add(new TextBlock
            {
                Text = hint, FontSize = 11, Foreground = Theme.White(0.45), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        return row;
    }

    string SidebarNote()
    {
        var d = model.Draft;
        switch (d.Mode)
        {
            case DataMode.Demo:
                return $"Sample token usage with {(int)d.DemoMultiplier}× example rates. Each ring shows the share of its model's token budget used.";
            case DataMode.Manual:
                return "Enter your token counts under Token costs → Edit rates and token mix. Each ring shows the share of its model's budget used.";
            default:
                var s = "Reads Claude Code and Codex logs on this PC and prices them at API list rates. Each ring shows the share of its model's budget used.";
                if (model.Scanning) s += "\nScanning logs…";
                else if (model.LastScan is DateTime t)
                    s += $"\nUpdated {t.ToString("t", CultureInfo.CurrentCulture)} · {Fmt.Count(model.RequestCount)} requests in {model.LastScanFiles} logs.";
                return s;
        }
    }

    // MARK: costs tab

    void BuildCostsTab()
    {
        var d = model.Draft;
        var rows = model.RowsFor(d);
        costsHost = new ContentControl { Content = CostsGrid(rows), Focusable = false };
        Add(costsHost, 12);
        Add(new TextBlock
        {
            Text = d.Mode switch
            {
                DataMode.Demo => $"Demo estimates use {(int)d.DemoMultiplier}x example rates by default.",
                DataMode.Manual => "Manual estimates use the rates below for the token counts you enter.",
                _ => $"Live estimates use API list prices (USD) for {d.Period.Title().ToLowerInvariant()}. Subscriptions are billed differently; budgets are per 30 days.",
            },
            FontSize = 11, Foreground = Theme.White(0.45), TextWrapping = TextWrapping.Wrap,
        }, 12);

        usageHost = new ContentControl { Content = model.ShowUsageDetails ? UsageDetails(rows) : null, Focusable = false };
        Add(Disclosure("Token usage and unit prices", model.ShowUsageDetails, () =>
        {
            model.ShowUsageDetails = !model.ShowUsageDetails;
            Rebuild();
        }, usageHost), 12);
        Add(Disclosure("Edit rates and token mix", model.ShowEditRates, () =>
        {
            model.ShowEditRates = !model.ShowEditRates;
            Rebuild();
        }, model.ShowEditRates ? RateEditor() : null), 12);
    }

    UIElement CostsGrid(List<UsageRow> rows)
    {
        var d = model.Draft;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var k = 0; k < 3; k++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        void Cell(UIElement e, int row, int col)
        {
            if (e is FrameworkElement fe)
            {
                fe.Margin = new Thickness(col == 0 ? 0 : 10, 0, 0, 9);
                if (col > 0) fe.HorizontalAlignment = HorizontalAlignment.Right;
                fe.VerticalAlignment = VerticalAlignment.Center;
            }
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }

        TextBlock T(string s, double size, Brush b, FontWeight? w = null) => new()
        {
            Text = s, FontSize = size, Foreground = b, FontWeight = w ?? FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var r = 0;
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(T("Model", 11, Theme.White(0.4)), r, 0);
        Cell(T("Used", 11, Theme.White(0.4)), r, 1);
        Cell(T("Spent", 11, Theme.White(0.4)), r, 2);
        Cell(T("Left", 11, Theme.White(0.4)), r, 3);

        foreach (var row in rows)
        {
            r++;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new StackPanel { Orientation = Orientation.Horizontal };
            name.Children.Add(new IconBadge(row.Icon, row.ColorIndex));
            name.Children.Add(new TextBlock
            {
                Text = row.Name, FontSize = 12, Margin = new Thickness(7, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Cell(name, r, 0);
            Cell(T(Fmt.Percent(row.Fraction), 12, row.Fraction > 1 ? Theme.Red : Theme.White(0.7)), r, 1);
            Cell(T(Fmt.Money(row.Spent, d.Symbol), 12, Brushes.White), r, 2);
            Cell(T(Fmt.Money(row.Left, d.Symbol), 12, row.Left < 0 ? Theme.Red : Brushes.White), r, 3);
        }
        if (rows.Count == 0)
        {
            r++;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var none = T(model.Scanning ? "Reading logs…" : "No usage in this period.", 12, Theme.Dim);
            Cell(none, r, 0);
            Grid.SetColumnSpan(none, 4);
        }

        r++;
        var spent = rows.Sum(x => x.Spent);
        var budget = rows.Sum(x => x.Budget);
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(T("Total", 12, Brushes.White, FontWeights.SemiBold), r, 0);
        Cell(T(Fmt.Percent(budget > 0 ? spent / budget : 0), 12, Theme.White(0.7)), r, 1);
        Cell(T(Fmt.Money(spent, d.Symbol), 12, Brushes.White, FontWeights.SemiBold), r, 2);
        Cell(T(Fmt.Money(budget - spent, d.Symbol), 12, Brushes.White, FontWeights.SemiBold), r, 3);
        return g;
    }

    UIElement UsageDetails(List<UsageRow> rows)
    {
        var stack = new StackPanel();
        if (rows.Count == 0)
            stack.Children.Add(new TextBlock { Text = "No usage.", FontSize = 11, Foreground = Theme.Dim });
        foreach (var r in rows)
        {
            var t = r.Usage.Total;
            var item = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(new IconBadge(r.Icon, r.ColorIndex));
            left.Children.Add(new TextBlock
            {
                Text = r.Name, FontSize = 12, FontWeight = FontWeights.Medium, Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            DockPanel.SetDock(left, Dock.Left);
            head.Children.Add(left);
            if (r.Requests > 0)
                head.Children.Add(new TextBlock
                {
                    Text = $"{Fmt.Count(r.Requests)} requests", FontSize = 10, Foreground = Theme.Dim,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                });
            item.Children.Add(head);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (var k = 0; k < 4; k++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string[][] cells =
            {
                new[] { "", "Input", "Cache write", "Cache hit", "Output" },
                new[] { "Tokens", Fmt.Tokens(t.Input), Fmt.Tokens(t.CacheWrite5m + t.CacheWrite1h), Fmt.Tokens(t.CacheRead), Fmt.Tokens(t.Output) },
                new[] { "$/MTok", Fmt.Rate(r.Rates.Input), Fmt.Rate(r.Rates.CacheWrite5m), Fmt.Rate(r.Rates.CacheRead), Fmt.Rate(r.Rates.Output) },
            };
            for (var y = 0; y < cells.Length; y++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var x = 0; x < 5; x++)
                {
                    var tb = new TextBlock
                    {
                        Text = cells[y][x], FontSize = 10.5, Margin = new Thickness(0, 0, 8, 2),
                        Foreground = y == 0 || x == 0 ? Theme.White(0.35) : Brushes.White,
                    };
                    Grid.SetRow(tb, y);
                    Grid.SetColumn(tb, x);
                    g.Children.Add(tb);
                }
            }
            item.Children.Add(g);
            if (!r.HasRates)
                item.Children.Add(new TextBlock
                {
                    Text = "No price set for this model yet. Add it below.", FontSize = 10, Foreground = Theme.Warn,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            stack.Children.Add(item);
        }
        return stack;
    }

    UIElement RateEditor()
    {
        var d = model.Draft;
        var stack = new StackPanel();
        if (d.Mode == DataMode.Demo)
        {
            stack.Children.Add(InlineField("Demo rate multiplier", NumberBox(() => d.DemoMultiplier, v => d.DemoMultiplier = v, "×"), 70));
        }
        if (d.Currency != "USD")
        {
            stack.Children.Add(InlineField($"1 USD in {d.Currency}", NumberBox(
                () => d.Fx.TryGetValue(d.Currency, out var v) ? v : 1, v => d.Fx[d.Currency] = v), 90));
        }
        foreach (var id in model.EditableModelIds(d))
        {
            var m = (d.Mode == DataMode.Demo ? d.DemoModels : d.Models).FirstOrDefault(x => x.Id == id);
            if (m != null) stack.Children.Add(ModelEditor(m, d.Mode == DataMode.Demo, d.Mode == DataMode.Manual));
        }
        stack.Children.Add(new TextBlock
        {
            Text = "Rates are USD per million tokens. Cache write is the 5-minute rate; 1h writes and long-context surcharges keep their list prices.",
            FontSize = 10, Foreground = Theme.White(0.35), TextWrapping = TextWrapping.Wrap,
        });
        return stack;
    }

    UIElement ModelEditor(ModelPricing m, bool demo, bool manual)
    {
        var d = model.Draft;
        var box = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(new IconBadge(m.Icon, m.ColorIndex));
        left.Children.Add(new TextBlock
        {
            Text = m.Name, FontSize = 12, FontWeight = FontWeights.Medium, Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        DockPanel.SetDock(left, Dock.Left);
        head.Children.Add(left);
        if (!demo)
        {
            var show = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            show.Children.Add(new TextBlock
            {
                Text = "Show", FontSize = 10, Foreground = Theme.Dim, Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            show.Children.Add(Switch(m.Visible, on =>
            {
                m.Visible = on;
                DraftEdited();
                return on;
            }));
            head.Children.Add(show);
        }
        box.Children.Add(head);

        box.Children.Add(FieldRow(
            Field("Input", () => m.Rates.Input, v => m.Rates.Input = v),
            Field("Cache write", () => m.Rates.CacheWrite5m, v => m.Rates.CacheWrite5m = v),
            Field("Cache hit", () => m.Rates.CacheRead, v => m.Rates.CacheRead = v),
            Field("Output", () => m.Rates.Output, v => m.Rates.Output = v)));

        TokenBucket Tokens() => d.ManualTokens.TryGetValue(m.Id, out var t) ? t : new TokenBucket();
        void SetTokens(Func<TokenBucket, TokenBucket> f) => d.ManualTokens[m.Id] = f(Tokens());

        var budget = Field(demo ? "Budget / 30 days" : "Budget / 30 days (USD)", () => m.MonthlyBudget, v => m.MonthlyBudget = v);
        if (manual)
        {
            box.Children.Add(FieldRow(budget,
                Field("Input tokens", () => Tokens().Input, v => SetTokens(t => { t.Input = v; return t; })),
                Field("Output tokens", () => Tokens().Output, v => SetTokens(t => { t.Output = v; return t; }))));
            box.Children.Add(FieldRow(
                Field("Cache write tokens", () => Tokens().CacheWrite5m, v => SetTokens(t => { t.CacheWrite5m = v; return t; })),
                Field("Cache hit tokens", () => Tokens().CacheRead, v => SetTokens(t => { t.CacheRead = v; return t; }))));
        }
        else
        {
            box.Children.Add(FieldRow(budget));
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12), Background = Theme.White(0.04), Padding = new Thickness(10, 10, 10, 2),
            Margin = new Thickness(0, 0, 0, 10), Child = box,
        };
    }

    // MARK: building blocks

    void Add(UIElement e, double spacing = 14)
    {
        if (e is FrameworkElement fe && content.Children.Count > 0) fe.Margin = new Thickness(0, spacing, 0, 0);
        content.Children.Add(e);
    }

    static void OnClick(UIElement e, Action action)
    {
        e.MouseLeftButtonUp += (_, args) =>
        {
            args.Handled = true;
            action();
        };
    }

    TextBlock TabLabel(string title, AppModel.Tab tab)
    {
        var t = new TextBlock
        {
            Text = title, FontSize = 13, FontWeight = FontWeights.Medium, Cursor = Cursors.Hand,
            Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
        };
        OnClick(t, () =>
        {
            if (model.SettingsTab == tab) return;
            model.SettingsTab = tab;
            scroll.ScrollToTop();
            Rebuild();
        });
        return t;
    }

    static UIElement Section(string title, UIElement body)
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = title, FontSize = 11.5, Foreground = Theme.White(0.55), Margin = new Thickness(0, 0, 0, 7) });
        s.Children.Add(body);
        return s;
    }

    UIElement Pills<T>(T selected, (T Value, string Title)[] options, Action<T> set)
    {
        var grid = new UniformGrid { Rows = 1, Columns = options.Length };
        foreach (var (value, title) in options)
        {
            var on = EqualityComparer<T>.Default.Equals(value, selected);
            var pill = new Border
            {
                Height = 28, CornerRadius = new CornerRadius(9), Margin = new Thickness(1, 0, 1, 0),
                Background = on ? Theme.White(0.14) : Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = title, FontSize = 12, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = on ? Brushes.White : Theme.White(0.55), TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            OnClick(pill, () =>
            {
                set(value);
                Rebuild();
            });
            grid.Children.Add(pill);
        }
        return new Border { CornerRadius = new CornerRadius(12), Background = Theme.Faint, Padding = new Thickness(2, 3, 2, 3), Child = grid };
    }

    /// <summary>A small on/off switch. toggle returns the resulting state.</summary>
    static UIElement Switch(bool initial, Func<bool, bool> toggle)
    {
        var state = initial;
        var knob = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(5.5), Background = Brushes.White };
        var track = new Border
        {
            Width = 26, Height = 15, CornerRadius = new CornerRadius(7.5), Padding = new Thickness(2), Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Child = knob,
        };
        void Paint()
        {
            track.Background = state ? Theme.Brush(Theme.Rgb(0.2, 0.55, 1)) : Theme.White(0.2);
            knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        Paint();
        OnClick(track, () =>
        {
            state = toggle(!state);
            Paint();
        });
        return track;
    }

    UIElement Disclosure(string title, bool open, Action toggle, UIElement? body)
    {
        var s = new StackPanel();
        s.Children.Add(new Border { Height = 1, Background = Theme.White(0.08), Margin = new Thickness(0, 0, 0, 10) });
        var head = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        var arrow = new TextBlock
        {
            Text = "\u25B6", FontSize = 7, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(open ? 90 : 0),
        };
        head.Children.Add(arrow);
        head.Children.Add(new TextBlock { Text = title, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) });
        OnClick(head, toggle);
        s.Children.Add(head);
        if (open && body != null)
        {
            if (body is FrameworkElement fe) fe.Margin = new Thickness(0, 10, 0, 0);
            s.Children.Add(body);
        }
        return s;
    }

    static UIElement FieldRow(params UIElement[] fields)
    {
        var g = new UniformGrid { Rows = 1, Columns = Math.Max(fields.Length, 2), Margin = new Thickness(0, 0, 0, 8) };
        foreach (var f in fields) g.Children.Add(f);
        return g;
    }

    UIElement Field(string label, Func<double> get, Action<double> set)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        s.Children.Add(new TextBlock
        {
            Text = label, FontSize = 9.5, Foreground = Theme.White(0.4), Margin = new Thickness(0, 0, 0, 3),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        s.Children.Add(NumberBox(get, set));
        return s;
    }

    static UIElement InlineField(string label, UIElement box, double width)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var t = new TextBlock { Text = label, FontSize = 11, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(t, Dock.Left);
        row.Children.Add(t);
        if (box is FrameworkElement fe)
        {
            fe.Width = width;
            fe.HorizontalAlignment = HorizontalAlignment.Right;
        }
        row.Children.Add(box);
        return row;
    }

    FrameworkElement NumberBox(Func<double> get, Action<double> set, string? suffix = null)
    {
        var tb = new TextBox
        {
            Text = get().ToString("0.####", CultureInfo.InvariantCulture),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
            CaretBrush = Brushes.White, FontSize = 11.5, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            SelectionBrush = Theme.Brush(Theme.Rgb(0.2, 0.55, 1)),
        };
        tb.TextChanged += (_, _) =>
        {
            var text = tb.Text.Trim().Replace(",", "");
            if (text.Length == 0) text = "0";
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0)
            {
                set(v);
                DraftEdited();
            }
        };
        tb.GotKeyboardFocus += (_, _) => tb.SelectAll();
        var dock = new DockPanel();
        if (suffix != null)
        {
            var sfx = new TextBlock { Text = suffix, FontSize = 11, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(sfx, Dock.Right);
            dock.Children.Add(sfx);
        }
        dock.Children.Add(tb);
        return new Border
        {
            Height = 24, CornerRadius = new CornerRadius(7), Background = Theme.White(0.08),
            Padding = new Thickness(7, 0, 7, 0), Child = dock, Cursor = Cursors.IBeam,
        };
    }
}

/// <summary>Open at login, via the per-user Run key.</summary>
public static class StartupEntry
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "TokenUsage";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key);
                return k?.GetValue(Name) is string;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Set(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (on && Environment.ProcessPath is string exe) k.SetValue(Name, $"\"{exe}\"");
            else k.DeleteValue(Name, false);
        }
        catch
        {
            // Left as it was; the switch shows the real state.
        }
    }
}
