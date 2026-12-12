using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Yuewei.Services;
using Yuewei.Views;

namespace Yuewei;

public partial class App : Application
{
    private static MainWindow? _window;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool AllocConsole();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EncodingSetup.Init();
        InstallCrashHandlers();
        try
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "startup.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " args=" + string.Join(" | ", e.Args) + Environment.NewLine,
                Encoding.UTF8);
        }
        catch { }

        var args = e.Args.Select(a => a.ToLowerInvariant()).ToList();
        if (args.Contains("--selftest"))
        {
            AttachConsole(-1);
            bool ok;
            string report;
            try
            {
                ok = SelfTest.RunAll(out report);
            }
            catch (Exception ex)
            {
                ok = false;
                report = "自检异常：" + ex;
            }
            TryWriteReport(report);
            Environment.ExitCode = ok ? 0 : 2;
            Shutdown(ok ? 0 : 2);
            return;
        }

        if (args.Contains("--dump"))
        {
            try { HtmlDebug.Dump(e.Args); }
            catch (Exception ex) { TryWriteReport("dump error: " + ex); }
            Shutdown(0);
            return;
        }

        if (args.Contains("--aitest"))
        {
            AttachConsole(-1);
            var code = AiTest.Run(e.Args);
            Environment.ExitCode = code;
            Shutdown(code);
            return;
        }

        // single instance: bring the existing window forward instead of opening a second copy.
        // Dev/debug modes (--capture) deliberately bypass it so UI captures work even while a
        // normal instance is open.
        var allowMulti = args.Contains("--allow-multi") || args.Contains("--capture") ||
                         args.Contains("--analyze-smoke") || args.Contains("--layout-smoke") ||
                         args.Contains("--thread-smoke") || args.Contains("--feature-smoke");
        if (!allowMulti && !SingleInstance.Acquire())
        {
            SingleInstance.ActivateExisting();
            Shutdown(0);
            return;
        }

        AppState.Instance.Load();
        AiDiagnostics.LogPath = Path.Combine(AppState.Instance.Store.Root, "ai.log");
        ThemeService.Apply(AppState.Instance.Settings.Theme);

        if (args.Contains("--capture") || args.Contains("--analyze-smoke") ||
            args.Contains("--layout-smoke") || args.Contains("--thread-smoke") ||
            args.Contains("--feature-smoke"))
            CaptureService.SeedDemoData();

        _window = new MainWindow();
        MainWindow = _window;

        // Restore the modular layout before the window is shown (no flicker):
        // last module + focus mode. Dev modes start from a known state instead.
        var devLayout = args.Contains("--capture") || args.Contains("--analyze-smoke") ||
                        args.Contains("--layout-smoke") || args.Contains("--thread-smoke") ||
                        args.Contains("--feature-smoke");
        if (devLayout) _window.Vm.ResetLayout();
        else _window.Vm.RestoreLayout();

        _window.Show();

        if (args.Contains("--capture"))
        {
            Dispatcher.BeginInvoke(new Action(async () => await CaptureService.RunAsync(_window)));
        }
        else if (args.Contains("--analyze-smoke"))
        {
            Dispatcher.BeginInvoke(new Action(async () => await AnalyzeSmoke.RunAsync(_window!)));
        }
        else if (args.Contains("--layout-smoke"))
        {
            Dispatcher.BeginInvoke(new Action(async () => await LayoutSmoke.RunAsync(_window!)));
        }
        else if (args.Contains("--thread-smoke"))
        {
            Dispatcher.BeginInvoke(new Action(async () => await ThreadSmoke.RunAsync(_window!)));
        }
        else if (args.Contains("--feature-smoke"))
        {
            Dispatcher.BeginInvoke(new Action(async () => await FeatureSmoke.RunAsync(_window!)));
        }
    }

    private static void TryWriteReport(string report)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(report);
            Console.Out.Flush();
        }
        catch { }
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "selftest-report.txt");
            File.WriteAllText(path, report, Encoding.UTF8);
        }
        catch { }
    }

    // ---------------- crash safety ----------------

    private static readonly HashSet<string> ShownCrashMessages = new(StringComparer.Ordinal);

    /// <summary>Never let a background hiccup close the app silently: log it and, for
    /// UI-thread errors, tell the user what actually went wrong (inner exception) and
    /// keep the window alive. Repeated identical errors only show one dialog per session.</summary>
    private void InstallCrashHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            var ex = args.Exception;
            WriteCrash("UI", ex);
            var inner = ex;
            while (inner.InnerException != null) inner = inner.InnerException;
            var key = inner.Message ?? ex.Message;
            if (ShownCrashMessages.Add(key) && ShownCrashMessages.Count <= 6)
            {
                try
                {
                    var detail = inner == ex ? "" : "原因：" + inner.Message + "\n\n";
                    MessageBox.Show(
                        "这一步没有完成，程序已拦截异常并继续运行，其他功能不受影响。\n\n" +
                        detail +
                        "完整堆栈已写入 data\\crash.log；若反复出现，请把该文件发给我。",
                        "阅微 · 操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch { }
            }
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrash("AppDomain", args.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrash("Task", args.Exception);
            args.SetObserved();
        };
    }

    private static void WriteCrash(string source, Exception? ex)
    {
        if (ex == null) return;
        try
        {
            var dir = AppState.HasLoaded ? AppState.Instance.Store.Root : AppContext.BaseDirectory;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}\n{ex}\n\n", Encoding.UTF8);
        }
        catch { }
        try { Log.Error("异常：" + ex.Message); } catch { }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows shutdown / log-off: let the tray window really close so the app can save
        // and exit, instead of being kept alive by the close-to-tray behaviour.
        try { if (_window is MainWindow mw) mw.AllowExit(); } catch { }
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { (_window as MainWindow)?.DisposeTray(); } catch { }
        try { AppState.Instance.SaveAllNow(); } catch { }
        SingleInstance.Release();
        base.OnExit(e);
    }
}

/// <summary>Prevents two copies fighting over the same data folder.</summary>
public static class SingleInstance
{
    private static Mutex? _mutex;
    private const string Name = @"Local\Yuewei.SingleInstance.v1";

    public static bool Acquire()
    {
        try
        {
            _mutex = new Mutex(true, Name, out var createdNew);
            return createdNew;
        }
        catch
        {
            return true;
        }
    }

    public static void ActivateExisting()
    {
        // The first instance may be hidden in the tray, where Process.MainWindowHandle is 0.
        // Find the window by its (fixed) title and post the private "show yourself" message.
        try
        {
            var hwnd = FindWindow(null, MainWindowTitle);
            if (hwnd != IntPtr.Zero)
            {
                PostMessage(hwnd, Views.MainWindow.ActivateMessage, IntPtr.Zero, IntPtr.Zero);
                return;
            }
        }
        catch { }

        var other = System.Diagnostics.Process.GetProcessesByName(
            System.Diagnostics.Process.GetCurrentProcess().ProcessName);
        foreach (var p in other)
        {
            if (p.Id == Environment.ProcessId) continue;
            try
            {
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                    SetForegroundWindow(p.MainWindowHandle);
                    break;
                }
            }
            catch { }
        }
    }

    private const string MainWindowTitle = "阅微 · 信息聚合工作台";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static void Release()
    {
        try
        {
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
            _mutex = null;
        }
        catch { }
    }
}
