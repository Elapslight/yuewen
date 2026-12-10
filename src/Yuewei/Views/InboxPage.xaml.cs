using System.Windows;
using System.Windows.Controls;
using Yuewei.Controls;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class InboxPage : UserControl
{
    public InboxPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Hook();
        Loaded += (_, _) => Hook();
    }

    private InboxViewModel? Vm => DataContext as InboxViewModel;

    private void Hook()
    {
        if (Vm != null) Vm.DetailRefresh -= OnDetailRefresh;
        if (Vm != null) Vm.DetailRefresh += OnDetailRefresh;
    }

    private void OnDetailRefresh() { }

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
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => Vm.SetSourceFilter(chip)));
    }

    private void OnKeywordChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is FilterChip chip && Vm != null)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => Vm.SetKeywordFilter(chip)));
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
