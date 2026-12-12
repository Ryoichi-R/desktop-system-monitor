using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopSystemMonitor.Core.Formatting;
using DesktopSystemMonitor.Core.Metrics;
using DesktopSystemMonitor.Core.Settings;
using DesktopSystemMonitor.Windows.Window;
using System.Xml.Linq;
using Xunit;
using Rectangle = System.Windows.Shapes.Rectangle;
using WidgetHeightCalculator = DesktopSystemMonitor.Core.Layout.WidgetHeightCalculator;

namespace DesktopSystemMonitor.App.Tests;

[Collection("WpfWindow")]
public sealed class MainWindowLayoutTests
{
    [ThreadStatic]
    private static System.Collections.Generic.List<Window> testWindows;

    [Fact]
    public void window_is_a_transparent_overlay()
    {
        XElement window = LoadWindow();
        XNamespace presentation = window.Name.Namespace;
        XElement root = FindNamedElement(window, "Border", "WidgetRoot");

        Assert.Equal("280", window.Attribute("Width")?.Value);
        Assert.Equal("220", window.Attribute("Height")?.Value);
        Assert.Equal("True", window.Attribute("AllowsTransparency")?.Value);
        Assert.Equal("Transparent", window.Attribute("Background")?.Value);
        Assert.Equal("1", window.Attribute("Opacity")?.Value);
        Assert.Equal("Transparent", root.Attribute("Background")?.Value);
        Assert.Null(root.Attribute("BorderBrush"));
        Assert.Empty(window.Descendants(presentation + "DropShadowEffect"));
    }

    [Fact]
    public void metric_rows_use_separate_units_and_fill_only_bars()
    {
        XElement window = LoadWindow();
        XNamespace presentation = window.Name.Namespace;
        XElement standard = FindStandardPanel(window);

        Assert.Equal(["CPU", "MEM", "GPU", "DISK", "NET", "BAT"], FindMetricLabels(window));

        string[] primaryBindings = standard.Descendants()
            .Select(block => block.Attribute("Text")?.Value)
            .Where(value => value is not null)
            .Cast<string>()
            .ToArray();
        Assert.Contains("{Binding CpuValue}", primaryBindings);
        Assert.Contains("{Binding CpuUnit}", primaryBindings);
        Assert.Contains("{Binding MemoryValue}", primaryBindings);
        Assert.Contains("{Binding MemoryUnit}", primaryBindings);
        Assert.Contains("{Binding GpuValue}", primaryBindings);
        Assert.Contains("{Binding GpuUnit}", primaryBindings);
        Assert.Contains("{Binding CpuPower}", primaryBindings);
        Assert.Contains("{Binding GpuPower}", primaryBindings);

        XElement[] valueBlocks = standard.Descendants()
            .Where(block => block.Attribute("Text")?.Value is "{Binding CpuValue}" or "{Binding MemoryValue}" or "{Binding GpuValue}")
            .ToArray();
        Assert.Equal(3, valueBlocks.Length);
        Assert.All(valueBlocks, block => Assert.Equal("Tabular", block.Attribute("Typography.NumeralAlignment")?.Value));
        Assert.All(valueBlocks, block => Assert.Equal("24", block.Attribute("FontSize")?.Value));
        XElement[] unitBlocks = standard.Descendants()
            .Where(block => block.Attribute("Text")?.Value is "{Binding CpuUnit}" or "{Binding MemoryUnit}" or "{Binding GpuUnit}")
            .ToArray();
        Assert.All(unitBlocks, block => Assert.Equal("13", block.Attribute("FontSize")?.Value));
        Assert.All(unitBlocks, block => Assert.Equal("{DynamicResource WidgetMuted}", block.Attribute("Foreground")?.Value));

        XElement[] bars = standard.Descendants(presentation + "Rectangle")
            .Where(bar => bar.Descendants(presentation + "ScaleTransform").Any())
            .Where(bar => bar.Descendants(presentation + "ScaleTransform").Single().Attribute("ScaleX")?.Value
                is "{Binding CpuBarFraction}" or "{Binding MemoryBarFraction}" or "{Binding GpuBarFraction}")
            .ToArray();
        Assert.Equal(3, bars.Length);
        Assert.All(bars, bar => Assert.Equal("{DynamicResource WidgetAccent}", bar.Attribute("Fill")?.Value));
        string[] scaleBindings = bars
            .Select(bar => bar.Descendants(presentation + "ScaleTransform").Single().Attribute("ScaleX")?.Value)
            .Where(value => value is not null)
            .Cast<string>()
            .ToArray();
        Assert.Equal(
            ["{Binding CpuBarFraction}", "{Binding MemoryBarFraction}", "{Binding GpuBarFraction}"],
            scaleBindings);
        Assert.All(
            standard.Descendants(presentation + "Border"),
            border => Assert.Null(border.Attribute("BorderBrush")));
    }

    [Fact]
    public void metric_groups_have_equal_heights_and_spacing()
    {
        XElement window = LoadWindow();
        XNamespace presentation = window.Name.Namespace;
        XElement border = FindNamedElement(window, "Border", "WidgetRoot");
        XElement stack = FindStandardPanel(window);
        XElement[] groups = stack.Elements(presentation + "Grid").ToArray();
        Assert.Equal(6, groups.Length);
        Assert.All(groups, group => Assert.Equal("48", group.Attribute("Height")?.Value));
        Assert.Equal("0,4,0,0", groups[1].Attribute("Margin")?.Value);
        Assert.Equal("8", border.Attribute("Padding")?.Value);
        foreach (string label in new[] { "CPU", "MEM", "GPU", "DISK", "NET", "BAT" })
        {
            XElement group = FindOuterRowElement(window, label);
            string[] innerRowHeights = group.Element(presentation + "Grid.RowDefinitions")!
                .Elements(presentation + "RowDefinition")
                .Select(row => row.Attribute("Height")?.Value ?? string.Empty)
                .ToArray();
            XElement labelBlock = group.Descendants(presentation + "TextBlock")
                .Single(block => block.Attribute("Text")?.Value == label);

            Assert.Equal(["29", "14", "0", "5"], innerRowHeights);
            Assert.Equal("0", labelBlock.Attribute("Grid.Row")?.Value ?? "0");
        }
    }

    [Fact]
    public void network_arrows_use_direction_specific_brushes()
    {
        XElement window = LoadWindow();
        XNamespace presentation = window.Name.Namespace;
        XElement network = FindOuterRowElement(window, "NET");
        XElement rx = network.Descendants(presentation + "Run").Single(element => element.Attribute("Text")?.Value?.StartsWith("▼", StringComparison.Ordinal) == true);
        XElement tx = network.Descendants(presentation + "Run").Single(element => element.Attribute("Text")?.Value?.StartsWith("▲", StringComparison.Ordinal) == true);

        Assert.Equal("{DynamicResource WidgetRxAccent}", rx.Attribute("Foreground")?.Value);
        Assert.Equal("{DynamicResource WidgetTxAccent}", tx.Attribute("Foreground")?.Value);
    }

    [Fact]
    public void reduced_panel_keeps_only_primary_values_and_vertical_network_rates()
    {
        XElement window = LoadWindow();
        XNamespace presentation = window.Name.Namespace;
        XElement reduced = FindNamedElement(window, "StackPanel", "ReducedContentPanel");
        XElement[] rows = reduced.Elements(presentation + "Grid").ToArray();

        Assert.Equal(6, rows.Length);
        Assert.Equal(["CPU", "MEM", "GPU", "DISK", "NET", "BAT"],
            rows.Select(row => row.Descendants(presentation + "TextBlock")
                .First(text => text.Attribute("Text")?.Value is "CPU" or "MEM" or "GPU" or "DISK" or "NET" or "BAT")
                .Attribute("Text")!.Value).ToArray());
        Assert.All(rows, row => Assert.Equal(["29", "14", "0", "5"],
            row.Element(presentation + "Grid.RowDefinitions")!
                .Elements(presentation + "RowDefinition")
                .Select(definition => definition.Attribute("Height")?.Value).ToArray()));

        string[] reducedBindings = reduced.Descendants()
            .Select(element => element.Attribute("Text")?.Value)
            .Where(value => value is not null)
            .Cast<string>()
            .ToArray();
        Assert.DoesNotContain("{Binding CpuFrequency}", reducedBindings);
        Assert.DoesNotContain("{Binding CpuTemperature}", reducedBindings);
        Assert.DoesNotContain("{Binding CpuPower}", reducedBindings);
        Assert.DoesNotContain("{Binding MemoryUsage}", reducedBindings);
        Assert.DoesNotContain("{Binding GpuMemory}", reducedBindings);
        Assert.DoesNotContain("{Binding DiskRead}", reducedBindings);
        Assert.Contains("{Binding NetworkPeakRx}", reducedBindings);
        Assert.Contains("{Binding NetworkPeakTx}", reducedBindings);
        Assert.Contains("{Binding NetworkPeakLabel}", reducedBindings);
        Assert.DoesNotContain("{Binding BatterySecondary}", reducedBindings);
        Assert.Contains("{Binding BatteryFlowMarker}", reducedBindings);

        XElement rx = FindNamedElement(reduced, "TextBlock", "ReducedNetworkReceiveRate");
        XElement tx = FindNamedElement(reduced, "TextBlock", "ReducedNetworkSendRate");
        Assert.Equal("13", rx.Attribute("FontSize")?.Value);
        Assert.Equal("13", tx.Attribute("FontSize")?.Value);
        Assert.Equal("Bottom", rx.Attribute("VerticalAlignment")?.Value);
        Assert.Equal("Top", tx.Attribute("VerticalAlignment")?.Value);
        XElement peakRx = FindNamedElement(reduced, "TextBlock", "ReducedNetworkPeakReceiveRate");
        XElement peakTx = FindNamedElement(reduced, "TextBlock", "ReducedNetworkPeakSendRate");
        XElement peakPanel = FindNamedElement(reduced, "Grid", "ReducedNetworkPeakPanel");
        XElement peakLabel = FindNamedElement(reduced, "TextBlock", "ReducedNetworkPeakLabel");
        Assert.Equal("2", peakPanel.Attribute("Grid.Row")?.Value);
        Assert.Equal("2", peakPanel.Attribute("Grid.RowSpan")?.Value);
        Assert.Equal("0", peakRx.Attribute("Grid.Row")?.Value);
        Assert.Equal("1", peakTx.Attribute("Grid.Row")?.Value);
        Assert.Equal("0", peakLabel.Attribute("Grid.Row")?.Value);
        Assert.Null(peakLabel.Attribute("Grid.RowSpan"));
        Assert.Equal("Right", peakLabel.Attribute("TextAlignment")?.Value);
        Assert.Equal("Collapsed", peakRx.Attribute("Visibility")?.Value);
        Assert.Equal("Collapsed", peakTx.Attribute("Visibility")?.Value);
        Assert.Single(
            reduced.Descendants(presentation + "TextBlock"),
            block => block.Attribute("Text")?.Value == "{Binding NetworkPeakLabel}");
        foreach (string arrowName in new[]
                 {
                     "ReducedNetworkReceiveArrow",
                     "ReducedNetworkSendArrow",
                     "ReducedNetworkPeakReceiveArrow",
                     "ReducedNetworkPeakSendArrow",
                 })
        {
            XElement arrow = FindNamedElement(reduced, "TextBlock", arrowName);
            Assert.Equal("1", arrow.Attribute("Grid.Column")?.Value);
        }
        foreach (string barHostName in new[]
                 {
                     "ReducedCpuBarHost",
                     "ReducedMemoryBarHost",
                     "ReducedGpuBarHost",
                     "ReducedDiskBarHost",
                 })
        {
            XElement barHost = FindNamedElement(reduced, "Grid", barHostName);
            Assert.Equal("2", barHost.Attribute("Grid.ColumnSpan")?.Value);
            Assert.Null(barHost.Attribute("Grid.Column"));
        }
    }

    [Theory]
    [InlineData(50)]
    [InlineData(62.5)]
    [InlineData(75)]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public void visible_elements_remain_inside_window_at_each_scale(double scalePercent)
    {
        RunInSta(() =>
        {
            var window = new MainWindow();
            window.ViewModel = MaxContentViewModel();
            window.ApplyVisualSettings(new AppSettings { UiScalePercent = scalePercent }.Normalized());
            Layout(window);

            Rect client = new(0, 0, window.Width, window.Height);
            foreach (FrameworkElement element in Descendants(window.StandardContentPanel).OfType<FrameworkElement>()
                         .Where(element => element is TextBlock or Rectangle))
            {
                Rect bounds = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                Assert.True(bounds.Left >= -0.01, $"{element.GetType().Name} left {bounds.Left}");
                Assert.True(bounds.Top >= -0.01, $"{element.GetType().Name} top {bounds.Top}");
                Assert.True(bounds.Right <= client.Right + 0.01, $"{element.GetType().Name} right {bounds.Right} > {client.Right}");
                Assert.True(bounds.Bottom <= client.Bottom + 0.01, $"{element.GetType().Name} bottom {bounds.Bottom} > {client.Bottom}");
            }
            foreach (TextBlock text in Descendants(window.StandardContentPanel).OfType<TextBlock>())
            {
                Assert.True(
                    text.DesiredSize.Width <= text.ActualWidth + text.Margin.Left + text.Margin.Right + 0.5,
                    $"Text '{text.Text}' needs {text.DesiredSize.Width} DIP but has {text.ActualWidth} DIP at {scalePercent}%");
                Assert.True(
                    text.DesiredSize.Height <= text.ActualHeight + text.Margin.Top + text.Margin.Bottom + 0.5,
                    $"Text '{text.Text}' needs {text.DesiredSize.Height} DIP but has {text.ActualHeight} DIP at {scalePercent}%");
            }
            Assert.Equal(1d, window.Opacity);
        });
    }

    [Fact]
    public void legacy_background_settings_do_not_change_rendered_overlay()
    {
        byte[] first = RenderOverlay(new AppSettings
        {
            BackgroundColor = "#FFFF0000",
            Opacity = 0.2,
        });
        byte[] second = RenderOverlay(new AppSettings
        {
            BackgroundColor = "#FF00FF00",
            Opacity = 1.0,
        });

        Assert.Equal(first, second);
        Assert.Equal(0, AlphaAt(first, 0, 0));
        Assert.Equal(0, AlphaAt(first, 4, 4));
        Assert.Equal(0, AlphaAt(first, 140, 54));
        Assert.Equal(0, AlphaAt(first, 200, 45));
    }

    [Fact]
    public void memory_text_and_bar_bind_to_visible_elements()
    {
        RunInSta(() =>
        {
            var viewModel = new MetricViewModel();
            viewModel.Apply(new MetricSnapshot
            {
                TakenAt = DateTimeOffset.UtcNow,
                Cpu = CpuSnapshot.Warmup(),
                Memory = new MemorySnapshot
                {
                    Status = MetricStatus.Ok,
                    UtilizationPercent = 75,
                    UsedBytes = 12L << 30,
                    TotalBytes = 16L << 30,
                },
                Gpu = GpuSnapshot.Warmup(),
                Network = NetworkSnapshot.Warmup(),
            }, RateUnitSystem.DecimalBytes);
            var window = new MainWindow { ViewModel = viewModel };
            window.ApplyVisualSettings(new AppSettings().Normalized());
            Layout(window);

            string[] text = Descendants(window.StandardContentPanel).OfType<TextBlock>().Select(block => block.Text).ToArray();
            Assert.Contains("75", text);
            Assert.Contains("%", text);
            Assert.Contains("12.0/16.0 GiB", text);
            Rectangle memoryBar = Descendants(window.StandardContentPanel).OfType<Rectangle>()
                .Single(rectangle => rectangle.RenderTransform is ScaleTransform transform && transform.ScaleX == 0.75);
            var transform = Assert.IsType<ScaleTransform>(memoryBar.RenderTransform);
            Assert.Equal(0.75, transform.ScaleX);
            Assert.True(memoryBar.RenderSize.Width > 0);
            Assert.InRange(memoryBar.RenderSize.Height, 4.5, 5.5);
        });
    }

    [Fact]
    public void settings_fields_are_stacked_without_overlap()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized());
            Layout(window);
            string[][] pages =
            [
                ["IntervalBox", "ScaleBox"],
                ["HorizontalMarginBox", "VerticalMarginBox"],
                ["FontBox", "ForegroundBox", "MutedBox", "AccentBox", "RxAccentBox", "TxAccentBox", "BackgroundColorBox"],
                ["GpuLuidBox"],
                ["NetworkLuidsBox", "NetworkPeakWindowBox"],
                ["BatteryChargeTargetBox"],
            ];
            int[] tabIndexes = [0, 1, 2, 4, 6, 7];
            for (int page = 0; page < pages.Length; page++)
            {
                window.CategoryTabs.SelectedIndex = tabIndexes[page];
                Layout(window);
                Rect[] boxes = pages[page].Select(name => Assert.IsType<TextBox>(window.FindName(name)))
                    .Select(box => box.TransformToAncestor(window).TransformBounds(new Rect(box.RenderSize)))
                    .OrderBy(bounds => bounds.Top)
                    .ToArray();
                for (int i = 1; i < boxes.Length; i++)
                {
                    Assert.True(boxes[i - 1].Bottom <= boxes[i].Top, $"Settings page {page}, rows {i - 1} and {i} overlap.");
                }
            }
        });
    }

    [Fact]
    public void settings_offer_fixed_kilobits_per_second()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized());
            var unitBox = Assert.IsType<ComboBox>(window.FindName("UnitBox"));
            ComboBoxItem fixedItem = unitBox.Items.Cast<ComboBoxItem>()
                .Single(item => item.Tag?.ToString() == nameof(RateUnitSystem.FixedKilobitsPerSecond));

            Assert.Equal("Kb/s固定", fixedItem.Content);
        });
    }

    [Fact]
    public void settings_use_topmost_only_during_foreground_presentation()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized())
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };
            (testWindows ??= []).Add(window);

            window.RequestForegroundPresentation(useTopmostPulse: true);
            Assert.True(window.Topmost);

            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.False(window.Topmost);
        });
    }

    [Fact]
    public void settings_skip_topmost_pulse_when_owner_already_handles_zorder()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized())
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };
            (testWindows ??= []).Add(window);

            window.RequestForegroundPresentation(useTopmostPulse: false);
            Assert.False(window.Topmost);

            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.False(window.Topmost);
        });
    }

    [Fact]
    public void settings_dialog_keeps_main_window_as_its_native_owner()
    {
        RunInSta(() =>
        {
            var main = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
            };
            (testWindows ??= []).Add(main);
            main.Show();

            var dialog = new SettingsWindow(new AppSettings().Normalized())
            {
                Owner = main,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -9000,
                Top = -9000,
                ShowActivated = false,
            };
            (testWindows ??= []).Add(dialog);
            dialog.Show();

            IntPtr mainHandle = new WindowInteropHelper(main).Handle;
            IntPtr dialogHandle = new WindowInteropHelper(dialog).Handle;

            Assert.Equal(mainHandle, WindowInterop.GetWindow(dialogHandle, WindowInterop.GW_OWNER));
        });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void native_preview_keeps_modal_owner_and_all_bounds_inside_current_work_area(int anchorIndex, bool closeWithX)
    {
        RunInSta(() =>
        {
            var settings = new AppSettings().Normalized();
            int saves = 0;
            var main = new MainWindow
            {
                Width = 392,
                Height = 308,
                Left = -10000,
                Top = -10000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Layer = LayerStrategy.Normal,
                ShowActivated = false,
                Opacity = 0,
            };
            (testWindows ??= []).Add(main);
            main.Show();
            main.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            using var controller = new DesktopSystemMonitor.App.Startup.WindowPlacementController(
                main, () => settings, update => { settings = update(settings); saves++; }, (_, _) => { }, main.Dispatcher);
            Assert.True(controller.PositionWindow());
            controller.BeginPlacementPreviewSession();
            var dialog = new SettingsWindow(settings, SettingsDialogContext.Unknown,
                () => controller.CaptureCurrentWindowPosition(settings), controller.PreviewPlacement, null)
            {
                Owner = main,
                Opacity = 0,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            (testWindows ??= []).Add(dialog);
            Exception failure = null;
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                try
                {
                    dialog.PlacementAnchorBox.SelectedIndex = anchorIndex;
                    dialog.PreviewPlacementButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    main.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Assert.True(dialog.IsVisible);
                    Assert.Equal(main.Handle, WindowInterop.GetWindow(new WindowInteropHelper(dialog).Handle, WindowInterop.GW_OWNER));
                    Assert.True(WindowPlacementNativeApi.TryGetBounds(main.Handle, out var bounds));
                    var work = MonitorEnumerator.Enumerate().Primary.WorkArea;
                    Assert.InRange(bounds.Left, work.Left - 1, work.Right);
                    Assert.InRange(bounds.Top, work.Top - 1, work.Bottom);
                    Assert.True(bounds.Right <= work.Right + 1);
                    Assert.True(bounds.Bottom <= work.Bottom + 1);
                    Assert.Equal(0, saves);
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    if (closeWithX) dialog.Close();
                    else dialog.DialogResult = false;
                }
            }));
            Assert.False(dialog.ShowDialog());
            Assert.True(controller.CancelPlacementPreviewSession());
            Assert.Equal(0, saves);
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        });
    }

    [Fact]
    public void settings_save_fixed_kilobits_per_second_selection()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized());
            var unitBox = Assert.IsType<ComboBox>(window.FindName("UnitBox"));
            unitBox.SelectedItem = unitBox.Items.Cast<ComboBoxItem>()
                .Single(item => item.Tag?.ToString() == nameof(RateUnitSystem.FixedKilobitsPerSecond));
            window.Loaded += (_, _) => window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.True(window.ShowDialog());
            Assert.Equal(RateUnitSystem.FixedKilobitsPerSecond, window.Result?.NetworkUnitSystem);
        });
    }

    [Fact]
    public void placement_preview_calls_only_the_placement_callback_without_saving_or_closing()
    {
        RunInSta(() =>
        {
            AppSettings settings = new AppSettings().Normalized();
            AppSettings previewed = null!;
            var window = new SettingsWindow(
                settings,
                SettingsDialogContext.Unknown,
                () => settings,
                placement =>
                {
                    previewed = placement;
                    return "一時表示中: DISPLAY1 の左上に表示しています。";
                },
                (_, _) => "unexpected save");
            window.PlacementAnchorBox.SelectedIndex = 2;

            window.PreviewPlacementButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.NotNull(previewed);
            Assert.Equal(WindowPlacementAnchor.TopLeft, previewed.PlacementAnchor);
            Assert.Equal(settings.UiScalePercent, previewed.UiScalePercent);
            Assert.Null(window.Result);
            Assert.Contains("一時表示中", window.PlacementStatusText.Text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("201")]
    [InlineData("-1")]
    [InlineData("invalid")]
    public void invalid_margins_block_both_preview_and_save(string text)
    {
        RunInSta(() =>
        {
            bool moved = false;
            bool saved = false;
            var settings = new AppSettings().Normalized();
            var window = new SettingsWindow(settings, SettingsDialogContext.Unknown, () => settings,
                _ => { moved = true; return null; }, (_, _) => { saved = true; return "unexpected save"; });
            window.HorizontalMarginBox.Text = text;
            window.PreviewPlacementButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(moved);
            Assert.False(saved);
            Assert.Null(window.Result);
            Assert.Equal(1, window.CategoryTabs.SelectedIndex);
        });
    }

    [Fact]
    public void save_callback_exception_keeps_draft_uncommitted_and_reports_error()
    {
        RunInSta(() =>
        {
            var settings = new AppSettings().Normalized();
            var window = new SettingsWindow(settings, SettingsDialogContext.Unknown, () => settings, null,
                (_, _) => throw new InvalidOperationException("injected"));
            window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.Result);
            Assert.Contains("保存できません", window.ValidationMessage.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void placement_preview_validates_margins_without_invoking_the_move_callback()
    {
        RunInSta(() =>
        {
            bool moved = false;
            var window = new SettingsWindow(
                new AppSettings().Normalized(),
                SettingsDialogContext.Unknown,
                () => new AppSettings().Normalized(),
                _ =>
                {
                    moved = true;
                    return null;
                },
                null);
            window.HorizontalMarginBox.Text = "201";

            window.PreviewPlacementButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(moved);
            Assert.Equal(1, window.CategoryTabs.SelectedIndex);
            Assert.Contains("余白は0～200", window.ValidationMessage.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void failed_settings_save_keeps_dialog_result_unset_and_shows_error()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(
                new AppSettings().Normalized(),
                SettingsDialogContext.Unknown,
                () => new AppSettings().Normalized(),
                null,
                (_, _) => "設定を保存できませんでした。");

            window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Null(window.Result);
            Assert.Contains("設定を保存できませんでした", window.ValidationMessage.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void settings_migrate_legacy_background_alpha_and_preserve_split_preference()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings
            {
                BackgroundEnabled = true,
                BackgroundColor = "#80112233",
                BackgroundOpacity = null,
                HideBackgroundBehindWindows = true,
                LayerMode = WindowLayerMode.AlwaysOnTop,
            }.Normalized());

            Assert.Equal("#112233", window.BackgroundColorBox.Text);
            Assert.Equal(128d / 255d * 100d, window.BackgroundOpacitySlider.Value, 8);
            Assert.Equal(nameof(BackgroundFillMode.Solid), ((ComboBoxItem)window.BackgroundFillModeBox.SelectedItem).Tag);
            Assert.False(window.BackgroundEdgeFadeSlider.IsEnabled);
            Assert.True(window.HideBackgroundBehindWindowsBox.IsEnabled);

            window.BackgroundFillModeBox.SelectedItem = window.BackgroundFillModeBox.Items.Cast<ComboBoxItem>()
                .Single(item => item.Tag?.ToString() == nameof(BackgroundFillMode.EdgeFade));
            window.BackgroundEdgeFadeSlider.Value = 30;
            Assert.True(window.BackgroundEdgeFadeSlider.IsEnabled);
            Assert.IsType<LinearGradientBrush>(window.BackgroundColorPreviewFadeHost.OpacityMask);
            Assert.IsType<LinearGradientBrush>(window.BackgroundColorPreview.OpacityMask);

            window.LayerBox.SelectedItem = window.LayerBox.Items.Cast<ComboBoxItem>()
                .Single(item => item.Tag?.ToString() == nameof(WindowLayerMode.Normal));
            Assert.False(window.HideBackgroundBehindWindowsBox.IsEnabled);
            Assert.True(window.HideBackgroundBehindWindowsBox.IsChecked);

            window.LayerBox.SelectedItem = window.LayerBox.Items.Cast<ComboBoxItem>()
                .Single(item => item.Tag?.ToString() == nameof(WindowLayerMode.AlwaysOnTop));
            window.Loaded += (_, _) => window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.True(window.ShowDialog());
            SettingsDraft result = Assert.IsType<SettingsDraft>(window.Result);
            Assert.Equal("#FF112233", result.BackgroundColor);
            Assert.Equal(128d / 255d, result.BackgroundOpacity, 8);
            Assert.Equal(BackgroundFillMode.EdgeFade, result.BackgroundFillMode);
            Assert.Equal(30, result.BackgroundEdgeFadePercent);
            Assert.True(result.BackgroundEnabled);
            Assert.True(result.HideBackgroundBehindWindows);
        });
    }

    [Fact]
    public void main_window_uses_exactly_one_inline_background_source()
    {
        RunInSta(() =>
        {
            var window = new MainWindow();
            var inline = new AppSettings
            {
                BackgroundEnabled = true,
                BackgroundColor = "#FF123456",
                BackgroundOpacity = 0.5,
                HideBackgroundBehindWindows = false,
            }.Normalized();

            window.ApplyVisualSettings(inline);
            var brush = Assert.IsType<SolidColorBrush>(window.BackgroundSurface.Background);
            Assert.Equal(128, brush.Color.A);
            Assert.Equal(0x12, brush.Color.R);
            Assert.Equal(0x34, brush.Color.G);
            Assert.Equal(0x56, brush.Color.B);
            Assert.Null(window.BackgroundFadeHost.OpacityMask);
            Assert.Null(window.BackgroundSurface.OpacityMask);
            Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(window.WidgetRoot.Background).Color);
            Assert.Equal(1d, window.Opacity);

            window.ApplyVisualSettings(inline with { HideBackgroundBehindWindows = true });
            Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(window.BackgroundSurface.Background).Color);
        });
    }

    [Fact]
    public void main_window_can_fade_the_background_to_transparent_at_the_edges()
    {
        RunInSta(() =>
        {
            var window = new MainWindow();
            var settings = new AppSettings
            {
                BackgroundEnabled = true,
                BackgroundColor = "#FF123456",
                BackgroundOpacity = 0.5,
                BackgroundFillMode = BackgroundFillMode.EdgeFade,
                BackgroundEdgeFadePercent = 25,
            }.Normalized();

            window.ApplyVisualSettings(settings);

            var fill = Assert.IsType<SolidColorBrush>(window.BackgroundSurface.Background);
            var horizontal = Assert.IsType<LinearGradientBrush>(window.BackgroundFadeHost.OpacityMask);
            var vertical = Assert.IsType<LinearGradientBrush>(window.BackgroundSurface.OpacityMask);
            Assert.Equal(128, fill.Color.A);
            Assert.Equal(new Point(0, 0.5), horizontal.StartPoint);
            Assert.Equal(new Point(1, 0.5), horizontal.EndPoint);
            Assert.Equal(0, horizontal.GradientStops[0].Color.A);
            Assert.Equal(1d / 6d, horizontal.GradientStops[1].Offset, 10);
            Assert.Equal(255, horizontal.GradientStops[1].Color.A);
            Assert.Equal(5d / 6d, horizontal.GradientStops[2].Offset, 10);
            Assert.Equal(0, horizontal.GradientStops[3].Color.A);
            Assert.Equal(new Point(0.5, 0), vertical.StartPoint);
            Assert.Equal(new Point(0.5, 1), vertical.EndPoint);
            Assert.Equal(0, vertical.GradientStops[0].Color.A);
            Assert.Equal(1d / 6d, vertical.GradientStops[1].Offset, 10);
            Assert.Equal(5d / 6d, vertical.GradientStops[2].Offset, 10);
            Assert.Equal(0, vertical.GradientStops[3].Color.A);
            Assert.Null(window.WidgetRoot.OpacityMask);
            Assert.Equal(420, window.Width);
            Assert.Equal(330, window.Height);
            Assert.Equal(280, window.WidgetRoot.Width);
            Assert.Equal(220, window.WidgetRoot.Height);
            Assert.Equal(HorizontalAlignment.Center, window.WidgetRoot.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Center, window.WidgetRoot.VerticalAlignment);
            Layout(window);
            Rect informationBounds = window.WidgetRoot.TransformToAncestor(window)
                .TransformBounds(new Rect(window.WidgetRoot.RenderSize));
            Assert.InRange(informationBounds.Left, 69, 71);
            Assert.InRange(informationBounds.Right, 349, 351);
            Assert.InRange(informationBounds.Top, 54, 56);
            Assert.InRange(informationBounds.Bottom, 274, 276);
        });
    }

    [Theory]
    [InlineData(50)]
    [InlineData(62.5)]
    [InlineData(75)]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public void reduced_mode_uses_150_dip_information_width_without_overflow(double scalePercent)
    {
        RunInSta(() =>
        {
            var window = new MainWindow { ViewModel = ReducedMaxContentViewModel() };
            window.ApplyVisualSettings(new AppSettings
            {
                DisplayMode = WidgetDisplayMode.Reduced,
                UiScalePercent = scalePercent,
                ShowDiskMetrics = true,
            }.Normalized());
            Layout(window);

            double scale = scalePercent / 100d;
            Assert.InRange(Math.Abs(window.Width - (150d * scale)), 0, 0.5);
            Assert.InRange(Math.Abs(window.Height - (WidgetHeightCalculator.Calculate(5) * scale)), 0, 0.5);
            Assert.Equal(Visibility.Collapsed, window.StandardContentPanel.Visibility);
            Assert.Equal(Visibility.Visible, window.ReducedContentPanel.Visibility);
            Assert.Equal(Visibility.Visible, window.ReducedDiskRow.Visibility);
            Assert.Equal(Visibility.Visible, window.ReducedNetworkRow.Visibility);
            Assert.All(
                new[]
                {
                    window.ReducedCpuBarHost,
                    window.ReducedMemoryBarHost,
                    window.ReducedGpuBarHost,
                    window.ReducedDiskBarHost,
                },
                bar => Assert.InRange(Math.Abs(bar.ActualWidth - 134d), 0, 0.5));

            Rect client = new(0, 0, window.Width, window.Height);
            foreach (FrameworkElement element in Descendants(window.ReducedContentPanel).OfType<FrameworkElement>()
                         .Where(element => element is TextBlock or Rectangle))
            {
                Rect bounds = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                Assert.True(bounds.Left >= -0.01, $"{element.GetType().Name} left {bounds.Left}");
                Assert.True(bounds.Top >= -0.01, $"{element.GetType().Name} top {bounds.Top}");
                Assert.True(bounds.Right <= client.Right + 0.01, $"{element.GetType().Name} right {bounds.Right} > {client.Right}");
                Assert.True(bounds.Bottom <= client.Bottom + 0.01, $"{element.GetType().Name} bottom {bounds.Bottom} > {client.Bottom}");
            }
            Assert.All(
                Descendants(window.ReducedContentPanel).OfType<TextBlock>(),
                text => Assert.True(
                    text.DesiredSize.Width <= text.ActualWidth + text.Margin.Left + text.Margin.Right + 0.5,
                    $"Text '{text.Text}' needs {text.DesiredSize.Width} DIP but has {text.ActualWidth} DIP at {scalePercent}%"));
        });
    }

    [Fact]
    public void repeated_display_mode_switches_do_not_accumulate_width_or_scale()
    {
        RunInSta(() =>
        {
            var window = new MainWindow();
            const double scale = 1.25;
            for (int index = 0; index < 12; index++)
            {
                WidgetDisplayMode mode = index % 2 == 0
                    ? WidgetDisplayMode.Reduced
                    : WidgetDisplayMode.Standard;
                window.ApplyVisualSettings(new AppSettings
                {
                    DisplayMode = mode,
                    UiScalePercent = scale * 100,
                }.Normalized());
                Layout(window);

                double baseWidth = mode == WidgetDisplayMode.Reduced ? 150d : 280d;
                var transform = Assert.IsType<ScaleTransform>(window.WidgetRoot.LayoutTransform);
                Assert.Equal(baseWidth, window.WidgetRoot.Width);
                Assert.InRange(Math.Abs(window.Width - (baseWidth * scale)), 0, 0.5);
                Assert.Equal(scale, transform.ScaleX, 10);
                Assert.Equal(scale, transform.ScaleY, 10);
            }
        });
    }

    [Fact]
    public void reduced_network_value_corpus_fits_without_rx_tx_overlap_at_each_scale()
    {
        RunInSta(() =>
        {
            MetricViewModel viewModel = ReducedMaxContentViewModel();
            var window = new MainWindow { ViewModel = viewModel };
            foreach (string value in new[] { "--", "N/A", "999 GB/s", "10000000 Kb/s" })
            {
                viewModel.NetworkRx = value;
                viewModel.NetworkTx = value;
                foreach (double scalePercent in new[] { 50d, 62.5d, 75d, 100d, 125d, 150d, 200d })
                {
                    window.ApplyVisualSettings(new AppSettings
                    {
                        DisplayMode = WidgetDisplayMode.Reduced,
                        UiScalePercent = scalePercent,
                    }.Normalized());
                    Layout(window);

                    TextBlock rx = window.ReducedNetworkReceiveRate;
                    TextBlock tx = window.ReducedNetworkSendRate;
                    Rect rxBounds = rx.TransformToAncestor(window.ReducedNetworkRow).TransformBounds(new Rect(rx.RenderSize));
                    Rect txBounds = tx.TransformToAncestor(window.ReducedNetworkRow).TransformBounds(new Rect(tx.RenderSize));
                    Assert.Equal(TextTrimming.None, rx.TextTrimming);
                    Assert.Equal(TextTrimming.None, tx.TextTrimming);
                    Assert.True(rx.DesiredSize.Width <= rx.ActualWidth + 0.5, $"Rx '{rx.Text}' does not fit at {scalePercent}%.");
                    Assert.True(tx.DesiredSize.Width <= tx.ActualWidth + 0.5, $"Tx '{tx.Text}' does not fit at {scalePercent}%.");
                    Assert.True(rxBounds.Bottom <= txBounds.Top + 0.01, $"Rx {rxBounds} overlaps Tx {txBounds} at {scalePercent}%.");
                }
            }
        });
    }

    [Fact]
    public void reduced_network_direction_columns_stay_fixed_when_values_change()
    {
        RunInSta(() =>
        {
            MetricViewModel viewModel = ReducedMaxContentViewModel();
            viewModel.NetworkPeakRx = "183 KB/s";
            viewModel.NetworkPeakTx = "45.1 KB/s";
            viewModel.NetworkPeakLabel = "20s max";
            var window = new MainWindow { ViewModel = viewModel };
            window.ApplyVisualSettings(new AppSettings
            {
                DisplayMode = WidgetDisplayMode.Reduced,
                ShowNetworkPeaks = true,
            }.Normalized());
            Layout(window);

            FrameworkElement[] arrows =
            [
                window.ReducedNetworkReceiveArrow,
                window.ReducedNetworkSendArrow,
                window.ReducedNetworkPeakReceiveArrow,
                window.ReducedNetworkPeakSendArrow,
            ];
            double[] initialLefts = arrows
                .Select(arrow => arrow.TransformToAncestor(window).TransformBounds(new Rect(arrow.RenderSize)).Left)
                .ToArray();
            Rect peakLabelBounds = window.ReducedNetworkPeakLabel
                .TransformToAncestor(window)
                .TransformBounds(new Rect(window.ReducedNetworkPeakLabel.RenderSize));
            Rect peakReceiveArrowBounds = window.ReducedNetworkPeakReceiveArrow
                .TransformToAncestor(window)
                .TransformBounds(new Rect(window.ReducedNetworkPeakReceiveArrow.RenderSize));
            Assert.Equal(
                peakReceiveArrowBounds.Top + (peakReceiveArrowBounds.Height / 2d),
                peakLabelBounds.Top + (peakLabelBounds.Height / 2d),
                6);

            viewModel.NetworkRx = "10000000 Kb/s";
            viewModel.NetworkTx = "999 GB/s";
            viewModel.NetworkPeakRx = "10000000 Kb/s";
            viewModel.NetworkPeakTx = "999 GB/s";
            Layout(window);

            double[] updatedLefts = arrows
                .Select(arrow => arrow.TransformToAncestor(window).TransformBounds(new Rect(arrow.RenderSize)).Left)
                .ToArray();
            Assert.Equal(initialLefts, updatedLefts);
            Assert.Equal(initialLefts[0], initialLefts[1], 6);
            Assert.Equal(initialLefts[2], initialLefts[3], 6);
            Assert.InRange(initialLefts[2] - initialLefts[0], 10d, 10.5d);
            Assert.Single(
                Descendants(window.ReducedNetworkRow).OfType<TextBlock>(),
                text => text.Text == "20s max");
        });
    }

    [Fact]
    public void four_edge_fades_multiply_smoothly_at_each_corner()
    {
        var settings = new AppSettings
        {
            BackgroundEnabled = true,
            BackgroundColor = "#FF123456",
            BackgroundOpacity = 0.5,
            BackgroundFillMode = BackgroundFillMode.EdgeFade,
            BackgroundEdgeFadePercent = 25,
            ShowCpuMetrics = false,
            ShowGpuMetrics = false,
            ForegroundColor = "#00000000",
            MutedColor = "#00000000",
            AccentColor = "#00000000",
            RxAccentColor = "#00000000",
            TxAccentColor = "#00000000",
        }.Normalized();

        RenderedOverlay rendered = RenderOverlayAtNaturalSize(settings);
        int informationLeft = 70;
        int informationTop = 29;
        int informationRight = informationLeft + 280;
        int informationBottom = informationTop + (int)WidgetHeightCalculator.Calculate(2);
        int horizontalCenter = informationTop + ((informationBottom - informationTop) / 2);
        int verticalCenter = informationLeft + 200;
        int leftHalfFade = informationLeft / 2;
        int rightHalfFade = informationRight + ((rendered.Width - informationRight) / 2);
        int topHalfFade = informationTop / 2;
        int bottomHalfFade = informationBottom + ((rendered.Height - informationBottom) / 2);
        byte[] edgeAlphas =
        [
            AlphaAt(rendered.Pixels, rendered.Width, leftHalfFade, horizontalCenter),
            AlphaAt(rendered.Pixels, rendered.Width, rightHalfFade, horizontalCenter),
            AlphaAt(rendered.Pixels, rendered.Width, verticalCenter, topHalfFade),
            AlphaAt(rendered.Pixels, rendered.Width, verticalCenter, bottomHalfFade),
        ];
        byte[] cornerAlphas =
        [
            AlphaAt(rendered.Pixels, rendered.Width, leftHalfFade, topHalfFade),
            AlphaAt(rendered.Pixels, rendered.Width, rightHalfFade, topHalfFade),
            AlphaAt(rendered.Pixels, rendered.Width, leftHalfFade, bottomHalfFade),
            AlphaAt(rendered.Pixels, rendered.Width, rightHalfFade, bottomHalfFade),
        ];
        byte informationAlpha = AlphaAt(rendered.Pixels, rendered.Width, informationLeft + 8, informationTop + 20);

        Assert.Equal(420, rendered.Width);
        Assert.Equal(174, rendered.Height);
        Assert.All(edgeAlphas, alpha => Assert.InRange(alpha, 55, 75));
        Assert.All(cornerAlphas, alpha => Assert.InRange(alpha, 20, 45));
        Assert.InRange(informationAlpha, 127, 128);
        Assert.All(cornerAlphas, cornerAlpha => Assert.All(edgeAlphas, edgeAlpha => Assert.True(cornerAlpha < edgeAlpha)));
    }

    [Fact]
    public void network_peak_setting_independently_controls_the_window_field()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings
            {
                ShowRecentPeaks = true,
                ShowNetworkPeaks = false,
            }.Normalized());

            Assert.True(window.ShowPeaksBox.IsChecked);
            Assert.False(window.ShowNetworkPeaksBox.IsChecked);
            Assert.False(window.NetworkPeakWindowBox.IsEnabled);

            window.ShowNetworkPeaksBox.IsChecked = true;

            Assert.True(window.NetworkPeakWindowBox.IsEnabled);
            Assert.True(window.ShowPeaksBox.IsChecked);
        });
    }

    [Fact]
    public void settings_window_selects_and_saves_reduced_display_mode()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings { DisplayMode = WidgetDisplayMode.Reduced }.Normalized());

            Assert.Equal(["Standard", "Reduced"], window.DisplayModeBox.Items.Cast<ComboBoxItem>().Select(item => item.Tag).ToArray());
            Assert.Equal(["通常幅（280 DIP）", "縮小表示（150 DIP）"], window.DisplayModeBox.Items.Cast<ComboBoxItem>().Select(item => item.Content).ToArray());
            Assert.Equal("Reduced", ((ComboBoxItem)window.DisplayModeBox.SelectedItem).Tag);
            window.Loaded += (_, _) => window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.ShowDialog());

            Assert.Equal(WidgetDisplayMode.Reduced, window.Result?.DisplayMode);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void metric_markers_and_network_peak_row_have_independent_visibility(
        bool showMetricPeaks,
        bool showNetworkPeaks)
    {
        RunInSta(() =>
        {
            var window = new MainWindow();

            window.ApplyVisualSettings(new AppSettings
            {
                ShowRecentPeaks = showMetricPeaks,
                ShowNetworkPeaks = showNetworkPeaks,
            }.Normalized());

            Visibility metricVisibility = showMetricPeaks ? Visibility.Visible : Visibility.Collapsed;
            Assert.Equal(metricVisibility, window.CpuPeakMarker.Visibility);
            Assert.Equal(metricVisibility, window.MemoryPeakMarker.Visibility);
            Assert.Equal(metricVisibility, window.GpuPeakMarker.Visibility);
            Assert.Equal(metricVisibility, window.DiskPeakMarker.Visibility);
            Assert.Equal(
                showNetworkPeaks ? Visibility.Visible : Visibility.Collapsed,
                window.NetworkPeakRow.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ReducedNetworkPeakReceiveRate.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ReducedNetworkPeakSendRate.Visibility);

            window.ApplyVisualSettings(new AppSettings
            {
                DisplayMode = WidgetDisplayMode.Reduced,
                ShowNetworkPeaks = showNetworkPeaks,
            }.Normalized());

            Assert.Equal(
                showNetworkPeaks ? Visibility.Visible : Visibility.Collapsed,
                window.ReducedNetworkPeakReceiveRate.Visibility);
            Assert.Equal(
                showNetworkPeaks ? Visibility.Visible : Visibility.Collapsed,
                window.ReducedNetworkPeakSendRate.Visibility);
            Assert.Equal(showNetworkPeaks ? 64d : 48d, window.ReducedNetworkRow.Height);
            Assert.Equal(
                WidgetHeightCalculator.Calculate(4) + (showNetworkPeaks ? 16d : 0d),
                window.Height);
        });
    }

    [Theory]
    [InlineData(50)]
    [InlineData(62.5)]
    [InlineData(75)]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public void reduced_network_peak_values_fit_at_each_scale(double scalePercent)
    {
        RunInSta(() =>
        {
            MetricViewModel viewModel = ReducedMaxContentViewModel();
            viewModel.NetworkPeakRx = "10000000 Kb/s";
            viewModel.NetworkPeakTx = "10000000 Kb/s";
            viewModel.NetworkPeakLabel = "60s max";
            var window = new MainWindow { ViewModel = viewModel };

            window.ApplyVisualSettings(new AppSettings
            {
                DisplayMode = WidgetDisplayMode.Reduced,
                UiScalePercent = scalePercent,
                ShowNetworkPeaks = true,
            }.Normalized());
            Layout(window);

            double scale = scalePercent / 100d;
            Assert.InRange(Math.Abs(window.Height - ((WidgetHeightCalculator.Calculate(4) + 16d) * scale)), 0, 0.5);
            foreach (TextBlock text in new[]
                     {
                         window.ReducedNetworkReceiveRate,
                         window.ReducedNetworkSendRate,
                         window.ReducedNetworkPeakReceiveRate,
                         window.ReducedNetworkPeakSendRate,
                     })
            {
                Rect bounds = text.TransformToAncestor(window).TransformBounds(new Rect(text.RenderSize));
                Assert.True(bounds.Right <= window.Width + 0.01, $"Text '{text.Text}' exceeds the window at {scalePercent}%.");
                Assert.True(bounds.Bottom <= window.Height + 0.01, $"Text '{text.Text}' exceeds the window at {scalePercent}%.");
                Assert.True(text.DesiredSize.Width <= text.ActualWidth + 0.5, $"Text '{text.Text}' does not fit at {scalePercent}%.");
            }
        });
    }

    [Theory]
    [InlineData(50)]
    [InlineData(62.5)]
    [InlineData(75)]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public void disk_primary_and_rates_share_cpu_and_network_anchors(double scalePercent)
    {
        RunInSta(() =>
        {
            var window = new MainWindow { ViewModel = MaxContentViewModel() };
            window.ApplyVisualSettings(new AppSettings
            {
                UiScalePercent = scalePercent,
                ShowDiskMetrics = true,
            }.Normalized());
            Layout(window);

            double dpiScale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            AssertDevicePixelAligned(window.CpuPrimaryValue, window.DiskPrimaryValue, window, dpiScale);
            AssertDevicePixelAligned(window.NetworkReceiveRate, window.DiskReadRate, window, dpiScale);
            AssertDevicePixelAligned(window.NetworkSendRate, window.DiskWriteRate, window, dpiScale);
        });
    }

    [Theory]
    [InlineData(false, false, false, false, false, 2)]
    [InlineData(false, true, true, false, false, 4)]
    [InlineData(true, false, false, true, true, 4)]
    [InlineData(true, true, true, true, true, 6)]
    public void metric_visibility_uses_collapsed_rows_dynamic_margins_and_height(
        bool showCpu,
        bool showGpu,
        bool showDisk,
        bool showBattery,
        bool batteryPresent,
        int expectedVisibleRows)
    {
        RunInSta(() =>
        {
            var window = new MainWindow();
            var settings = new AppSettings
            {
                ShowCpuMetrics = showCpu,
                ShowGpuMetrics = showGpu,
                ShowDiskMetrics = showDisk,
                ShowBatteryEstimate = showBattery,
            }.Normalized();

            foreach (WidgetDisplayMode mode in Enum.GetValues<WidgetDisplayMode>())
            {
                window.ApplyVisualSettings(settings with { DisplayMode = mode }, batteryPresent);

                FrameworkElement[] standardRows = [window.CpuRow, window.MemoryRow, window.GpuRow, window.DiskRow, window.NetworkRow, window.BatteryRow];
                FrameworkElement[] reducedRows = [window.ReducedCpuRow, window.ReducedMemoryRow, window.ReducedGpuRow, window.ReducedDiskRow, window.ReducedNetworkRow, window.ReducedBatteryRow];
                FrameworkElement[] activeRows = mode == WidgetDisplayMode.Standard ? standardRows : reducedRows;
                FrameworkElement[] visibleRows = activeRows.Where(row => row.Visibility == Visibility.Visible).ToArray();
                Assert.Equal(expectedVisibleRows, visibleRows.Length);
                Assert.Equal(WidgetHeightCalculator.Calculate(expectedVisibleRows), window.Height);
                Assert.Equal(showCpu ? Visibility.Visible : Visibility.Collapsed, standardRows[0].Visibility);
                Assert.Equal(showCpu ? Visibility.Visible : Visibility.Collapsed, reducedRows[0].Visibility);
                Assert.Equal(showGpu ? Visibility.Visible : Visibility.Collapsed, standardRows[2].Visibility);
                Assert.Equal(showGpu ? Visibility.Visible : Visibility.Collapsed, reducedRows[2].Visibility);
                Assert.Equal(showDisk ? Visibility.Visible : Visibility.Collapsed, standardRows[3].Visibility);
                Assert.Equal(showDisk ? Visibility.Visible : Visibility.Collapsed, reducedRows[3].Visibility);
                Visibility batteryVisibility = showBattery && batteryPresent ? Visibility.Visible : Visibility.Collapsed;
                Assert.Equal(batteryVisibility, standardRows[5].Visibility);
                Assert.Equal(batteryVisibility, reducedRows[5].Visibility);
                Assert.Equal(Visibility.Visible, standardRows[1].Visibility);
                Assert.Equal(Visibility.Visible, reducedRows[1].Visibility);
                Assert.Equal(Visibility.Visible, standardRows[4].Visibility);
                Assert.Equal(Visibility.Visible, reducedRows[4].Visibility);
                for (int index = 0; index < visibleRows.Length; index++)
                {
                    Assert.Equal(index == 0 ? 0 : WidgetHeightCalculator.RowGap, visibleRows[index].Margin.Top);
                }
            }
        });
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, null)]
    public void disconnected_disk_selection_is_kept_until_explicitly_changed(bool selectAuto, int? expected)
    {
        RunInSta(() =>
        {
            var current = new AppSettings { SelectedPhysicalDiskNumber = 3, ShowDiskMetrics = true }.Normalized();
            var context = new SettingsDialogContext(OptionalTelemetryCapabilities.Unknown, ImmutableArray.Create(0), "");
            var window = new SettingsWindow(current, context);
            Assert.Equal(2, window.PhysicalDiskBox.SelectedIndex);
            window.ScaleBox.Text = "120";
            if (selectAuto) window.PhysicalDiskBox.SelectedIndex = 0;
            window.Loaded += (_, _) => window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.True(window.ShowDialog());
            var saved = SettingsEditMerge.Merge(current, window.Result!).Normalized();
            Assert.Equal(120, saved.UiScalePercent);
            Assert.Equal(expected, saved.SelectedPhysicalDiskNumber);
        });
    }

    [Fact]
    public void settings_window_uses_preloaded_disk_context_without_native_enumeration()
    {
        RunInSta(() =>
        {
            const string status = "Windowsボリュームが複数ディスクにまたがるため自動選択できません。";
            var context = new SettingsDialogContext(
                OptionalTelemetryCapabilities.Unknown,
                ImmutableArray.Create(0, 2),
                status);
            var window = new SettingsWindow(new AppSettings().Normalized(), context);

            Assert.Equal(3, window.PhysicalDiskBox.Items.Count);
            Assert.Equal(status, window.DiskStatusText.Text);
        });
    }

    [Fact]
    public void validation_moves_to_the_category_that_owns_the_invalid_field()
    {
        RunInSta(() =>
        {
            AssertValidation(window => window.IntervalBox.Text = "invalid", 0, "全体設定");
            AssertValidation(window => window.HorizontalMarginBox.Text = "invalid", 1, "表示位置");
            AssertValidation(window => window.ForegroundBox.Text = "invalid", 2, "外観");
            AssertValidation(window => window.BackgroundColorBox.Text = "#1234", 2, "外観");
            AssertValidation(window => window.GpuLuidBox.Text = "not-hex", 4, "GPU");
            AssertValidation(window => window.NetworkLuidsBox.Text = "not-a-luid", 6, "NET");
            AssertValidation(window =>
            {
                window.BatteryChargeModeBox.SelectedIndex = 1;
                window.BatteryChargeTargetBox.Text = "49";
            }, 7, "BAT");
        });

        static void AssertValidation(Action<SettingsWindow> makeInvalid, int expectedCategory, string messagePrefix)
        {
            var window = new SettingsWindow(new AppSettings().Normalized());
            window.CategoryTabs.SelectedIndex = 8;
            makeInvalid(window);

            window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(expectedCategory, window.CategoryTabs.SelectedIndex);
            Assert.StartsWith(messagePrefix, window.ValidationMessage.Text, StringComparison.Ordinal);
        }
    }

    private static XElement LoadWindow()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MainWindow.xaml");
        return XDocument.Load(path).Root!;
    }

    private static byte[] RenderOverlay(AppSettings settings) => RenderOverlay(settings, new MetricViewModel());

    private static byte[] RenderOverlay(AppSettings settings, MetricViewModel viewModel)
    {
        return RunInSta(() =>
        {
            var window = new MainWindow();
            window.ViewModel = viewModel;
            window.ApplyVisualSettings(settings.Normalized());
            Layout(window);
            Assert.Equal(1d, window.Opacity);

            var bitmap = new RenderTargetBitmap(280, 220, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            int stride = 280 * 4;
            var pixels = new byte[stride * 220];
            bitmap.CopyPixels(pixels, stride, 0);
            return pixels;
        });
    }

    private static RenderedOverlay RenderOverlayAtNaturalSize(AppSettings settings)
    {
        return RunInSta(() =>
        {
            var window = new MainWindow();
            window.ApplyVisualSettings(settings.Normalized());
            Layout(window);
            int width = (int)Math.Round(window.Width);
            int height = (int)Math.Round(window.Height);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            int stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            return new RenderedOverlay(pixels, width, height);
        });
    }

    [Fact]
    public void settings_window_labels_scale_range_as_50_to_200_percent()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized());
            Layout(window);

            Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text == "表示倍率（50～200%）");
            Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("75～200", StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("50", 50)]
    [InlineData("60", 60)]
    [InlineData("62.5", 62.5)]
    [InlineData("74", 74)]
    [InlineData("75", 75)]
    [InlineData("100", 100)]
    [InlineData("200", 200)]
    public void settings_window_saves_scale_from_50_to_200_percent_and_shows_it_again(string text, double expected)
    {
        RunInSta(() =>
        {
            AppSettings current = new AppSettings { UiScalePercent = 85 }.Normalized();
            var window = new SettingsWindow(current);
            Assert.Equal("85", window.ScaleBox.Text);
            window.ScaleBox.Text = text;
            window.Loaded += (_, _) => window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.True(window.ShowDialog());
            Assert.Equal(expected, window.Result?.UiScalePercent);
            AppSettings saved = SettingsEditMerge.Merge(current, window.Result!).Normalized();
            Assert.Equal(expected, saved.UiScalePercent);
            Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), new SettingsWindow(saved).ScaleBox.Text);
        });
    }

    [Theory]
    [InlineData("49.9")]
    [InlineData("49")]
    [InlineData("200.1")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void settings_window_rejects_scale_outside_50_to_200_percent_with_the_range(string text)
    {
        RunInSta(() =>
        {
            bool saved = false;
            AppSettings settings = new AppSettings { UiScalePercent = 85 }.Normalized();
            var window = new SettingsWindow(settings, SettingsDialogContext.Unknown, () => settings, null,
                (_, _) => { saved = true; return "unexpected save"; });
            window.ScaleBox.Text = text;

            window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(saved);
            Assert.Null(window.Result);
            Assert.Equal(0, window.CategoryTabs.SelectedIndex);
            Assert.Equal(SettingsWindow.UiScaleValidationMessage, window.ValidationMessage.Text);
            Assert.Contains("50～200%", window.ValidationMessage.Text, StringComparison.Ordinal);
            Assert.Equal(85, settings.UiScalePercent);
        });
    }

    [Theory]
    [InlineData("50")]
    [InlineData("49.9")]
    public void settings_window_cancel_after_scale_edit_keeps_previous_scale(string text)
    {
        RunInSta(() =>
        {
            bool saved = false;
            AppSettings settings = new AppSettings { UiScalePercent = 85 }.Normalized();
            var window = new SettingsWindow(settings, SettingsDialogContext.Unknown, () => settings, null,
                (_, _) => { saved = true; return "unexpected save"; });
            window.ScaleBox.Text = text;
            bool rejectedFirst = !SettingsWindow.TryParseUiScalePercent(text, out _);
            window.Loaded += (_, _) =>
            {
                if (rejectedFirst)
                {
                    // Error first, then cancel.
                    window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(SettingsWindow.UiScaleValidationMessage, window.ValidationMessage.Text);
                }
                window.DialogResult = false;
            };

            Assert.False(window.ShowDialog());
            Assert.False(saved);
            Assert.Null(window.Result);
            Assert.Equal(85, settings.UiScalePercent);
            Assert.Equal("85", new SettingsWindow(settings).ScaleBox.Text);
        });
    }

    [Theory]
    [InlineData(50)]
    [InlineData(62.5)]
    [InlineData(74)]
    [InlineData(100)]
    public void peak_markers_cover_at_least_one_physical_pixel_at_96_dpi(double scalePercent)
    {
        RunInSta(() =>
        {
            // Rendering at 96 DPI corresponds to an OS display scale of 100%. With
            // SnapsToDevicePixels a marker narrower than one pixel renders as either a full
            // pixel or nothing depending on its sub-pixel position, so sweep the offset
            // across more than one rendered DIP and require every position to cover a pixel.
            (byte[] Pixels, int Width, int Height) Render(bool showPeaks, double offset)
            {
                var viewModel = new MetricViewModel
                {
                    CpuPeakOffset = offset,
                    MemoryPeakOffset = offset,
                    GpuPeakOffset = offset,
                    DiskPeakOffset = offset,
                };
                var window = new MainWindow { ViewModel = viewModel };
                window.ApplyVisualSettings(new AppSettings
                {
                    UiScalePercent = scalePercent,
                    ShowRecentPeaks = showPeaks,
                    // Keep the network peak text hidden so only the bar markers differ.
                    ShowNetworkPeaks = false,
                    ShowDiskMetrics = true,
                }.Normalized());
                Layout(window);
                int width = (int)Math.Ceiling(window.Width);
                int height = (int)Math.Ceiling(window.Height);
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var pixels = new byte[width * 4 * height];
                bitmap.CopyPixels(pixels, width * 4, 0);
                window.Close();
                return (pixels, width, height);
            }

            var without = Render(showPeaks: false, offset: 0);
            double[] offsets = [0d, 225d, .. Enumerable.Range(0, 23).Select(step => 30d + (step * 0.1))];
            var failures = new System.Collections.Generic.List<string>();
            foreach (double offset in offsets)
            {
                var with = Render(showPeaks: true, offset);
                Assert.Equal(without.Width, with.Width);
                Assert.Equal(without.Height, with.Height);
                int bestScanlineCoverage = 0;
                for (int y = 0; y < with.Height; y++)
                {
                    int coverage = 0;
                    for (int x = 0; x < with.Width; x++)
                    {
                        int index = (((y * with.Width) + x) * 4) + 3;
                        coverage += Math.Max(0, with.Pixels[index] - without.Pixels[index]);
                    }
                    bestScanlineCoverage = Math.Max(bestScanlineCoverage, coverage);
                }
                if (bestScanlineCoverage < 230)
                {
                    failures.Add(string.Create(CultureInfo.InvariantCulture, $"{offset:F1}:{bestScanlineCoverage / 255d:F2}px"));
                }
            }

            Assert.True(failures.Count == 0, $"Peak markers cover less than one physical pixel at {scalePercent}%: {string.Join(", ", failures)}");
        });
    }

    [Fact]
    public void settings_window_reports_interval_errors_separately_from_scale()
    {
        RunInSta(() =>
        {
            var window = new SettingsWindow(new AppSettings().Normalized());
            window.IntervalBox.Text = "0.4";
            window.ScaleBox.Text = "50";

            window.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Null(window.Result);
            Assert.Contains("更新間隔", window.ValidationMessage.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("表示倍率", window.ValidationMessage.Text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(WidgetDisplayMode.Standard, false)]
    [InlineData(WidgetDisplayMode.Standard, true)]
    [InlineData(WidgetDisplayMode.Reduced, false)]
    [InlineData(WidgetDisplayMode.Reduced, true)]
    public void fifty_percent_halves_the_information_area_and_window_outline(WidgetDisplayMode mode, bool edgeFade)
    {
        RunInSta(() =>
        {
            AppSettings Settings(double scalePercent) => new AppSettings
            {
                DisplayMode = mode,
                UiScalePercent = scalePercent,
                ShowDiskMetrics = true,
                BackgroundEnabled = edgeFade,
                BackgroundOpacity = 0.5,
                BackgroundFillMode = edgeFade ? BackgroundFillMode.EdgeFade : BackgroundFillMode.Solid,
                BackgroundEdgeFadePercent = 25,
            }.Normalized();
            var full = new MainWindow { ViewModel = MaxContentViewModel() };
            full.ApplyVisualSettings(Settings(100));
            Layout(full);
            var half = new MainWindow { ViewModel = MaxContentViewModel() };
            half.ApplyVisualSettings(Settings(50));
            Layout(half);

            Rect fullInformation = full.WidgetRoot.TransformToAncestor(full).TransformBounds(new Rect(full.WidgetRoot.RenderSize));
            Rect halfInformation = half.WidgetRoot.TransformToAncestor(half).TransformBounds(new Rect(half.WidgetRoot.RenderSize));
            Assert.InRange(Math.Abs(halfInformation.Width - (fullInformation.Width / 2)), 0, 0.5);
            Assert.InRange(Math.Abs(halfInformation.Height - (fullInformation.Height / 2)), 0, 0.5);
            Assert.InRange(Math.Abs(half.Width - (full.Width / 2)), 0, 0.5);
            Assert.InRange(Math.Abs(half.Height - (full.Height / 2)), 0, 0.5);
            Assert.InRange(Math.Abs(half.RequiredWindowSizeDip.Width - (full.RequiredWindowSizeDip.Width / 2)), 0, 0.5);
            Assert.InRange(Math.Abs(half.RequiredWindowSizeDip.Height - (full.RequiredWindowSizeDip.Height / 2)), 0, 0.5);
        });
    }

    [Fact]
    public void scale_round_trip_and_display_mode_switches_keep_the_selected_scale()
    {
        RunInSta(() =>
        {
            var window = new MainWindow { ViewModel = MaxContentViewModel() };
            (double Scale, WidgetDisplayMode Mode)[] steps =
            [
                (50, WidgetDisplayMode.Standard),
                (200, WidgetDisplayMode.Standard),
                (50, WidgetDisplayMode.Standard),
                (50, WidgetDisplayMode.Reduced),
                (50, WidgetDisplayMode.Standard),
            ];
            foreach ((double scalePercent, WidgetDisplayMode mode) in steps)
            {
                window.ApplyVisualSettings(new AppSettings { UiScalePercent = scalePercent, DisplayMode = mode }.Normalized());
                Layout(window);

                double scale = scalePercent / 100d;
                double baseWidth = mode == WidgetDisplayMode.Reduced ? 150d : 280d;
                var transform = Assert.IsType<ScaleTransform>(window.WidgetRoot.LayoutTransform);
                Assert.Equal(scale, transform.ScaleX, 10);
                Assert.Equal(scale, transform.ScaleY, 10);
                Assert.Equal(baseWidth, window.WidgetRoot.Width);
                Assert.InRange(Math.Abs(window.Width - (baseWidth * scale)), 0, 0.5);
            }
        });
    }

    [Theory]
    [InlineData(0.5, 2)]
    [InlineData(0.6, 2)]
    [InlineData(0.625, 2)]
    [InlineData(0.74, 2)]
    [InlineData(0.75, 2)]
    [InlineData(0.85, 2)]
    [InlineData(1.0, 1)]
    [InlineData(1.4, 1)]
    [InlineData(2.0, 1)]
    [InlineData(double.NaN, 1)]
    public void peak_marker_local_width_is_a_whole_number_covering_one_dip(double scale, double expected)
    {
        double width = MainWindow.GetPeakMarkerWidth(scale);

        Assert.Equal(expected, width);
        if (double.IsFinite(scale))
        {
            Assert.True(width * scale >= 1d);
        }
    }

    [Theory]
    [InlineData(50, 0)]
    [InlineData(50, 225)]
    [InlineData(62.5, 225)]
    [InlineData(74, 225)]
    [InlineData(75, 225)]
    [InlineData(100, 225)]
    [InlineData(200, 225)]
    public void peak_markers_render_at_least_one_dip_and_end_inside_their_bar(double scalePercent, double offset)
    {
        RunInSta(() =>
        {
            MetricViewModel viewModel = MaxContentViewModel();
            var window = new MainWindow { ViewModel = viewModel };
            window.ApplyVisualSettings(new AppSettings
            {
                UiScalePercent = scalePercent,
                ShowRecentPeaks = true,
                ShowDiskMetrics = true,
            }.Normalized());
            viewModel.CpuPeakOffset = offset;
            viewModel.MemoryPeakOffset = offset;
            viewModel.GpuPeakOffset = offset;
            viewModel.DiskPeakOffset = offset;
            Layout(window);
            // Layout rounding snaps the bar and the marker to device pixels in their unscaled
            // coordinates, so allow one such pixel after the scale transform.
            double roundingTolerance = (scalePercent / 100d / VisualTreeHelper.GetDpi(window).PixelsPerDip) + 0.01;

            foreach (Rectangle marker in new[] { window.CpuPeakMarker, window.MemoryPeakMarker, window.GpuPeakMarker, window.DiskPeakMarker })
            {
                Assert.Equal(Visibility.Visible, marker.Visibility);
                var bar = Assert.IsAssignableFrom<FrameworkElement>(VisualTreeHelper.GetParent(marker));
                Rect markerBounds = marker.TransformToAncestor(window).TransformBounds(new Rect(marker.RenderSize));
                Rect barBounds = bar.TransformToAncestor(window).TransformBounds(new Rect(bar.RenderSize));
                Assert.True(markerBounds.Width >= 0.999, $"{marker.Name} is {markerBounds.Width} DIP wide at {scalePercent}%.");
                Assert.True(markerBounds.Height > 0, $"{marker.Name} has no height at {scalePercent}%.");
                Assert.True(markerBounds.Right <= barBounds.Right + roundingTolerance, $"{marker.Name} ends at {markerBounds.Right} past {barBounds.Right} at {scalePercent}%.");
                Assert.True(markerBounds.Left >= barBounds.Left - markerBounds.Width - roundingTolerance, $"{marker.Name} starts at {markerBounds.Left} before {barBounds.Left} at {scalePercent}%.");
            }
        });
    }

    private static MetricViewModel MaxContentViewModel() => new()
    {
        CpuValue = "100",
        CpuUnit = "%",
        CpuFrequency = "9.99 GHz*",
        CpuPower = "999.9 W",
        MemoryValue = "100",
        MemoryUnit = "%",
        MemoryUsage = "120/100 GiB",
        GpuValue = "100",
        GpuUnit = "%",
        GpuMemory = "120/100 GiB",
        GpuPower = "999.9 W",
        DiskValue = "100",
        DiskRead = "999 GB/s",
        DiskWrite = "999 GB/s",
        NetworkRx = "999 GB/s",
        NetworkTx = "999 GB/s",
        CpuBarFraction = 1d,
        MemoryBarFraction = 1d,
        GpuBarFraction = 1d,
    };

    private static MetricViewModel ReducedMaxContentViewModel() => new()
    {
        CpuValue = "100",
        CpuUnit = "%",
        MemoryValue = "100",
        MemoryUnit = "%",
        GpuValue = "100",
        GpuUnit = "%",
        DiskValue = "100",
        NetworkRx = "10000000 Kb/s",
        NetworkTx = "10000000 Kb/s",
        BatteryPrimary = "100%",
        CpuBarFraction = 1d,
        MemoryBarFraction = 1d,
        GpuBarFraction = 1d,
        DiskBarFraction = 1d,
    };

    private static byte AlphaAt(byte[] pixels, int x, int y) => pixels[((y * 280) + x) * 4 + 3];

    private static byte AlphaAt(byte[] pixels, int width, int x, int y) => pixels[((y * width) + x) * 4 + 3];

    private sealed record RenderedOverlay(byte[] Pixels, int Width, int Height);

    private static void AssertDevicePixelAligned(
        FrameworkElement expected,
        FrameworkElement actual,
        Visual ancestor,
        double dpiScale)
    {
        double expectedRight = expected.TransformToAncestor(ancestor).TransformBounds(new Rect(expected.RenderSize)).Right;
        double actualRight = actual.TransformToAncestor(ancestor).TransformBounds(new Rect(actual.RenderSize)).Right;
        double deltaPixels = (actualRight - expectedRight) * dpiScale;
        Assert.True(
            Math.Abs(deltaPixels) <= 1,
            $"Expected right {expectedRight:F3} DIP, actual {actualRight:F3} DIP, delta {deltaPixels:F3} device px.");
    }

    private static void Layout(Window window)
    {
        if (!window.IsVisible)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -10000;
            window.Top = -10000;
            window.ShowActivated = false;
            window.Show();
            (testWindows ??= []).Add(window);
        }
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        window.UpdateLayout();
    }

    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunInSta(Action action) => RunInSta(() =>
    {
        action();
        return true;
    });

    private static T RunInSta<T>(Func<T> action)
    {
        T result = default;
        Exception error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                if (testWindows is not null)
                {
                    foreach (Window window in testWindows)
                    {
                        window.Close();
                    }
                    testWindows.Clear();
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            ExceptionDispatchInfo.Capture(error).Throw();
        }
        return result!;
    }

    private static XElement FindOuterRowElement(XElement window, string label)
    {
        XNamespace presentation = window.Name.Namespace;
        XElement stack = FindStandardPanel(window);
        foreach (XElement row in stack.Elements(presentation + "Grid"))
        {
            if (row.Descendants(presentation + "TextBlock").Any(text => text.Attribute("Text")?.Value == label))
            {
                return row;
            }
        }
        throw new InvalidOperationException($"Label row was not found: {label}");
    }

    private static XElement FindStandardPanel(XElement window) =>
        FindNamedElement(window, "StackPanel", "StandardContentPanel");

    private static XElement FindNamedElement(XElement root, string localName, string name)
    {
        XNamespace presentation = root.Name.Namespace;
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        return root.Descendants(presentation + localName)
            .Single(element => element.Attribute(xaml + "Name")?.Value == name);
    }

    private static string[] FindMetricLabels(XElement window) =>
        new[] { "CPU", "MEM", "GPU", "DISK", "NET", "BAT" }
            .Where(label => FindOuterRowElement(window, label) is not null)
            .ToArray();
}
