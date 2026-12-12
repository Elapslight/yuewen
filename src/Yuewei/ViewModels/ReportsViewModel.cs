using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>每日简报: generated digests, rendered as Markdown, exportable.</summary>
public sealed class ReportsViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    public AppState State => _root.State;
    /// <summary>Shell view-model, used by the view for toasts.</summary>
    public MainViewModel Root => _root;

    public FastObservableCollection<DigestRecord> Digests { get; } = new();
    public FastObservableCollection<ArticleView> SourceItems { get; } = new();
    private bool _refreshing;

    private DigestRecord? _selected;
    private string _status = "";
    private DateTime? _date = DateTime.Today;

    public ReportsViewModel(MainViewModel root)
    {
        _root = root;
        Refresh();
    }

    public AppState App => State;

    public DateTime? Date
    {
        get => _date;
        set => Set(ref _date, value);
    }

    public DigestRecord? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            OnPropertyChanged(nameof(HasDigest));
            OnPropertyChanged(nameof(Markdown));
            OnPropertyChanged(nameof(DigestTitle));
            OnPropertyChanged(nameof(DigestMeta));
            LoadSourceItems();
        }
    }

    public bool HasDigest => Selected != null;
    public string Markdown => Selected?.Markdown ?? "";
    public string DigestTitle => Selected == null ? "还没有简报" : $"{Selected.Date} 每日简报";
    public string DigestMeta => Selected == null
        ? "点击右上角「生成今日简报」"
        : $"{Selected.ArticleCount} 条当天发布 · {Selected.Model} · {Selected.CreatedAt:HH:mm} 生成";

    // ---------------- favourites (v1.4.0) ----------------

    private bool _starredOnly;

    /// <summary>History list filter: only show favourited digests.</summary>
    public bool StarredOnly
    {
        get => _starredOnly;
        set
        {
            if (!Set(ref _starredOnly, value)) return;
            Refresh();
        }
    }

    public bool IsSelectedStarred => Selected?.IsStarred == true;

    public void ToggleStar()
    {
        if (Selected == null) return;
        Selected.IsStarred = !Selected.IsStarred;
        State.MarkDirty("digests");
        OnPropertyChanged(nameof(IsSelectedStarred));
        _root.ShowToast(Selected.IsStarred ? "已收藏这篇简报" : "已取消收藏", ToastKind.Success);
        if (StarredOnly && !Selected.IsStarred)
        {
            Refresh();
            return;
        }
        // refresh the list so the star badge re-renders without losing the selection
        var keep = Selected;
        Refresh();
        Selected = keep;
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public string TodayCountText => $"今日发布 {State.ArticlesPublishedOn(DateTime.Today).Count(a => a.AnalysisState == AnalysisState.Done)} 条已分析信息";

    public void Refresh()
    {
        Digests.ReplaceAll(State.Digests
            .Where(d => !StarredOnly || d.IsStarred)
            .OrderByDescending(d => d.Date));
        if (Selected == null || !Digests.Contains(Selected))
            Selected = Digests.FirstOrDefault();
        OnPropertyChanged(nameof(TodayCountText));
        OnPropertyChanged(nameof(IsSelectedStarred));
    }

    private void LoadSourceItems()
    {
        if (Selected == null) { SourceItems.ClearFast(); return; }
        if (!DateTime.TryParse(Selected.Date, out var day)) return;
        SourceItems.ReplaceAll(State.ArticlesPublishedOn(day)
            .Where(a => a.AnalysisState == AnalysisState.Done)
            .OrderByDescending(a => a.EffectiveTime)
            .Take(40)
            .Select(a => new ArticleView(a)));
    }

    public void GenerateToday() => Generate(Date ?? DateTime.Today);

    public async void Generate(DateTime day)
    {
        try
        {
            Status = "正在生成简报…";
            var rec = await _root.Runner.GenerateDigestAsync(day);
            if (rec != null)
            {
                Refresh();
                Selected = Digests.FirstOrDefault(d => d.Id == rec.Id);
                var local = rec.Model.Contains("本地汇总");
                Status = local ? "已生成（本地汇总）" : "简报已生成";
                _root.ShowToast(local ? "简报已生成（AI 未返回正文，已用本地汇总）" : "简报已生成",
                    local ? ToastKind.Warning : ToastKind.Success);
            }
            else
            {
                Status = string.IsNullOrWhiteSpace(_root.Runner.Progress.Message)
                    ? "没有可用于汇总的条目"
                    : _root.Runner.Progress.Message;
                _root.ShowToast("无法生成简报：" + Status, ToastKind.Warning, 6);
            }
        }
        catch (Exception ex)
        {
            Status = "生成失败：" + ex.Message;
            _root.ShowToast("生成失败：" + ex.Message, ToastKind.Error);
        }
    }

    public void CopyMarkdown()
    {
        if (Selected == null) return;
        try
        {
            Clipboard.SetText(Selected.Markdown);
            _root.ShowToast("已复制 Markdown", ToastKind.Success);
        }
        catch (Exception ex) { _root.ShowToast("复制失败：" + ex.Message, ToastKind.Error); }
    }

    public void ExportMarkdown()
    {
        if (Selected == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Markdown 文件|*.md|文本文件|*.txt",
            FileName = $"阅微简报-{Selected.Date}.md"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# {Selected.Date} 每日简报");
            sb.AppendLine();
            sb.AppendLine($"> 由 阅微 · Elapslight 生成于 {Selected.CreatedAt:yyyy-MM-dd HH:mm}，共 {Selected.ArticleCount} 条信息");
            sb.AppendLine();
            sb.AppendLine(Selected.Markdown);
            System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
            _root.ShowToast("已导出 " + System.IO.Path.GetFileName(dlg.FileName), ToastKind.Success);
        }
        catch (Exception ex) { _root.ShowToast("导出失败：" + ex.Message, ToastKind.Error); }
    }

    public void CopyToClipboardAsPlain()
    {
        if (Selected == null) return;
        try
        {
            Clipboard.SetText(MarkdownText.Plain(Selected.Markdown));
            _root.ShowToast("已复制纯文本", ToastKind.Success);
        }
        catch (Exception ex) { _root.ShowToast("复制失败：" + ex.Message, ToastKind.Error); }
    }

    public void Delete()
    {
        if (Selected == null) return;
        if (MessageBox.Show($"删除 {Selected.Date} 的简报？", "删除简报", MessageBoxButton.OKCancel,
                MessageBoxImage.Question) != MessageBoxResult.OK) return;
        State.RemoveDigest(Selected);
        Selected = null;
        Refresh();
    }
}
