using System.Text.Json;

namespace BubbyBeam.Core.Settings;

/// <summary>What the marker says about the previous run.</summary>
public sealed record PreviousRun(bool EndedCleanly, bool WasStable, int QuickFailures)
{
    /// <summary>Crash-loop guard: the last <see cref="RunMarker.SafeStartAfter"/> runs all ended uncleanly soon after starting.</summary>
    public bool SafeStart => QuickFailures >= RunMarker.SafeStartAfter;
}

/// <summary>
/// Recovery from interrupted runs. A small file exists while BubbyBeam runs and is deleted on a clean exit. If it is still
/// there at the next start, the previous run crashed, was killed or lost power. When that happened
/// <see cref="SafeStartAfter"/> times in a row within <see cref="StableAfter"/> of starting (a crash loop — e.g. a setup
/// that crashes the projector code), the next start skips automatic projection so the user can fix things.
/// A single unclean exit (power cut, Task Manager) never blocks the projection.
/// </summary>
public sealed class RunMarker(string path)
{
    public const int SafeStartAfter = 2;
    public static readonly TimeSpan StableAfter = TimeSpan.FromSeconds(60);

    private sealed record State(DateTimeOffset StartedUtc, bool Stable, int QuickFailures);

    public string Path { get; } = path;

    /// <summary>Reads the previous run's marker and writes this run's.</summary>
    public PreviousRun Begin(DateTimeOffset nowUtc)
    {
        PreviousRun prev;
        State? old = Read();
        if (old == null) prev = new PreviousRun(!File.Exists(Path), true, 0);
        else
        {
            int quick = old.Stable ? 0 : old.QuickFailures + 1;
            prev = new PreviousRun(false, old.Stable, quick);
        }
        // A damaged marker counts as one unclean exit without a crash-loop history.
        Write(new State(nowUtc, false, prev.EndedCleanly ? 0 : prev.QuickFailures));
        return prev;
    }

    /// <summary>Called once the app has run for <see cref="StableAfter"/>: an exit after this is not a start-up crash.</summary>
    public void MarkStable(DateTimeOffset startedUtc) => Write(new State(startedUtc, true, 0));

    /// <summary>Clean exit.</summary>
    public void End()
    {
        try { File.Delete(Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private State? Read()
    {
        try
        {
            if (!File.Exists(Path)) return null;
            return JsonSerializer.Deserialize<State>(File.ReadAllText(Path));
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void Write(State s)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(s));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
