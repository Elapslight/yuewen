using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Yuewei;

/// <summary>
/// ObservableCollection that can be replaced in one shot with a single Reset notification.
/// WPF's "ItemsControl is inconsistent with its items source" is usually caused by clearing
/// and re-adding item-by-item while a control is generating containers; batching removes
/// that interleaving entirely.
/// </summary>
public sealed class FastObservableCollection<T> : ObservableCollection<T>
{
    private bool _suppress;

    public void ReplaceAll(IEnumerable<T> items)
    {
        var list = items as IList<T> ?? items.ToList();
        _suppress = true;
        try
        {
            Items.Clear();
            foreach (var item in list) Items.Add(item);
        }
        finally
        {
            _suppress = false;
        }
        RaiseReset();
    }

    public void AddRange(IEnumerable<T> items)
    {
        foreach (var item in items) Items.Add(item);
        RaiseReset();
    }

    public void ClearFast()
    {
        Items.Clear();
        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (_suppress) return;
        base.OnCollectionChanged(e);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (_suppress) return;
        base.OnPropertyChanged(e);
    }
}
