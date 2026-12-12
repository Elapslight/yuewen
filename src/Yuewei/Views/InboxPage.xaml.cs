using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Yuewei.Controls;
using Yuewei.Models;
using Yuewei.Services;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class InboxPage : UserControl
{
    private readonly DispatcherTimer _annotationTimer;
    private Article? _annotationTarget;
    private bool _loadingDocument;
    private bool _syncingFontSize;
    private RichTextBox? _editor;
    private ComboBox? _fontSizeBox;

    public InboxPage()
    {
        InitializeComponent();

        // Formatting changes arrive as TextChanged bursts; persist on a short debounce and
        // flush synchronously when the selection moves away (never write to the wrong article).
        _annotationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _annotationTimer.Tick += (_, _) =>
        {
            _annotationTimer.Stop();
            SaveAnnotation();
        };

        DataContextChanged += (_, _) => Hook();
        Loaded += (_, _) =>
        {
            Hook();
            LoadAnnotation();
        };
        Unloaded += (_, _) =>
        {
            SaveAnnotation();
            if (Vm != null) Vm.DetailRefresh -= OnDetailRefresh;
        };
    }

    private InboxViewModel? Vm => DataContext as InboxViewModel;

    private void Hook()
    {
        if (Vm != null) Vm.DetailRefresh -= OnDetailRefresh;
        if (Vm != null) Vm.DetailRefresh += OnDetailRefresh;
    }

    private void OnDetailRefresh()
    {
        SaveAnnotation();
        LoadAnnotation();
    }

    // ---------------- Word-like annotation ----------------

    private RichTextBox? Editor
    {
        get
        {
            if (_editor is { IsLoaded: true }) return _editor;
            _editor = FindChild<RichTextBox>(this);
            return _editor;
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

    private static bool TrySizeFromItem(object? item, out double size)
    {
        size = 0;
        var tag = (item as ComboBoxItem)?.Tag as string;
        return double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out size);
    }

    // ---------------- font size ----------------

    private ComboBox? FontSizeBox
    {
        get
        {
            if (_fontSizeBox is { IsLoaded: true }) return _fontSizeBox;
            _fontSizeBox = FindChild<ComboBox>(this, c => (c.Tag as string) == "annotation-fontsize");
            return _fontSizeBox;
        }
    }

    /// <summary>Show the article's saved body size (or the default) in the toolbar picker.</summary>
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
        var article = Vm?.Selected?.Model;
        var editor = Editor;
        if (article == null || editor == null) return;

        // 有选区 → 只改选中文字；无选区 → 改全文正文基准字号（并让所有文字立即跟随）
        if (!editor.Selection.IsEmpty)
        {
            editor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, size);
            editor.Focus();
            return;
        }

        var doc = editor.Document;
        var all = new TextRange(doc.ContentStart, doc.ContentEnd);
        all.ApplyPropertyValue(TextElement.FontSizeProperty, size);
        doc.FontSize = size;
        article.AnnotationFontSize = size;
        _annotationTarget = article;
        SaveAnnotation();
        Vm?.State.MarkDirty("articles");
        Vm?.Root.ShowToast("全文正文字号：" + size.ToString("0.#", CultureInfo.InvariantCulture), ToastKind.Success);
        editor.Focus();
    }

    private void LoadAnnotation()
    {
        var editor = Editor;
        if (editor == null) return;
        var article = Vm?.Selected?.Model;
        _loadingDocument = true;
        try
        {
            if (article == null)
            {
                editor.Document = RichTextService.BuildDocument(null, null);
                editor.IsEnabled = false;
                SyncFontSizeBox(0);
                return;
            }
            editor.IsEnabled = true;
            var doc = RichTextService.BuildDocument(article.AnnotationXaml, article.Content, article.AnnotationFontSize);
            doc.SetResourceReference(TextElement.ForegroundProperty, "B.TextSecondary");
            editor.Document = doc;
            editor.CaretPosition = doc.ContentStart;
            SyncFontSizeBox(article.AnnotationFontSize);
        }
        finally
        {
            _loadingDocument = false;
        }
    }

    private void OnRichTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingDocument) return;
        var article = Vm?.Selected?.Model;
        if (article == null) return;
        _annotationTarget = article;
        _annotationTimer.Stop();
        _annotationTimer.Start();
    }

    /// <summary>Persist the current editor content to the article that was being edited.</summary>
    private void SaveAnnotation()
    {
        _annotationTimer.Stop();
        var article = _annotationTarget;
        _annotationTarget = null;
        if (article == null) return;
        var editor = Editor;
        if (editor == null) return;
        try
        {
            article.AnnotationXaml = RichTextService.ToXaml(editor.Document);
            Vm?.State.MarkDirty("articles");
        }
        catch { }
    }

    private (RichTextBox editor, TextRange selection)? GetSelection()
    {
        var editor = Editor;
        if (editor == null) return null;
        if (editor.Selection.IsEmpty)
        {
            Vm?.Root.ShowToast("先在正文里选中文字，再使用标注工具", ToastKind.Info);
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
        if (string.IsNullOrWhiteSpace(hex))
            ApplyToSelection(TextElement.BackgroundProperty, Brushes.Transparent);
        else
            ApplyToSelection(TextElement.BackgroundProperty, BrushFromHex(hex));
    }

    private void OnApplyTextColor(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;
        var hex = item.Tag as string;
        if (string.IsNullOrWhiteSpace(hex))
            ApplyToSelection(TextElement.ForegroundProperty, FindResource("B.TextSecondary") as Brush);
        else
            ApplyToSelection(TextElement.ForegroundProperty, BrushFromHex(hex));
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

    private void OnExtractSelection(object sender, RoutedEventArgs e)
    {
        var article = Vm?.Selected?.Model;
        if (article == null) return;
        if (GetSelection() is not { } target) return;
        var text = target.selection.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        article.Note = string.IsNullOrWhiteSpace(article.Note)
            ? text
            : article.Note.TrimEnd() + Environment.NewLine + text;
        Vm!.SaveNote(article, article.Note);
        Vm.Selected?.RefreshAll();
        try { Clipboard.SetText(text); } catch { }
        Vm.Root.ShowToast("已提取到摘录，并复制到剪贴板", ToastKind.Success);
        target.editor.Focus();
    }

    private void OnResetAnnotations(object sender, RoutedEventArgs e)
    {
        var article = Vm?.Selected?.Model;
        if (article == null) return;
        if (MainViewModel.Ask("清除这条信息的全部标注，恢复抓取到的原始正文？", "还原原文",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        article.AnnotationXaml = "";
        article.AnnotationFontSize = 0;
        _annotationTarget = null;
        Vm?.State.MarkDirty("articles");
        LoadAnnotation();
        Vm?.Root.ShowToast("已恢复原始正文", ToastKind.Success);
    }

    // ---------------- list / detail actions ----------------

    private void OnCardSelected(object sender, RoutedEventArgs e)
    {
        // ListBox.SelectedItem is bound TwoWay to the view-model, so setting the
        // selection here is enough; no control names are needed inside the split pane.
        if (sender is ArticleCard card && Vm != null && card.Article != null)
            Vm.Selected = card.Article;
    }

    private void OnSourceChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is FilterChip chip && Vm != null)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Vm.SetSourceFilter(chip)));
    }

    private void OnKeywordChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is FilterChip chip && Vm != null)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Vm.SetKeywordFilter(chip)));
    }

    private void OnMarkAllRead(object sender, RoutedEventArgs e) => Vm?.MarkAllRead();

    private void OnAnalyzeVisible(object sender, RoutedEventArgs e) => Vm?.AnalyzeVisible();

    private void OnOpenUrl(object sender, RoutedEventArgs e) { if (Vm?.Selected != null) Vm.OpenUrl(Vm.Selected); }

    private void OnStar(object sender, RoutedEventArgs e) { if (Vm?.Selected != null) Vm.ToggleStar(Vm.Selected); }

    private void OnDelete(object sender, RoutedEventArgs e) { if (Vm?.Selected != null) Vm.Delete(Vm.Selected); }

    private void OnCloseDetail(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        Vm.Selected = null;
    }

    private void OnAnalyzeOne(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected != null) Vm.AnalyzeOne(Vm.Selected);
    }

    private void OnCopyUrl(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected == null) return;
        try
        {
            Clipboard.SetText(Vm.Selected.Url);
            Vm.Root.ShowToast("链接已复制", ToastKind.Success);
        }
        catch { }
    }
}
