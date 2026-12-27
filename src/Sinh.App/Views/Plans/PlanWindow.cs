using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Sinh.Core;
using PackIconKind = MaterialDesignThemes.Wpf.PackIconKind;

namespace Sinh.App;

public sealed class PlanWindow : SithiWindow
{
    public PlanWindow(SyncPlan plan, bool canApply, string? displaySource = null, string? displayDestination = null, IReadOnlyList<SpaceEstimate>? space = null)
    {
        Title = "SITHI — план изменений"; Width = 1000; Height = 650; MinWidth = 650; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var grid = new Grid { Margin = new Thickness(24) }; grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); Content = grid;
        displaySource ??= plan.Request.Source; displayDestination ??= plan.Request.Destination;
        var spaceSummary = string.Join("\n", (space ?? []).Select(estimate =>
        {
            var path = estimate.Root == plan.Source.Root ? displaySource : displayDestination;
            return estimate.Available is { } available && estimate.Remaining is { } remaining
                ? Localizer.Format("PlanSpace", path, Localizer.FileSize(available), Localizer.FileSize(estimate.PeakBytes), Localizer.FileSize(Math.Max(0, remaining))) +
                    (estimate.Fits == false ? " · " + Localizer.T("Места может не хватить") : "")
                : Localizer.Format("PlanSpaceUnknown", path, Localizer.FileSize(estimate.PeakBytes));
        }));
        var deletions = plan.Deletes;
        var requiresExplicitApply = canApply && deletions > 0;
        var summary = new StackPanel();
        if (requiresExplicitApply)
        {
            var warning = new DockPanel();
            var icon = ActionContent.Icon(PackIconKind.AlertOutline, 28);
            icon.SetResourceReference(ForegroundProperty, "WarningInk");
            icon.Margin = new Thickness(0, 0, 12, 8);
            warning.Children.Add(icon);
            var label = new TextBlock
            {
                Text = Localizer.Format("ConfirmPlanDeletions", deletions),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            label.SetResourceReference(FontSizeProperty, "SectionFontSize");
            warning.Children.Add(label);
            summary.Children.Add(warning);
        }
        summary.Children.Add(new TextBlock { Text = Localizer.Format("PlanSummary", plan.Operations.Count, deletions, Localizer.FileSize(plan.CopyBytes),
            plan.Conflicts.Count, displaySource, displayDestination, Localizer.FileSize(plan.SourceBytes), Localizer.FileSize(plan.DestinationBytes)) +
            (plan.DestinationChanged ? "\n" + Localizer.T("В назначении обнаружены изменения после последней синхронизации.") : "") +
            (spaceSummary.Length == 0 ? "" : "\n" + spaceSummary + "\n" + Localizer.T("Оценка без запаса на архив и историю.")), TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(new ScrollViewer
        {
            Content = summary, MaxHeight = 160, Margin = new Thickness(0, 0, 0, 16),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        var table = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, ItemsSource = plan.Operations, EnableRowVirtualization = true, EnableColumnVirtualization = true, CanUserAddRows = false };
        table.Columns.Add(new DataGridTextColumn { Header = "Действие", Binding = new Binding("Action") { Converter = Localizer.CaptionConverter }, Width = 150 });
        table.Columns.Add(new DataGridTextColumn { Header = "Файл / папка", Binding = new Binding("RelativePath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        table.Columns.Add(new DataGridTextColumn { Header = "Размер", Binding = new Binding(nameof(Operation.DisplayBytes)) { Converter = new FileSizeConverter() }, Width = 130 });
        table.Columns.Add(new DataGridTextColumn { Header = "Корень назначения", Binding = new Binding("Root") { Converter = new DisplayRootConverter(plan.Source.Root, displaySource, plan.Destination.Root, displayDestination) }, Width = 200 });
        foreach (var column in table.Columns.OfType<DataGridTextColumn>())
        {
            var style = new Style(typeof(TextBlock), (Style)FindResource(typeof(TextBlock)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding("Text") { RelativeSource = RelativeSource.Self }));
            column.ElementStyle = style;
        }
        var tabs = new TabControl(); tabs.Items.Add(new TabItem { Header = "Операции", Content = table });
        var skippedPaths = plan.SkippedPaths;
        if (skippedPaths.Count > 0)
        {
            var skipped = new ListBox { ItemsSource = skippedPaths };
            VirtualizingPanel.SetIsVirtualizing(skipped, true);
            tabs.Items.Add(new TabItem { Header = Localizer.T("Пропущены: исключения и ссылки") + " · " + skippedPaths.Count, Content = skipped });
        }
        if (plan.Conflicts.Count > 0)
        {
            var conflicts = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, ItemsSource = plan.Conflicts, EnableRowVirtualization = true, CanUserAddRows = false };
            conflicts.Columns.Add(new DataGridTextColumn { Header = "Файл", Binding = new Binding("RelativePath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            conflicts.Columns.Add(new DataGridTextColumn { Header = "Решение", Binding = new Binding("Resolution") { Converter = Localizer.CaptionConverter }, Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
            tabs.Items.Add(new TabItem { Header = "Конфликты", Content = conflicts });
        }
        var card = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 8),
            BorderThickness = new Thickness(1)
        };
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        card.SetResourceReference(Border.BackgroundProperty, "Panel");
        if (tabs.Items.Count == 1)
        {
            ((TabItem)tabs.Items[0]).Content = null;
            card.Child = table;
        }
        else card.Child = tabs;
        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) }; Grid.SetRow(buttons, 2); grid.Children.Add(buttons);
        if (canApply)
        {
            var apply = ActionContent.Button(requiresExplicitApply ? "Применить с удалениями" : "Применить этот план",
                requiresExplicitApply ? PackIconKind.AlertOutline : PackIconKind.Check);
            if (requiresExplicitApply)
            {
                apply.SetResourceReference(ForegroundProperty, "WarningInk");
                apply.SetResourceReference(BorderBrushProperty, "DangerLine");
                apply.SetResourceReference(BackgroundProperty, "DangerFill");
            }
            apply.IsDefault = !requiresExplicitApply;
            apply.IsEnabled = plan.Operations.Count > 0;
            apply.Click += (_, _) => DialogResult = true;
            buttons.Children.Add(apply);
        }
        var close = ActionContent.Button(canApply ? "Отмена" : "Закрыть", PackIconKind.Close);
        close.SetResourceReference(StyleProperty, "QuietAction");
        close.IsCancel = true;
        buttons.Children.Insert(0, close);
        if (requiresExplicitApply) ContentRendered += (_, _) => close.Focus();
    }
    private sealed class FileSizeConverter : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => value is long bytes ? Localizer.FileSize(bytes) : "";
        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
    }
    private sealed class DisplayRootConverter(string source, string displaySource, string destination, string displayDestination) : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => value as string == source ? displaySource : value as string == destination ? displayDestination : value;
        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
    }
}
