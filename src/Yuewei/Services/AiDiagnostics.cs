using System.Text;

namespace Yuewei.Services;

/// <summary>Rolling log for AI requests (endpoint / status / latency / masked key length).
/// Kept separate from runs.log so "接口不可用" can be diagnosed without a debugger.</summary>
public static class AiDiagnostics
{
    public static string? LogPath { get; set; }
    private static readonly object Gate = new();
    private const long MaxBytes = 512 * 1024;

    public static void Write(string line)
    {
        var path = LogPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            lock (Gate)
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes) fi.Delete(); // simple rotation
                File.AppendAllText(path,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { /* diagnostics must never break a request */ }
    }

    /// <summary>Masked key that still reveals its length.</summary>
    public static string MaskKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "(空)";
        return key.Length <= 8
            ? new string('*', key.Length)
            : key[..3] + new string('*', Math.Max(1, key.Length - 6)) + key[^3..];
    }
}
