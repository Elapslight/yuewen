using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>
/// Portable JSON store. All state lives in one folder that can be copied to a
/// USB stick or another PC and continue working. Every write is atomic
/// (tmp → replace) and keeps a .bak of the previous version.
/// </summary>
public sealed class DataStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string Root { get; }
    public string ArticlesFile => Path.Combine(Root, "articles.json");
    public string MetaFile => Path.Combine(Root, "articles.meta.json");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string SourcesFile => Path.Combine(Root, "sources.json");
    public string KeywordsFile => Path.Combine(Root, "keywords.json");
    public string DigestsFile => Path.Combine(Root, "digests.json");
    public string RunLogFile => Path.Combine(Root, "runs.log");

    public DataStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Path.Combine(Root, "backup"));
    }

    public static DataStore OpenDefault()
    {
        // 1) explicit env override, 2) portable ./data next to the exe, 3) LocalAppData.
        var env = Environment.GetEnvironmentVariable("YUEWEI_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return new DataStore(env);

        var portable = Path.Combine(AppContext.BaseDirectory, "data");
        try
        {
            Directory.CreateDirectory(portable);
            var probe = Path.Combine(portable, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return new DataStore(portable);
        }
        catch
        {
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Yuewei", "data");
            return new DataStore(fallback);
        }
    }

    // ---------------- generic ----------------
    public T Load<T>(string path, Func<T> factory) where T : class
    {
        try
        {
            if (!File.Exists(path)) return factory();
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json)) return factory();
            return JsonSerializer.Deserialize<T>(json, JsonOpts) ?? factory();
        }
        catch (Exception ex)
        {
            Log.Warn($"读取 {Path.GetFileName(path)} 失败，已使用默认值：{ex.Message}");
            TryQuarantine(path);
            return factory();
        }
    }

    public void Save<T>(string path, T value) where T : class
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        var json = JsonSerializer.Serialize(value, JsonOpts);
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        if (File.Exists(path))
        {
            try
            {
                var bak = Path.Combine(Root, "backup", Path.GetFileName(path) + ".bak");
                File.Copy(path, bak, true);
            }
            catch { /* non fatal */ }
        }
        File.Move(tmp, path, true);
    }

    private void TryQuarantine(string path)
    {
        try
        {
            var bad = Path.Combine(Root, "backup", Path.GetFileName(path) + ".corrupt-" +
                DateTime.Now.ToString("yyyyMMddHHmmss"));
            File.Copy(path, bad, true);
        }
        catch { }
    }

    public void AppendRunLog(string line)
    {
        try { File.AppendAllText(RunLogFile, line + Environment.NewLine, Encoding.UTF8); }
        catch { }
    }
}

public static class Log
{
    public static readonly List<LogEntry> Entries = new();
    public static event Action<LogEntry>? Appended;
    private static readonly object Gate = new();

    public static void Info(string message) => Add("info", message);
    public static void Ok(string message) => Add("ok", message);
    public static void Warn(string message) => Add("warn", message);
    public static void Error(string message) => Add("error", message);

    private static void Add(string level, string message)
    {
        var e = new LogEntry { Level = level, Message = message };
        lock (Gate)
        {
            Entries.Add(e);
            if (Entries.Count > 400) Entries.RemoveRange(0, Entries.Count - 400);
        }
        Appended?.Invoke(e);
    }
}
