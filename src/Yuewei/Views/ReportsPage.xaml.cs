using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Yuewei.Models;
using Yuewei.Services;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class ReportsPage : UserControl
{
    private readonly DispatcherTimer _annotationTimer;
    private DigestRecord? _target;
    private bool _loadingDocument;
    private bool _syncingFontSize;
    private bool _dirty;
    private bool _hooked;
    private RichTextBox? _editor;
    private ComboBox? _fontSizeBox;

    public ReportsPage()
    {
        InitializeComponent();
        _annotationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _annotationTimer.Tick += (_, _) =>
        {
            _annotationTimer.Stop();
            SaveAnnotation();
        };

        DataContextChanged += (_, _) => Hook();
        Loaded += (_, _) =>
        {
            Services.ThemeService.ThemeChanged -= OnThemeChanged;
            Services.ThemeService.ThemeChanged += OnThemeChanged;
            Hook();
            LoadDocument();
        };
        Unloaded += (_, _) =>
        {
            SaveAnnotation();
            if (Vm != null) Vm.PropertyChanged -= OnVmPropertyChanged;
            _hooked = false;
            Services.ThemeService.ThemeChanged -= OnThemeChanged;
        };
    }

    private ReportsViewModel? Vm => DataContext as ReportsViewModel;

    private void Hook()
    {
        if (_hooked) return;
        if (Vm == null) return;
        Vm.PropertyChanged += OnVmPropertyChanged;
        _hooked = true;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReportsViewModel.Selected) or nameof(ReportsViewModel.Markdown))
            LoadDocument();
    }

    private void OnThemeChanged() => Dispatcher.Invoke(() =>
    {
        if (IsLoaded) LoadDocument();
    });

    /// <summary>Wheel over the header / toolbar / margins scrolls the digest text too — v1.3.0
    /// users reported the wheel "doing nothing" when the pointer was not exactly over the text.</summary>
    private void OnWheelScroll(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        var editor = Editor;
        if (editor == null) return;
        if (e.OriginalSource is DependencyObject src && IsWithin(src, editor)) return; // editor scrolls itself
        var scroller = FindChild<ScrollViewer>(editor);
        if (scroller == null || scroller.ScrollableHeight <= 0) return;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta * 0.7);
        e.Handled = true;
    }

    private static bool IsWithin(DependencyObject? node, DependencyObject root)
    {
        while (node != null)
        {
            if (ReferenceEquals(node, root)) return true;
            node = node is System.Windows.Media.Visual visual
                ? System.Windows.Media.VisualTreeHelper.GetParent(visual)
                : System.Windows.LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    // ---------------- editor access ----------------

    private RichTextBox? Editor
    {
        get
        {
            if (_editor is { IsLoaded: true }) return _editor;
            _editor = FindChild<RichTextBox>(this);
            return _editor;
        }
    }

    private ComboBox? FontSizeBox
    {
        get
        {
            if (_fontSizeBox is { IsLoaded: true }) return _fontSizeBox;
            _fontSizeBox = FindChild<ComboBox>(this, c => (c.Tag as string) == "digest-fontsize");
            return _fontSizeBox;
        }
    }

    private static T? FindChild<T>(DependencyObject root, Func<T, bool>? predicate = null)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (predicate == null || predicate(match))) return match;
            var nested = FindChild(child, predicate);
            if (nested != null) return nested;
        }
        return null;
    }

    // ---------------- load / save ----------------

    private void LoadDocument()
    {
        var editor = Editor;
        if (editor == null) return;
        SaveAnnotation();

        var digest = Vm?.Selected;
        _target = digest;
        _loadingDocument = true;
        _dirty = false;
        try
        {
            if (digest == null)
            {
                editor.Document = new FlowDocument();
                editor.IsEnabled = false;
                SyncFontSizeBox(0);
                return;
            }

            editor.IsEnabled = true;
            FlowDocument doc;
            if (!string.IsNullOrWhiteSpace(digest.AnnotationXaml))
            {
                doc = RichTextService.BuildDocument(digest.AnnotationXaml,
                    MarkdownText.Plain(digest.Markdown), digest.AnnotationFontSize);
            }
            else
            {
                doc = MarkdownText.ToDocument(digest.Markdown ?? "", ThemeService.IsDark);
                if (digest.AnnotationFontSize > 0) doc.FontSize = digest.AnnotationFontSize;
            }
            doc.SetResourceReference(TextElement.ForegroundProperty, "B.TextSecondary");
            editor.Document = doc;
            editor.CaretPosition = doc.ContentStart;
            SyncFontSizeBox(digest.AnnotationFontSize <= 0 ? doc.FontSize : digest.AnnotationFontSize);
        }
        finally
        {
            _loadingDocument = false;
        }
    }

    /// <summary>Persist the annotation XAML to the digest that was being edited.
    /// Only writes when the user actually formatted something — merely viewing must not
    /// bake the rendered Markdown into AnnotationXaml.</summary>
    private void SaveAnnotation()
    {
        _annotationTimer.Stop();
        var digest = _target;
        _target = null;
        if (digest == null || !_dirty) return;
        _dirty = false;
        var editor = Editor;
        if (editor == null) return;
        try
        {
            digest.AnnotationXaml = RichTextService.ToXaml(editor.Document);
            digest.AnnotationFontSize = editor.Document.FontSize;
            Vm?.State.MarkDirty("digests");
        }
        catch { }
    }

    private void OnRichTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingDocument) return;
        var digest = Vm?.Selected;
        if (digest == null) return;
        _target = digest;
        _dirty = true;
        _annotationTimer.Stop();
        _annotationTimer.Start();
    }

    // ---------------- formatting ----------------

    private (RichTextBox editor, TextRange selection)? GetSelection()
    {
        var editor = Editor;
        if (editor == null) return null;
        if (editor.Selection.IsEmpty)
        {
            Vm?.Root.ShowToast("先在简报正文里选中文字，再使用标注工具", ToastKind.Info);
            return null;
        }
        return (editor, editor.Selection);
    }

    private void ApplyToSelection(DependencyProperty property, object? value)
    {
        if (GetSelection() is not { } target) return;
        target.selection.ApplyPropertyValue(property, value);
        target.editor.Focus();
    }

    private static SolidColorBrush BrushFromHex(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private void OnOpenFormatMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is not { } menu) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnApplyHighlight(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;
        var hex = item.Tag as string;
        ApplyToSelection(TextElement.BackgroundProperty,
            string.IsNullOrWhiteSpace(hex) ? Brushes.Transparent : BrushFromHex(hex));
    }

    private void OnApplyTextColor(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;
        var hex = item.Tag as string;
        ApplyToSelection(TextElement.ForegroundProperty,
            string.IsNullOrWhiteSpace(hex) ? FindResource("B.TextSecondary") as Brush : BrushFromHex(hex));
    }

    private void OnToggleBold(object sender, RoutedEventArgs e)
    {
        if (GetSelection() is not { } target) return;
        var current = target.selection.GetPropertyValue(TextElement.FontWeightProperty);
        var isBold = current is FontWeight weight && weight == FontWeights.Bold;
        target.selection.ApplyPropertyValue(TextElement.FontWeightProperty,
            isBold ? FontWeights.Normal : FontWeights.Bold);
        target.editor.Focus();
    }

    private void OnClearFormatting(object sender, RoutedEventArgs e)
    {
        if (GetSelection() is not { } target) return;
        target.selection.ClearAllProperties();
        target.editor.Focus();
    }

    private void OnRichTextKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OnToggleBold(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.H && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            ApplyToSelection(TextElement.BackgroundProperty, BrushFromHex("#FFE96E"));
            e.Handled = true;
        }
    }

    private void OnCopySelection(object sender, RoutedEventArgs e)
    {
        if (GetSelection() is not { } target) return;
        var text = target.selection.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text.Trim());
            Vm?.Root.ShowToast("已复制选中文字", ToastKind.Success);
        }
        catch (Exception ex)
        {
            Vm?.Root.ShowToast("复制失败：" + ex.Message, ToastKind.Error);
        }
        target.editor.Focus();
    }

    private void OnResetAnnotations(object sender, RoutedEventArgs e)
    {
        var digest = Vm?.Selected;
        if (digest == null) return;
        if (MainViewModel.Ask("清除本篇简报的全部标注与字号，恢复生成的原文？", "还原原文",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        digest.AnnotationXaml = "";
        digest.AnnotationFontSize = 0;
        _target = null;
        Vm?.State.MarkDirty("digests");
        LoadDocument();
        Vm?.Root.ShowToast("已恢复简报原文", ToastKind.Success);
    }

    // ---------------- font size ----------------

    private static bool TrySizeFromItem(object? item, out double size)
    {
        size = 0;
        var tag = (item as ComboBoxItem)?.Tag as string;
        return double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out size);
    }

    private void SyncFontSizeBox(double saved)
    {
        var box = FontSizeBox;
        if (box == null) return;
        var target = RichTextService.EffectiveFontSize(saved);
        _syncingFontSize = true;
        try
        {
            ComboBoxItem? best = null;
            var bestDelta = double.MaxValue;
            foreach (var item in box.Items.OfType<ComboBoxItem>())
            {
                if (!TrySizeFromItem(item, out var value)) continue;
                var delta = Math.Abs(value - target);
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    best = item;
                }
            }
            box.SelectedItem = best;
        }
        finally
        {
            _syncingFontSize = false;
        }
    }

    private void OnFontSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFontSize) return;
        if (sender is not ComboBox box || !TrySizeFromItem(box.SelectedItem, out var size)) return;
        var digest = Vm?.Selected;
        var editor = Editor;
        if (digest == null || editor == null) return;

        if (!editor.Selection.IsEmpty)
        {
            editor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, size);
            editor.Focus();
            return;
        }

        var doc = editor.Document;
        new TextRange(doc.ContentStart, doc.ContentEnd).ApplyPropertyValue(TextElement.FontSizeProperty, size);
        doc.FontSize = size;
        digest.AnnotationFontSize = size;
        _target = digest;
        _dirty = true;
        SaveAnnotation();
        Vm?.State.MarkDirty("digests");
        Vm?.Root.ShowToast("简报正文字号：" + size.ToString("0.#", CultureInfo.InvariantCulture), ToastKind.Success);
        editor.Focus();
    }

    // ---------------- header actions ----------------

    private void OnGenerate(object sender, RoutedEventArgs e) => Vm?.GenerateToday();

    private void OnRegenerate(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected == null) { Vm?.GenerateToday(); return; }
        if (DateTime.TryParse(Vm.Selected.Date, out var d)) Vm.Generate(d);
    }

    private void OnCopyMd(object sender, RoutedEventArgs e) => Vm?.CopyMarkdown();

    private void OnToggleStar(object sender, RoutedEventArgs e) => Vm?.ToggleStar();

    private void OnCopyPlain(object sender, RoutedEventArgs e) => Vm?.CopyToClipboardAsPlain();

    private void OnExport(object sender, RoutedEventArgs e) => Vm?.ExportMarkdown();

    private void OnDelete(object sender, RoutedEventArgs e) => Vm?.Delete();
}
