using System.IO;
using System.Collections.Concurrent;
using System.Globalization;

namespace BubbyBeam.App.Services;

/// <summary>Small synchronous file logger. Rolls at 1 MB, keeps one previous file. Thread-safe.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly ConcurrentQueue<string> Recent = new();
    private const long MaxBytes = 1024 * 1024;
    private static string? _path;

    public static string? FilePath => _path;

    public static void Init(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "bubbybeam.log");
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex == null ? msg : $"{msg}\n{ex}");

    /// <summary>Last ~200 lines, for the Diagnostics screen.</summary>
    public static IReadOnlyList<string> Tail() => Recent.ToArray();

    private static void Write(string level, string msg)
    {
        string line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{level}] {msg}";
        Recent.Enqueue(line);
        while (Recent.Count > 200) Recent.TryDequeue(out _);
        if (_path == null) return;
        lock (Gate)
        {
            try
            {
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > MaxBytes)
                    File.Move(_path, _path + ".1", overwrite: true);
                File.AppendAllText(_path, line + Environment.NewLine);
            }
            catch (IOException) { /* logging must never crash the app */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
