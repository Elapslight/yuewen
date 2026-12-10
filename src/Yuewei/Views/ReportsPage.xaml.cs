using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Yuewei.Services;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class ReportsPage : UserControl
{
    public ReportsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyThemeVariant();
        Services.ThemeService.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => Services.ThemeService.ThemeChanged -= OnThemeChanged;
    }

    private ReportsViewModel? Vm => DataContext as ReportsViewModel;

    private void OnThemeChanged() => Dispatcher.Invoke(ApplyThemeVariant);

    /// <summary>The Markdown viewer lives inside the split pane (no x:Name is allowed there),
    /// so it is located in the visual tree and re-bound with the current theme variant.</summary>
    private void ApplyThemeVariant()
    {
        try
        {
            var viewer = FindViewer(this);
            if (viewer == null) return;
            var binding = new System.Windows.Data.Binding(nameof(ReportsViewModel.Markdown))
            {
                Converter = new MarkdownToDocumentConverter(),
                ConverterParameter = ThemeService.IsDark ? "dark" : "light"
            };
            viewer.SetBinding(FlowDocumentScrollViewer.DocumentProperty, binding);
        }
        catch { }
    }

    private static FlowDocumentScrollViewer? FindViewer(DependencyObject root, int depth = 0)
    {
        if (depth > 30) return null;
        if (root is FlowDocumentScrollViewer viewer) return viewer;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindViewer(VisualTreeHelper.GetChild(root, i), depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    private void OnGenerate(object sender, RoutedEventArgs e) => Vm?.GenerateToday();

    private void OnRegenerate(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected == null) { Vm?.GenerateToday(); return; }
        if (DateTime.TryParse(Vm.Selected.Date, out var d)) Vm.Generate(d);
    }

    private void OnCopyMd(object sender, RoutedEventArgs e) => Vm?.CopyMarkdown();

    private void OnCopyPlain(object sender, RoutedEventArgs e) => Vm?.CopyToClipboardAsPlain();

    private void OnExport(object sender, RoutedEventArgs e) => Vm?.ExportMarkdown();

    private void OnDelete(object sender, RoutedEventArgs e) => Vm?.Delete();
}
