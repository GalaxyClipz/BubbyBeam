using System.IO;
using System.Windows.Threading;
using BubbyBeam.App.Native;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Editing;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App.Projection;

/// <summary>
/// Owns the projection state: settings, active profile, target display, overlay window, undo history.
/// UI-thread only. The editor window is a view of this; closing the editor does not stop projection.
/// </summary>
public sealed partial class ProjectionController : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly SettingsStore _settingsStore;
    private readonly DispatcherTimer _autosave;
    private readonly UndoStack<Profile> _undo = new(200);
    private readonly Win32.WinEventProc _foregroundProc; // kept alive: the native hook holds a pointer to it
    private IntPtr _foregroundHook;
    private OverlayWindow? _overlay;
    private SurfaceRenderWindow? _surfaceWindow;
    private bool _overlayUpdatePending;
    private bool _surfaceUpdatePending;
    private readonly string _mediaFolder;
    private bool _disposed;
    private Guid? _highlight;

    public ProjectionController(Dispatcher dispatcher, DisplayService displays, ProfileStore profiles, SettingsStore settingsStore, string? mediaFolder = null)
    {
        _dispatcher = dispatcher;
        _mediaFolder = mediaFolder ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profiles.Directory))!, "media");
        Displays = displays;
        Profiles = profiles;
        _settingsStore = settingsStore;
        Settings = settingsStore.Load();
        _autosave = new DispatcherTimer(TimeSpan.FromMilliseconds(800), DispatcherPriority.Background, (_, _) => FlushSave(), dispatcher);
        _autosave.Stop();
        _foregroundProc = OnForegroundChanged;
        _undo.Changed += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        Displays.DisplaysChanged += OnDisplaysChanged;
        Profile = LoadInitialProfile();
        ResolveTargetDisplay();
    }

    public DisplayService Displays { get; }
    public ProfileStore Profiles { get; }
    public AppSettings Settings { get; private set; }
    public Profile Profile { get; private set; }
    public DisplayInfo? TargetDisplay { get; private set; }
    public bool IsProjecting { get; private set; }
    public bool IsBypassed { get; private set; }
    public string? Warning { get; private set; }
    public bool GeometryWarning { get; private set; }
    public bool HasUnsavedChanges { get; private set; }
    public bool CanUndo => _undo.CanUndo;
    public bool CanRedo => _undo.CanRedo;
    public OverlayWindow? Overlay => _overlay;
    /// <summary>GPU window for content surfaces; exists only while projecting with visible surfaces.</summary>
    public SurfaceRenderWindow? SurfaceWindow => _surfaceWindow;
    public string MediaFolder => _mediaFolder;
    /// <summary>Tests only: the app never captures its own windows.</summary>
    internal bool AllowOwnProcessCaptureForTests { get; set; }
    /// <summary>Set if the user wants the overlay running; stays true while the projector is unplugged.</summary>
    public bool ProjectionRequested { get; private set; }

    /// <summary>Anything changed (state, selection-independent). UI refreshes on this.</summary>
    public event EventHandler? StateChanged;
    /// <summary>Masks/profile content changed (editor redraws on this).</summary>
    public event EventHandler? ProfileChanged;

    // ------------------------------------------------------------------ profiles

    private Profile LoadInitialProfile()
    {
        var name = Settings.ActiveProfile;
        if (!string.IsNullOrWhiteSpace(name) && Profiles.Exists(name))
        {
            try { return Profiles.Load(name); }
            catch (Exception ex)
            {
                Log.Error($"Could not load profile {name}", ex);
                Warning = $"Profile \"{name}\" could not be opened ({ex.Message}). A new setup was started; the old file was left untouched.";
            }
        }
        var names = Profiles.ListNames();
        if (names.Count > 0 && Warning == null)
        {
            try { return Profiles.Load(names[0]); } catch (Exception ex) { Log.Error("Fallback profile load failed", ex); }
        }
        return new Profile { Name = UniqueName("My Setup") };
    }

    public string UniqueName(string baseName)
    {
        string name = baseName;
        for (int i = 2; Profiles.Exists(name); i++) name = $"{baseName} {i}";
        return name;
    }

    public void LoadProfile(string name)
    {
        FinishHanging();
        FlushSave();
        Profile = Profiles.Load(name);
        _undo.Clear();
        Settings = Settings with { ActiveProfile = Profile.Name };
        _settingsStore.Save(Settings);
        Warning = null;
        ResolveTargetDisplay();
        PushAll();
        RaiseAll();
    }

    public void NewProfile(string name)
    {
        FlushSave();
        Profile = new Profile { Name = UniqueName(string.IsNullOrWhiteSpace(name) ? "My Setup" : name.Trim()), Display = TargetDisplay?.ToRef() };
        _undo.Clear();
        SaveNow();
        PushAll();
        RaiseAll();
    }

    public void RenameProfile(string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName == Profile.Name) return;
        if (Profiles.Exists(newName)) throw new InvalidOperationException($"A setup called \"{newName}\" already exists.");
        string old = Profile.Name;
        Profile = Profile with { Name = newName };
        SaveNow();
        Profiles.Delete(old);
        RaiseAll();
    }

    public void DuplicateProfile()
    {
        FlushSave();
        Profile = Profile with { Name = UniqueName(Profile.Name + " copy") };
        _undo.Clear();
        SaveNow();
        RaiseAll();
    }

    public void DeleteProfile(string name)
    {
        Profiles.Delete(name);
        if (name == Profile.Name)
        {
            var remaining = Profiles.ListNames();
            Profile = remaining.Count > 0 ? Profiles.Load(remaining[0]) : new Profile { Name = UniqueName("My Setup"), Display = TargetDisplay?.ToRef() };
            _undo.Clear();
            SaveNow();
            PushAll();
        }
        RaiseAll();
    }

    public void SaveNow()
    {
        _autosave.Stop();
        try
        {
            Profiles.Save(Straight(Profile));          // a swinging picture is saved straight
            HasUnsavedChanges = false;
            if (Settings.ActiveProfile != Profile.Name)
            {
                Settings = Settings with { ActiveProfile = Profile.Name };
                _settingsStore.Save(Settings);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Saving profile failed", ex);
            Warning = $"Could not save: {ex.Message}";
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FlushSave()
    {
        if (HasUnsavedChanges) SaveNow();
    }

    // ------------------------------------------------------------------ masks

    /// <summary>Live update while dragging: overlay follows, nothing recorded.</summary>
    public void PreviewMasks(IReadOnlyList<Mask> masks)
    {
        Profile = Profile with { Masks = masks };
        ScheduleOverlayUpdate();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Commit an edit. <paramref name="before"/> is the state to undo back to.</summary>
    public void CommitMasks(Profile before, IReadOnlyList<Mask> masks, IReadOnlyList<MaskGroup>? groups = null)
    {
        PushUndo(before);
        Profile = Profile with { Masks = masks, Groups = groups ?? Profile.Groups };
        MarkDirty();
        PushToOverlay();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateMasks(Func<IReadOnlyList<Mask>, IReadOnlyList<Mask>> change) => CommitMasks(Profile, change(Profile.Masks));

    /// <summary>Saves a confirmed calibration and adds the chosen suggestions as cut-outs (one undo step).</summary>
    public void ApplyCalibration(BubbyBeam.Core.Calibration.CalibrationData data, IReadOnlyList<Mask> newMasks)
    {
        PushUndo(Profile);
        Profile = Profile with { Masks = Profile.Masks.Concat(newMasks).ToArray(), Calibration = data };
        MarkDirty();
        PushToOverlay();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
        SaveNow();
    }

    public void UpdateGroups(IReadOnlyList<MaskGroup> groups, IReadOnlyList<Mask>? masks = null) =>
        CommitMasks(Profile, masks ?? Profile.Masks, groups);

    public void Undo()
    {
        FinishHanging();
        var prev = _undo.Undo(Profile);
        if (prev == null) return;
        Profile = Restore(prev);
        MarkDirty();
        PushAll();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What undo/redo brings back: everything the user edits (not the name, projector or mode).</summary>
    private Profile Restore(Profile p) => Profile with
    {
        Masks = p.Masks, Groups = p.Groups, Surfaces = p.Surfaces, Sources = p.Sources,
        Wall = p.Wall, Layers = p.Layers, Calibration = p.Calibration,
    };

    public void Redo()
    {
        FinishHanging();
        var next = _undo.Redo(Profile);
        if (next == null) return;
        Profile = Restore(next);
        MarkDirty();
        PushAll();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ content surfaces

    /// <summary>Display size used for pixel-space math (falls back to the saved projector size).</summary>
    public (double W, double H) DisplaySize =>
        TargetDisplay is { } d ? (d.Width, d.Height) : Profile.Display is { Width: > 0 } r ? (r.Width, r.Height) : (1920, 1080);

    /// <summary>Live update while dragging a surface: GPU output follows, nothing recorded.</summary>
    public void PreviewSurfaces(IReadOnlyList<Surface> surfaces)
    {
        FinishHanging();
        Profile = Profile with { Surfaces = surfaces };
        ScheduleSurfaceUpdate();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Commit a surface edit (one undo step). Sources no surface uses any more are dropped from the setup.</summary>
    public void CommitSurfaces(Profile before, IReadOnlyList<Surface> surfaces, IReadOnlyList<ContentSource>? sources = null)
    {
        PushUndo(before);
        foreach (var s in surfaces)                             // an edited picture stops swinging where the edit put it
            if (_hanging.ContainsKey(s.Id) && Profile.Surfaces.FirstOrDefault(x => x.Id == s.Id) is { } cur && !cur.Corners.SequenceEqual(s.Corners))
                _hanging.Remove(s.Id);
        if (_hanging.Count == 0) _hangTimer?.Stop();
        var src = (sources ?? Profile.Sources).Where(x => surfaces.Any(s => s.SourceId == x.Id)).ToList();
        Profile = Profile with { Surfaces = surfaces, Sources = src };
        MarkDirty();
        SyncSurfaceWindow();
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateSurfaces(Func<IReadOnlyList<Surface>, IReadOnlyList<Surface>> change) => CommitSurfaces(Profile, change(Profile.Surfaces));

    /// <summary>Imports a picture (copied into the media folder) and places it in the middle of the projector.</summary>
    public Surface AddImage(string path) => AddSource(SourcePixels.ImportImage(path, _mediaFolder));

    public Surface AddTestPattern(TestPatternKind kind)
    {
        var (w, h) = DisplaySize;
        string label = kind switch { TestPatternKind.ColorBars => "Colour bars", TestPatternKind.Checker => "Checkerboard", TestPatternKind.Corners => "Four colours", _ => "Alignment grid" };
        return AddSource(new ContentSource { Name = label, Kind = SourceKind.TestPattern, Pattern = kind, PixelWidth = (int)w, PixelHeight = (int)h });
    }

    private Surface AddSource(ContentSource src)
    {
        var (w, h) = DisplaySize;
        int n = Profile.Surfaces.Count % 5;
        var surface = SurfaceGeometry.Create(src.Name, src.Id, src.Aspect, w, h, center: new Vec2(0.5 + 0.03 * n, 0.5 + 0.03 * n));
        CommitSurfaces(Profile, [.. Profile.Surfaces, surface], [.. Profile.Sources, src]);
        return surface;
    }

    /// <summary>
    /// Adds a picture, GIF or video. Pictures and GIFs are copied into the media folder; videos are used where they are
    /// (they can be large), so moving a video file shows a "missing file" notice.
    /// </summary>
    public Surface AddMedia(string path) => AddSource(CreateMediaSource(path));

    public ContentSource CreateMediaSource(string path)
    {
        switch (WindowMatcher.KindForFile(path))
        {
            case SourceKind.Image:
                return SourcePixels.ImportImage(path, _mediaFolder);
            case SourceKind.Gif:
                return SourcePixels.ImportImage(path, _mediaFolder) with { Kind = SourceKind.Gif };
            case SourceKind.Video:
            {
                EnsureBelowLimit(SourceKind.Video);
                var (w, h) = MediaInfo.VideoSize(path);
                return new ContentSource
                {
                    Kind = SourceKind.Video, Name = Path.GetFileNameWithoutExtension(path), FilePath = Path.GetFullPath(path), OriginalPath = path,
                    PixelWidth = w > 0 ? w : 1920, PixelHeight = h > 0 ? h : 1080,
                };
            }
            default:
                throw new NotSupportedException($"\"{Path.GetFileName(path)}\" is not a picture, GIF or video BubbyBeam can use.");
        }
    }

    /// <summary>Adds a live picture of an application window (display-only).</summary>
    public Surface AddWindow(IntPtr hwnd) => AddSource(CreateWindowSource(hwnd));

    public ContentSource CreateWindowSource(IntPtr hwnd)
    {
        EnsureBelowLimit(SourceKind.Window);
        Win32.GetWindowRect(hwnd, out var r);
        var match = WindowList.MatchFor(hwnd);
        return new ContentSource
        {
            Kind = SourceKind.Window, Name = match.Title.Length > 40 ? match.Title[..40] + "…" : match.Title, Window = match,
            PixelWidth = Math.Max(1, r.Right - r.Left), PixelHeight = Math.Max(1, r.Bottom - r.Top),
        };
    }

    private void EnsureBelowLimit(SourceKind kind)
    {
        int limit = kind == SourceKind.Window ? Settings.MaxLiveWindows : Settings.MaxVideos;
        int count = Profile.Sources.Count(x => x.Kind == kind);
        if (count >= limit)
            throw new InvalidOperationException(kind == SourceKind.Window
                ? $"You already have {count} live windows (limit {limit}, set in Settings). Remove one first."
                : $"You already have {count} videos (limit {limit}, set in Settings). Remove one first.");
    }

    /// <summary>Changes playback settings (loop, speed, volume, mute, autoplay) of a source; applied live.</summary>
    public void UpdateSource(Guid sourceId, Func<ContentSource, ContentSource> change) =>
        CommitSurfaces(Profile, Profile.Surfaces, Profile.Sources.Select(x => x.Id == sourceId ? change(x).Sanitized() : x).ToList());

    /// <summary>Play/pause/seek for a GIF or video that is currently on the projector (null if not projecting).</summary>
    public IMediaControl? Media(Guid sourceId) => _surfaceWindow?.Dynamic(sourceId) as IMediaControl;

    /// <summary>Live status of animated/live content, or null if it isn't running (projection off).</summary>
    public IDynamicSource? Live(Guid sourceId) => _surfaceWindow?.Dynamic(sourceId);

    /// <summary>Puts different content into an existing surface; its shape, warp and position stay.</summary>
    public void ReplaceSource(Guid surfaceId, ContentSource src) =>
        CommitSurfaces(Profile, Profile.Surfaces.Select(s => s.Id == surfaceId ? s with { SourceId = src.Id } : s).ToList(), [.. Profile.Sources, src]);

    public void SetMode(ProjectionMode mode)
    {
        if (Profile.Mode == mode) return;
        Profile = Profile with { Mode = mode };
        MarkDirty();
        SyncSurfaceWindow();
        RaiseAll();
    }

    private void MarkDirty()
    {
        HasUnsavedChanges = true;
        _autosave.Stop();
        _autosave.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetHighlight(Guid? id)
    {
        _highlight = id;
        _overlay?.SetHighlight(id);
    }

    // ------------------------------------------------------------------ display + overlay

    public void SelectDisplay(DisplayInfo display)
    {
        TargetDisplay = display;
        var before = Profile.Display;
        Profile = Profile with { Display = display.ToRef() };
        GeometryWarning = false;
        Warning = null;
        if (before != null && before.Width > 0 && (Math.Abs((double)before.Width / before.Height - display.Aspect) > 0.01) && Profile.Masks.Count > 0)
        {
            GeometryWarning = true;
            Warning = "This screen has a different shape from the one these cut-outs were drawn on. Please check them.";
        }
        MarkDirty();
        if (_overlay != null) { _overlay.MoveTo(display); SyncSurfaceWindow(); }
        else if (ProjectionRequested) ShowOverlay();
        RaiseAll();
    }

    private void ResolveTargetDisplay()
    {
        var current = Displays.Current;
        if (Profile.Display == null)
        {
            // New setup: prefer a secondary display (usually the projector).
            TargetDisplay = current.FirstOrDefault(d => !d.IsPrimary) ?? (current.Count > 0 ? current[0] : null);
            if (TargetDisplay != null) Profile = Profile with { Display = TargetDisplay.ToRef() };
            return;
        }
        var match = DisplayMatcher.Match(Profile.Display, current);
        TargetDisplay = match.Display;
        GeometryWarning = match.GeometryWarning;
        if (match.Warning != null) Warning = match.Warning;
    }

    private void OnDisplaysChanged(object? sender, IReadOnlyList<DisplayInfo> displays)
    {
        var previous = TargetDisplay;
        Warning = null;
        ResolveTargetDisplay();
        if (TargetDisplay == null)
        {
            if (_overlay != null)
            {
                Log.Warn("Projector disconnected; overlay closed until it returns.");
                CloseOverlay();
            }
        }
        else if (ProjectionRequested)
        {
            if (_overlay == null)
            {
                Log.Info("Projector reconnected; restoring overlay.");
                ShowOverlay();
            }
            else if (previous == null || previous.Bounds != TargetDisplay.Bounds || previous.DpiScale != TargetDisplay.DpiScale)
            {
                _overlay.MoveTo(TargetDisplay);
                SyncSurfaceWindow();
            }
        }
        RaiseAll();
    }

    public void StartProjection()
    {
        ProjectionRequested = true;
        if (TargetDisplay == null)
        {
            Warning ??= "No projector selected or the projector is not connected.";
            RaiseAll();
            return;
        }
        ShowOverlay();
        RaiseAll();
    }

    public void StopProjection()
    {
        ProjectionRequested = false;
        CloseOverlay();
        RaiseAll();
    }

    private void ShowOverlay()
    {
        if (_overlay != null || TargetDisplay == null || _disposed) return;
        _overlay = new OverlayWindow(TargetDisplay);
        _overlay.SetBlockInput(Settings.BlockMouseInMasks);
        _overlay.SetMasks(Profile.EffectiveMasks().ToList());
        _overlay.SetBypass(IsBypassed);
        _overlay.SetHighlight(_highlight);
        _overlay.Show();
        IsProjecting = true;
        SyncSurfaceWindow();
        if (_foregroundHook == IntPtr.Zero)
            _foregroundHook = Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                _foregroundProc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        Log.Info($"Projection started on {TargetDisplay.DisplayLabel} ({TargetDisplay.X},{TargetDisplay.Y}) dpi {TargetDisplay.DpiScale:0.##}");
    }

    private void CloseOverlay()
    {
        if (_surfaceWindow != null)
        {
            _surfaceWindow.Dispose();
            _surfaceWindow = null;
        }
        if (_foregroundHook != IntPtr.Zero)
        {
            Win32.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        AudioMonitor.SetWanted(false);
        _cursorTimer?.Stop(); _cursorTimer = null;
        StopFrameControl();
        if (_overlay != null)
        {
            _overlay.Close();
            _overlay = null;
            Log.Info("Projection stopped.");
        }
        IsProjecting = false;
    }

    private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Another app (e.g. a borderless game) came to the front and may have taken top-most z-order.
        _surfaceWindow?.ReassertTopmost();
        _overlay?.ReassertTopmost(); // masks always end up above content
    }

    private void ScheduleOverlayUpdate()
    {
        if (_overlayUpdatePending) return;
        _overlayUpdatePending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _overlayUpdatePending = false;
            PushToOverlay();
        });
    }

    private void PushToOverlay()
    {
        _overlay?.SetMasks(Profile.EffectiveMasks().ToList());
        // Neon lights follow the cut-out outlines and are drawn by the GPU window.
        if (_surfaceWindow != null || Profile.Masks.Any(m => m.Neon != null)) ScheduleSurfaceUpdate();
    }

    private void PushAll()
    {
        PushToOverlay();
        SyncSurfaceWindow();
    }

    private void ScheduleSurfaceUpdate()
    {
        if (_surfaceUpdatePending) return;
        _surfaceUpdatePending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _surfaceUpdatePending = false;
            SyncSurfaceWindow();
        });
    }

    /// <summary>
    /// Creates the GPU window only when there is something to show and releases it (and its VRAM) when there isn't.
    /// </summary>
    private void SyncSurfaceWindow()
    {
        var scene = Scene;
        var lights = Profile.NeonMasks().ToList();
        bool want = IsProjecting && !IsBypassed && TargetDisplay != null
                    && (Profile.Surfaces.Any(s => s.Visible) || (scene.DrawWall && scene.WallOpacity > 0) || lights.Count > 0);
        AudioMonitor.SetWanted(want && NeedsMusic());
        UpdateCursorWatch();
        UpdateFrameControl();
        if (!want)
        {
            if (_surfaceWindow != null) { _surfaceWindow.Dispose(); _surfaceWindow = null; }
            return;
        }
        if (_surfaceWindow == null)
        {
            try
            {
                _surfaceWindow = new SurfaceRenderWindow(TargetDisplay!)
                {
                    FrameRate = Settings.MediaFrameRate,
                    WallScale = Settings.Quality.WallScale(TargetDisplay!.Width, TargetDisplay.Height),
                    MaxLiveWindows = Settings.MaxLiveWindows,
                    MaxVideos = Settings.MaxVideos,
                    AllowOwnProcessCapture = AllowOwnProcessCaptureForTests,
                };
                _overlay?.ReassertTopmost(); // created later = on top; put the masks back above it
            }
            catch (Exception ex)
            {
                Log.Error("Could not create the GPU surface window", ex);
                Warning = "Content cannot be shown: the graphics card could not be used (" + ex.Message + ").";
                StateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }
        }
        else if (_surfaceWindow.Display.Bounds != TargetDisplay!.Bounds)
        {
            _surfaceWindow.MoveTo(TargetDisplay);
            _overlay?.ReassertTopmost();
        }
        _surfaceWindow.Render(Profile.Surfaces, Profile.Sources, scene, lights, Profile.EffectiveMasks().ToList());
        if (_surfaceWindow.LastError is { } err && Warning != err)
        {
            Warning = err;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ------------------------------------------------------------------ safety & settings

    public void SetBypass(bool bypass)
    {
        IsBypassed = bypass;
        _overlay?.SetBypass(bypass);
        if (bypass) _overlay?.SetDraft(null, null);
        SyncSurfaceWindow(); // content is hidden too in emergency mode
        Log.Info(bypass ? "Emergency bypass ON: masks and content hidden, mouse passes through." : "Emergency bypass OFF.");
        RaiseAll();
    }

    public void ToggleBypass() => SetBypass(!IsBypassed);

    public void UpdateSettings(AppSettings s)
    {
        bool startupChanged = s.LaunchAtStartup != Settings.LaunchAtStartup;
        Settings = s;
        try { _settingsStore.Save(s); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The setting still applies for this session; say so instead of failing the whole change.
            Log.Error("Saving settings failed", ex);
            Warning = $"Settings apply now but could not be saved: {ex.Message}";
        }
        _overlay?.SetBlockInput(s.BlockMouseInMasks);
        if (_surfaceWindow != null)
        {
            _surfaceWindow.FrameRate = s.MediaFrameRate;
            if (TargetDisplay != null) _surfaceWindow.WallScale = s.Quality.WallScale(TargetDisplay.Width, TargetDisplay.Height);
            _surfaceWindow.MaxLiveWindows = s.MaxLiveWindows;
            _surfaceWindow.MaxVideos = s.MaxVideos;
            SyncSurfaceWindow();
        }
        if (startupChanged)
        {
            try { StartupRegistration.Set(s.LaunchAtStartup); }
            catch (Exception ex) { Log.Error("Startup registration failed", ex); Warning = "Could not change the start-with-Windows setting."; }
        }
        RaiseAll();
    }

    public void ClearWarning()
    {
        Warning = null;
        GeometryWarning = false;
        RaiseAll();
    }

    private void RaiseAll()
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
        ProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        FlushSave();
        _disposed = true;
        _autosave.Stop();
        UpdateParking(false);    // framed apps go back where they were
        Displays.DisplaysChanged -= OnDisplaysChanged;
        CloseOverlay();
    }
}
