using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Yuewei.ViewModels;

namespace Yuewei.Controls;

/// <summary>The one card used everywhere: title, source, relevance, summary, key points, actions.</summary>
public partial class ArticleCard : UserControl
{
    public ArticleCard()
    {
        InitializeComponent();
        Loaded += (_, _) => Sync();
    }

    public static readonly DependencyProperty ArticleProperty =
        DependencyProperty.Register(nameof(Article), typeof(ArticleView), typeof(ArticleCard),
            new PropertyMetadata(null, OnArticleChanged));

    public ArticleView? Article
    {
        get => (ArticleView?)GetValue(ArticleProperty);
        set => SetValue(ArticleProperty, value);
    }

    public static readonly DependencyProperty RootModelProperty =
        DependencyProperty.Register(nameof(RootModel), typeof(MainViewModel), typeof(ArticleCard),
            new PropertyMetadata(null));

    public MainViewModel? RootModel
    {
        get => (MainViewModel?)GetValue(RootModelProperty);
        set => SetValue(RootModelProperty, value);
    }

    /// <summary>Raised when the card body is clicked.</summary>
    public event RoutedEventHandler? ArticleSelected;

    private static void OnArticleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ArticleCard card) card.Sync();
    }

    private void Sync()
    {
        var a = Article;
        if (a == null) return;
        StarIcon.Visibility = a.IsStarred ? Visibility.Visible : Visibility.Collapsed;
        StarBtn.Content = a.IsStarred ? "\uE735" : "\uE734";
        StarBtn.Foreground = a.IsStarred
            ? (Brush)FindResource("B.Warning")
            : (Brush)FindResource("B.TextMuted");
        AnalyzeBtn.IsEnabled = a.IsPending;
        DeleteBtn.IsEnabled = !a.IsManual;
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        // don't steal clicks aimed at the action buttons
        if (e.OriginalSource is DependencyObject src && IsInsideButton(src)) return;
        ArticleSelected?.Invoke(this, new RoutedEventArgs());
    }

    private static bool IsInsideButton(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is Button) return true;
            d = d is Visual v ? VisualTreeHelper.GetParent(v) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void OnStar(object sender, RoutedEventArgs e)
    {
        if (Article == null) return;
        Article.Model.IsStarred = !Article.Model.IsStarred;
        AfterMutation();
    }

    private void OnAnalyze(object sender, RoutedEventArgs e)
    {
        if (Article == null || RootModel == null) return;
        if (!RootModel.EnsureAiConfigured("分析这条信息")) return;
        Article.Model.AnalysisState = Models.AnalysisState.Pending;
        RootModel.Queue.Enqueue(new[] { Article.Model });
        RootModel.ShowToast("已加入分析队列", ToastKind.Info);
        RootModel.Inbox.Refresh();
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Article == null || RootModel == null) return;
        RootModel.Inbox.OpenUrl(Article);
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Article == null || RootModel == null) return;
        RootModel.Inbox.Delete(Article);
    }

    private void AfterMutation()
    {
        if (Article == null) return;
        RootModel?.State.MarkDirty("articles");
        Article.RefreshAll();
        Sync();
    }

    private void OnCardEnter(object sender, MouseEventArgs e)
    {
        if (Article == null) return;
        CardBorder.BorderBrush = (Brush)FindResource("B.BorderStrong");
    }

    private void OnCardLeave(object sender, MouseEventArgs e)
    {
        CardBorder.ClearValue(Border.BorderBrushProperty);
    }
}
