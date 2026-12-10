using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Yuewei.Controls;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class AnalysisPage : UserControl
{
    public AnalysisPage() => InitializeComponent();

    private AnalysisViewModel? Vm => DataContext as AnalysisViewModel;

    /// <summary>Switching tabs rebuilds the card list; do it after the current input/layout
    /// pass so the ItemsControl is never mutated while generating containers.</summary>
    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || tb.DataContext is not TabOption tab || Vm == null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Vm.SelectTab(tab)));
    }

    private void OnDepthChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && int.TryParse(tag, out var idx) && Vm != null)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Vm.DepthIndex = idx));
    }

    private void OnAnalyzeAll(object sender, RoutedEventArgs e)
    {
        if (Vm != null) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Vm.AnalyzeAll));
    }

    private void OnResetSkipped(object sender, RoutedEventArgs e)
    {
        if (Vm != null) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Vm.ResetSkipped));
    }

    private void OnCardSelected(object sender, RoutedEventArgs e)
    {
        if (sender is ArticleCard card && Vm?.Root != null && card.Article != null)
            Vm.Root.NavigateToArticle(card.Article.Model);
    }
}
