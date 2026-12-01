using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using BubbyBeam.App.Services;
using Vortice.D3DCompiler;

namespace BubbyBeam.App.Rendering;

/// <summary>
/// Compiled shader bytecode, kept in memory for the process and on disk (data folder\cache\shaders) between runs.
/// Compiling the studio shaders took up to 6.5 s on the target PC (measured, M6); a cached copy loads in &lt; 1 ms.
/// The key is a hash of the source, entry point, profile, flags and compiler version, so an update never uses stale code.
/// </summary>
internal static class ShaderCache
{
    private const ShaderFlags Flags = ShaderFlags.OptimizationLevel3;
    private static readonly ConcurrentDictionary<string, byte[]> Memory = new();
    private static readonly ConcurrentDictionary<string, Task<byte[]>> Pending = new();
    private static readonly string CompilerVersion = typeof(Compiler).Assembly.GetName().Version?.ToString() ?? "?";

    public static string Folder => FolderOverride ?? Path.Combine(AppPaths.Root, "cache", "shaders");

    /// <summary>Tests only: another cache folder.</summary>
    internal static string? FolderOverride;

    /// <summary>Tests only: forget everything held in memory (the disk cache stays).</summary>
    internal static void ClearMemory() => Memory.Clear();

    /// <summary>Shaders compiled (not loaded from a cache) by this process — for tests and diagnostics.</summary>
    public static int CompileCount;
    public static int DiskHits;

    private static string Key(string source, string entry, string profile) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{CompilerVersion}|{Flags}|{profile}|{entry}|{source}")))[..32];

    /// <summary>Bytecode if it is already compiled (memory or disk); otherwise null — use <see cref="CompileAsync"/>.</summary>
    public static byte[]? TryGet(string source, string entry, string profile)
    {
        var key = Key(source, entry, profile);
        if (Memory.TryGetValue(key, out var b)) return b;
        b = LoadDisk(key);
        if (b != null) { Memory[key] = b; Interlocked.Increment(ref DiskHits); }
        return b;
    }

    /// <summary>Bytecode, compiling on this thread if needed (only for small shaders).</summary>
    public static byte[] Get(string source, string entry, string profile) =>
        TryGet(source, entry, profile) ?? CompileAsync(source, entry, profile).GetAwaiter().GetResult();

    /// <summary>Compiles on the thread pool (once per key, however many callers ask).</summary>
    public static Task<byte[]> CompileAsync(string source, string entry, string profile)
    {
        var key = Key(source, entry, profile);
        if (Memory.TryGetValue(key, out var done)) return Task.FromResult(done);
        return Pending.GetOrAdd(key, k => Task.Run(() =>
        {
            try
            {
                var b = LoadDisk(k);
                if (b == null)
                {
                    b = Compiler.Compile(source, entry, "bubbybeam.hlsl", profile, Flags, EffectFlags.None).ToArray();
                    Interlocked.Increment(ref CompileCount);
                    SaveDisk(k, b);
                }
                Memory[k] = b;
                return b;
            }
            finally { Pending.TryRemove(k, out _); }
        }));
    }

    /// <summary>Forgets a cached entry (e.g. the driver rejected it) so the next request compiles fresh.</summary>
    public static void Invalidate(string source, string entry, string profile)
    {
        var key = Key(source, entry, profile);
        Memory.TryRemove(key, out _);
        try { File.Delete(Path.Combine(Folder, key + ".cso")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static byte[]? LoadDisk(string key)
    {
        try
        {
            var path = Path.Combine(Folder, key + ".cso");
            if (!File.Exists(path)) return null;
            var b = File.ReadAllBytes(path);
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }   // mark as recently used
            // Every compiled shader starts with "DXBC"; anything else is a damaged file.
            if (b.Length < 32 || b[0] != 'D' || b[1] != 'X' || b[2] != 'B' || b[3] != 'C') { File.Delete(path); return null; }
            return b;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Deletes cached shaders that were not used for <paramref name="days"/> days — left over from older versions after an
    /// update (each version's shaders have new names). Returns how many files were removed.
    /// </summary>
    public static int Prune(int days = 30)
    {
        int n = 0;
        try
        {
            if (!Directory.Exists(Folder)) return 0;
            var cutoff = DateTime.UtcNow.AddDays(-days);
            foreach (var f in Directory.EnumerateFiles(Folder))
            {
                if (File.GetLastWriteTimeUtc(f) >= cutoff && !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(f); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        if (n > 0) Log.Info($"Shader cache: removed {n} unused file(s).");
        return n;
    }

    private static void SaveDisk(string key, byte[] b)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, key + ".cso");
            var tmp = path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllBytes(tmp, b);
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException ex) { Log.Warn($"Shader cache not written: {ex.Message}"); }
        catch (UnauthorizedAccessException ex) { Log.Warn($"Shader cache not written: {ex.Message}"); }
    }
}
