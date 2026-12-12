using System.Windows.Threading;
using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>
/// In-process daily scheduler. Deliberately not a Windows Service and not a
/// Task Scheduler entry by default: the app stays a portable folder. Catch-up
/// runs if the machine was asleep at the configured time.
/// </summary>
public sealed class SchedulerService : IDisposable
{
    private readonly AppState _state;
    private readonly RunCoordinator _run;
    private readonly DispatcherTimer _timer;
    private string _lastRunDate = "";

    public event Action<string>? OnNote;

    public SchedulerService(AppState state, RunCoordinator run)
    {
        _state = state;
        _run = run;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) => Tick();
        // Do NOT seed this with today's date: the "already ran today" check is shared by the
        // launch catch-up, so seeding today silently disabled both the morning catch-up and
        // the in-session tick (v1.1.1 bug: 关机错过 8 点后重开程序不补跑).
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    public void MarkRanToday() => _lastRunDate = DateTime.Today.ToString("yyyy-MM-dd");

    private async void Tick()
    {
        if (!_state.Settings.DailyEnabled) return;
        if (_run.Progress.Running) return;

        var now = DateTime.Now;
        if (!IsDue(now, _state.Settings.DailyTime, _state.Settings.LastRunDate, _lastRunDate, out _, out var hh, out var mm))
            return;

        var today = now.ToString("yyyy-MM-dd");
        if (AlreadyRanToday(today)) return; // runs.log fallback for data folders created by older builds
        _lastRunDate = today;
        OnNote?.Invoke($"定时任务开始（每日 {hh:00}:{mm:00}）");
        Log.Info($"定时任务触发：每日 {_state.Settings.DailyTime}");
        await _run.RunAsync(crawl: true, analyze: _state.Settings.AutoAnalyzeNew, digest: false).ConfigureAwait(true);
    }

    /// <summary>Launch catch-up: if today's slot already passed and we have not run,
    /// run once shortly after startup. A run that *started* today counts as done even if
    /// it was interrupted, so restarting the app never re-crawls the same day.</summary>
    public async Task CatchUpOnStartupAsync()
    {
        if (!_state.Settings.DailyEnabled) return;
        var now = DateTime.Now;
        if (!IsDue(now, _state.Settings.DailyTime, _state.Settings.LastRunDate, _lastRunDate, out _, out _, out _))
            return;

        var today = now.ToString("yyyy-MM-dd");
        if (AlreadyRanToday(today)) return; // runs.log fallback for data folders created by older builds
        _lastRunDate = today;
        OnNote?.Invoke("检测到今日定时任务尚未执行，正在补跑…");
        Log.Info("启动补跑：今日定时任务尚未执行（上次 " +
                 (string.IsNullOrWhiteSpace(_state.Settings.LastRunDate) ? "从未运行" : _state.Settings.LastRunDate) + "）");
        await Task.Delay(TimeSpan.FromSeconds(6)).ConfigureAwait(true);
        await _run.RunAsync(crawl: true, analyze: _state.Settings.AutoAnalyzeNew, digest: false).ConfigureAwait(true);
    }

    /// <summary>
    /// Pure decision logic shared by the 20 s tick and the launch catch-up, and covered by
    /// <c>--selftest</c>: returns true only when the configured daily slot has passed today
    /// and no attempt has been recorded for today yet.
    /// </summary>
    public static bool IsDue(DateTime now, string? dailyTime, string? lastRunDate, string? sessionRunDate,
        out DateTime due, out int hh, out int mm)
    {
        if (!TryParseTime(dailyTime, out hh, out mm)) { hh = 8; mm = 0; }
        due = now.Date.AddHours(hh).AddMinutes(mm);
        if (now < due) return false;
        var today = now.ToString("yyyy-MM-dd");
        if (string.Equals(lastRunDate, today, StringComparison.Ordinal)) return false;
        if (string.Equals(sessionRunDate, today, StringComparison.Ordinal)) return false;
        return true;
    }

    private bool AlreadyRanToday(string today)
    {
        if (string.Equals(_state.Settings.LastRunDate, today, StringComparison.Ordinal)) return true;
        if (_lastRunDate == today) return true;
        var lastLog = ReadLastRunDate();
        if (lastLog?.Date == DateTime.Today)
        {
            _state.Settings.LastRunDate = today;
            _state.MarkDirty("settings");
            return true;
        }
        return false;
    }

    private DateTime? ReadLastRunDate()
    {
        try
        {
            if (!System.IO.File.Exists(_state.Store.RunLogFile)) return null;
            var lines = System.IO.File.ReadAllLines(_state.Store.RunLogFile);
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var parts = lines[i].Split('\t');
                if (parts.Length < 2) continue;
                // any started or finished run of that day proves the slot was handled
                if (parts[1] is "OK" or "START" or "CANCELLED" or "FAIL")
                {
                    if (DateTime.TryParse(parts[0], out var dt)) return dt;
                }
            }
        }
        catch { }
        return null;
    }

    public static bool TryParseTime(string? s, out int hh, out int mm)
    {
        hh = 8; mm = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var parts = s.Trim().Split(':');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m)
            && h is >= 0 and <= 23 && m is >= 0 and <= 59)
        {
            hh = h; mm = m;
            return true;
        }
        return false;
    }

    public void Dispose() => _timer.Stop();
}

/// <summary>Theme switching: swaps the semantic brush dictionary in place.</summary>
public static class ThemeService
{
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the theme dictionary is swapped, so views can re-render content that
    /// was baked (e.g. the FlowDocument of a digest).</summary>
    public static event Action? ThemeChanged;

    public static void Apply(string theme)
    {
        var useDark = theme switch
        {
            "dark" => true,
            "light" => false,
            _ => IsSystemDark()
        };
        ApplyDark(useDark);
    }

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var v = key?.GetValue("AppsUseLightTheme");
            return v is int i && i == 0;
        }
        catch { return false; }
    }

    public static void ApplyDark(bool dark)
    {
        IsDark = dark;
        var app = System.Windows.Application.Current;
        if (app == null) return;
        var dicts = app.Resources.MergedDictionaries;

        // Tokens.xaml carries typography + metrics and must stay loaded; the dark
        // dictionary only overrides colours and is inserted right after it.
        var tokensIndex = -1;
        var darkIndex = -1;
        for (var i = 0; i < dicts.Count; i++)
        {
            var src = dicts[i].Source?.OriginalString ?? "";
            if (src.EndsWith("Themes/Tokens.xaml", StringComparison.OrdinalIgnoreCase)) tokensIndex = i;
            if (src.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)) darkIndex = i;
        }

        if (dark)
        {
            if (darkIndex >= 0) return; // already applied
            var dict = new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Themes/Dark.xaml")
            };
            dicts.Insert(Math.Max(0, tokensIndex) + 1, dict);
        }
        else if (darkIndex >= 0)
        {
            dicts.RemoveAt(darkIndex);
        }
        ThemeChanged?.Invoke();
    }
}
