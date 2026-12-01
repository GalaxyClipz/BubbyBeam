using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.App.UI.Controls;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.App.UI.Pages;

/// <summary>
/// Wall Illusion Studio: choose the mode, style the rendered wall, and hang framed pictures, a clock or a shelf.
/// Every change is shown live on the projector; slider moves are grouped into one undo step.
/// </summary>
public sealed class StudioPage : UserControl, IPage
{
    private readonly ProjectionController _c;
    private readonly StackPanel _items = new();
    private readonly StackPanel _neonItems = new();
    private readonly SurfaceCanvas _canvas = new() { Height = 340 };
    private readonly TextBlock _musicStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private EffectKind _newEffect = EffectKind.Plasma;
    private static readonly string[] NeonColors = ["#FF2BD6", "#2BD9FF", "#39FF6A", "#FFE23C", "#FF6A00", "#B03CFF", "#FF3C3C", "#FFFFFF"];
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly DispatcherTimer _commit = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private Profile? _wallBefore;
    private bool _building;
    private FrameStyle _newStyle = FrameStyle.Wood;

    public StudioPage(ProjectionController c)
    {
        _c = c;
        _commit.Tick += (_, _) => CommitWallNow();
        AutomationProperties.SetName(_canvas, "Wall editor");
        _canvas.LiveEdit += s => _c.PreviewSurfaces(s);
        _canvas.Committed += (before, after) => _c.CommitSurfaces(_c.Profile with { Surfaces = before }, after);
        _canvas.Dropped += (id, angle) => _c.Hang(id, angle);
        Build();
    }

    private static bool _materialsWarmed;

    public void OnShown()
    {
        // Compile every wall material once in the background (a few seconds of one core, first time only — then cached
        // on disk), so switching materials here never shows the flat placeholder colour.
        if (!_materialsWarmed)
        {
            _materialsWarmed = true;
            _ = Task.Run(async () =>
            {
                foreach (var m in Enum.GetValues<WallMaterial>())
                    try { await BubbyBeam.App.Rendering.WallRenderer.PrepareAsync(m).ConfigureAwait(false); }
                    catch (Exception ex) { BubbyBeam.App.Services.Log.Error($"Preparing wall material {m} failed", ex); }
            });
        }
        _c.ProfileChanged += OnProfileChanged;
        _c.StateChanged += OnProfileChanged;
        Build();
    }

    public void OnHidden()
    {
        CommitWallNow();
        _c.ProfileChanged -= OnProfileChanged;
        _c.StateChanged -= OnProfileChanged;
    }

    private void OnProfileChanged(object? sender, EventArgs e)
    {
        SyncCanvas();
        // Mid-drag, a slider held, or swinging: don't rebuild under the user.
        if (_wallBefore != null || _c.HangingCount > 0 || Mouse.Captured is Thumb or SurfaceCanvas) return;
        RefreshItems();
        RefreshStatus();
    }

    private static T R<T>(string key) => (T)Application.Current.FindResource(key);

    private void Build()
    {
        _building = true;
        // Reused elements must leave the previous layout before joining the new one.
        foreach (var el in new FrameworkElement[] { _status, _items, _canvas, _neonItems, _musicStatus })
            if (el.Parent is Panel parent) parent.Children.Remove(el);
            else if (el.Parent is Decorator deco) deco.Child = null;
        var p = _c.Profile;
        RefreshStatus();
        Content = Ui.PageRoot(
            Ui.H1("Wall Illusion Studio"),
            Ui.Badge("EFFECTS · NEON · 3D · APPS", "Accent"),
            Ui.Muted("Turn the projected wall into a finished, decorated wall: plaster, paint, brick or wood with real-looking light, and your pictures, videos or app windows hung in frames that cast shadows. Cut-outs always stay on top."),
            _status,
            ModeCard(p),
            Ui.Card(
                Ui.Label("Pictures and decorations"),
                Ui.Muted("New pictures go to a free spot on the wall and swing onto their nail. Drag them below to move them (they swing when you let go), drag a corner to resize. Mouse wheel zooms, middle button or Space + drag moves the view, 0 = fit. Dashed gold = the frame.", 10),
                AddRow(),
                new Border { BorderBrush = R<Brush>("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = _canvas, Margin = new Thickness(0, 0, 0, 10) },
                _items),
            EffectsCard(),
            NeonCard(),
            WallCard(p.Wall));
        SyncCanvas();
        RefreshItems();
        _building = false;
    }

    private void SyncCanvas()
    {
        var (w, h) = _c.DisplaySize;
        _canvas.SetDisplaySize(w, h);
        _canvas.AdvancedMode = _c.Settings.Mode == BubbyBeam.Core.Settings.UserMode.Advanced;
        _canvas.SetContent(_c.Profile.Surfaces, _c.Profile.Sources, _c.Profile.CutoutMasks().ToList());
    }

    private void RefreshStatus()
    {
        _status.Text = !_c.IsProjecting
            ? "Projection is off — press Start projection to see the wall on the projector."
            : _c.Profile.Mode == ProjectionMode.DesktopMapping
                ? "Desktop Mapping: your desktop is shown; frames and shadows still appear around framed pictures."
                : $"Showing on {_c.TargetDisplay?.DisplayLabel ?? "the projector"}.";
        _status.Foreground = R<Brush>(_c.IsProjecting ? "Muted" : "Warn");
    }

    // ------------------------------------------------------------------ mode

    private Border ModeCard(Profile p)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        (ProjectionMode M, string Name, string Tip)[] modes =
        [
            (ProjectionMode.DesktopMapping, "Desktop Mapping", "Your real desktop on the wall, with cut-outs."),
            (ProjectionMode.WallIllusion, "Wall Illusion", "A rendered wall fills the projector; your pictures hang on it."),
            (ProjectionMode.Hybrid, "Hybrid", "Your desktop stays; frames, shadows and (optionally) a wall tint are added."),
        ];
        foreach (var (m, name, tip) in modes)
        {
            var rb = new RadioButton { Content = name, IsChecked = p.Mode == m, ToolTip = tip, Margin = new Thickness(0, 0, 18, 6) };
            AutomationProperties.SetName(rb, name + " mode");
            rb.Checked += (_, _) => { if (!_building) { _c.SetMode(m); Build(); } };
            row.Children.Add(rb);
        }
        var parts = new List<UIElement> { Ui.Label("Mode"), row };
        if (p.Mode != ProjectionMode.DesktopMapping)
        {
            var l = p.Layers;
            var layerRow = new WrapPanel();
            if (p.Mode == ProjectionMode.Hybrid)
                layerRow.Children.Add(Ui.Switch("Wall layer", l.WallMaterial, v => _c.SetLayers(_c.Profile.Layers with { WallMaterial = v }), "Tint the desktop with the wall material"));
            layerRow.Children.Add(Ui.Switch("Frames and decorations", l.Decorations, v => _c.SetLayers(_c.Profile.Layers with { Decorations = v })));
            layerRow.Children.Add(Ui.Switch("Light and shadows", l.Lighting, v => _c.SetLayers(_c.Profile.Layers with { Lighting = v })));
            layerRow.Children.Add(Ui.Switch("Control apps in frames", _c.Settings.ControlAppsInFrames, v => _c.UpdateSettings(_c.Settings with { ControlAppsInFrames = v }),
                "Point at a live app on the wall to click, scroll and type in it, like a second monitor"));
            foreach (FrameworkElement fe in layerRow.Children) fe.Margin = new Thickness(0, 0, 18, 6);
            parts.Add(layerRow);
        }
        return Ui.Card(parts.ToArray());
    }

    // ------------------------------------------------------------------ wall

    private Border WallCard(WallSettings w)
    {
        var mats = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var m in Enum.GetValues<WallMaterial>())
        {
            var rb = new RadioButton { Content = m.ToString(), IsChecked = w.Material == m, Margin = new Thickness(0, 0, 14, 6) };
            AutomationProperties.SetName(rb, m + " wall");
            rb.Checked += (_, _) => { if (!_building) ChangeWall(x => x with { Material = m }, immediate: true); };
            mats.Children.Add(rb);
        }
        var swatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var hex in WallSettings.Swatches)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var b = new Button
            {
                Width = 34, Height = 26, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(0), ToolTip = hex,
                Content = new Rectangle { Fill = new SolidColorBrush(color), Width = 28, Height = 20, RadiusX = 3, RadiusY = 3, Stroke = w.Color == hex ? R<Brush>("Accent") : null, StrokeThickness = 2 },
            };
            AutomationProperties.SetName(b, "Wall colour " + hex);
            b.Click += (_, _) => { ChangeWall(x => x with { Color = hex }, immediate: true); Build(); };
            swatches.Children.Add(b);
        }
        return Ui.Card(
            Ui.Label("Wall (Wall Illusion and Hybrid)"),
            mats,
            Ui.Muted("Colour", 4), swatches,
            Slider("Pattern size", w.Scale, 0.25, 4, v => x => x with { Scale = v }),
            Slider("Light direction", w.LightAngle, -180, 180, v => x => x with { LightAngle = v }, "° (0 = from above)"),
            Slider("Light strength", w.LightStrength, 0, 1, v => x => x with { LightStrength = v }),
            Slider("Warm light", w.Warmth, 0, 1, v => x => x with { Warmth = v }),
            Slider("Wall tint in Hybrid", w.HybridOpacity, 0, 1, v => x => x with { HybridOpacity = v }));
    }

    private FrameworkElement Slider(string label, double value, double min, double max, Func<double, Func<WallSettings, WallSettings>> change, string unit = "")
    {
        var text = new TextBlock { Width = 170, VerticalAlignment = VerticalAlignment.Center };
        void SetText(double v) => text.Text = unit.StartsWith('°') ? $"{label}: {v:0}{unit}" : $"{label}: {v:0.00}";
        SetText(value);
        var s = new Slider { Minimum = min, Maximum = max, Value = value, Width = 260, VerticalAlignment = VerticalAlignment.Center, SmallChange = (max - min) / 100, LargeChange = (max - min) / 10 };
        AutomationProperties.SetName(s, label);
        s.ValueChanged += (_, e) => { if (_building) return; SetText(e.NewValue); ChangeWall(change(e.NewValue), immediate: false); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(text);
        row.Children.Add(s);
        return row;
    }

    /// <summary>Slider moves preview live and become one undo step 0.6 s after the last move.</summary>
    private void ChangeWall(Func<WallSettings, WallSettings> change, bool immediate)
    {
        _wallBefore ??= _c.Profile;
        _c.PreviewWall(change(_c.Profile.Wall));
        _commit.Stop();
        if (immediate) CommitWallNow(); else _commit.Start();
    }

    private void CommitWallNow()
    {
        _commit.Stop();
        if (_wallBefore == null) return;
        var before = _wallBefore;
        _wallBefore = null;
        if (before.Wall != _c.Profile.Wall) _c.CommitWall(before, _c.Profile.Wall);
    }

    // ------------------------------------------------------------------ pictures

    private WrapPanel AddRow()
    {
        var style = new ComboBox { ItemsSource = Enum.GetValues<FrameStyle>().Where(s => s != FrameStyle.Shelf).ToArray(), SelectedItem = _newStyle, MinWidth = 110, Margin = new Thickness(0, 0, 8, 8), ToolTip = "Frame for new pictures" };
        AutomationProperties.SetName(style, "Frame style for new pictures");
        style.SelectionChanged += (_, _) => { if (style.SelectedItem is FrameStyle fs) _newStyle = fs; };
        return Ui.Row(
            Ui.Button("Add framed picture…", (_, _) => AddPicture(), "Primary", "Picture, GIF or video in a frame at a free spot"),
            style,
            Ui.Button("Add clock", (_, _) => Guarded(() => _c.AddClock())),
            Ui.Button("Add shelf", (_, _) => Guarded(() => _c.AddShelf())));
    }

    private void AddPicture()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture, GIF or video to hang",
            Filter = "Pictures and videos|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.mp4;*.mov;*.m4v;*.wmv;*.avi;*.mkv;*.webm|All files|*.*",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Guarded(() => _c.AddFramedPicture(dlg.FileName, _newStyle));
    }

    private void Guarded(Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn("Studio: " + ex.Message);
            MessageBox.Show(Window.GetWindow(this), ex.Message, "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        RefreshItems();
    }

    private void RefreshItems()
    {
        _items.Children.Clear();
        var framed = _c.Profile.Surfaces.Where(s => s.Frame != null).ToList();
        var plain = _c.Profile.Surfaces.Where(s => s.Frame == null && FrameGeometry.CanFrame(s)).ToList();
        if (framed.Count == 0 && plain.Count == 0) { _items.Children.Add(Ui.Muted("Nothing on the wall yet.", 4)); return; }
        foreach (var s in framed)
        {
            var f = s.Frame!;
            var name = new TextBlock { Text = s.Name, Width = 170, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            row.Children.Add(name);
            if (f.Style != FrameStyle.Shelf)
            {
                var combo = new ComboBox { ItemsSource = Enum.GetValues<FrameStyle>().Where(x => x != FrameStyle.Shelf).ToArray(), SelectedItem = f.Style, MinWidth = 100, Margin = new Thickness(0, 0, 8, 6) };
                AutomationProperties.SetName(combo, "Frame style of " + s.Name);
                combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is FrameStyle fs && fs != f.Style) _c.SetFrame(s.Id, FrameSpec.ForStyle(fs) with { Glass = f.Glass }); };
                row.Children.Add(combo);
                var mat = Ui.Switch("Mat", f.Mat > 0, v => _c.SetFrame(s.Id, f with { Mat = v ? 0.1 : 0 }), "Light border between frame and picture");
                var glass = Ui.Switch("Glass", f.Glass, v => _c.SetFrame(s.Id, f with { Glass = v }), "Faint reflection on the picture");
                mat.Margin = glass.Margin = new Thickness(0, 0, 12, 6);
                AutomationProperties.SetName(mat, "Mat for " + s.Name);
                AutomationProperties.SetName(glass, "Glass for " + s.Name);
                row.Children.Add(mat);
                row.Children.Add(glass);
            }
            if (f.Style is not (FrameStyle.Shelf or FrameStyle.None or FrameStyle.Canvas))
            {
                var wire = Ui.Switch("Wire", f.Wire, v => _c.SetFrame(s.Id, f with { Wire = v }), "Show the hanging wire and nail above the frame");
                wire.Margin = new Thickness(0, 0, 12, 6);
                AutomationProperties.SetName(wire, "Hanging wire for " + s.Name);
                row.Children.Add(wire);
            }
            row.Children.Add(Ui.Button("Free spot", (_, _) => { if (!_c.MoveToFreeSpot(s.Id)) MessageBox.Show(Window.GetWindow(this), "No free spot of that size on the wall.", "BubbyBeam"); }, "Small", "Move it to a free spot on the wall"));
            row.Children.Add(Ui.Button("Nudge", (_, _) => _c.Nudge(s.Id), "Small", "Give it a little push"));
            if (f.Style != FrameStyle.Shelf && f.Style != FrameStyle.None)
                row.Children.Add(Ui.Button("No frame", (_, _) => _c.SetFrame(s.Id, null), "Small", "Keep the picture, remove the frame"));
            var remove = Ui.Button("Remove", (_, _) => _c.RemoveSurface(s.Id), "DangerButton", "Take it off the wall (Ctrl+Z brings it back)");
            AutomationProperties.SetName(remove, "Remove " + s.Name);
            row.Children.Add(remove);
            _items.Children.Add(row);
            AddSourceControls(s);
        }
        foreach (var s in plain)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            row.Children.Add(new TextBlock { Text = s.Name, Width = 170, VerticalAlignment = VerticalAlignment.Center, Foreground = R<Brush>("Muted") });
            row.Children.Add(Ui.Button("Put in a frame", (_, _) => _c.SetFrame(s.Id, FrameSpec.ForStyle(_newStyle)), "Small"));
            var remove = Ui.Button("Remove", (_, _) => _c.RemoveSurface(s.Id), "DangerButton", "Remove (Ctrl+Z brings it back)");
            AutomationProperties.SetName(remove, "Remove " + s.Name);
            row.Children.Add(remove);
            _items.Children.Add(row);
            AddSourceControls(s);
        }
        RefreshNeon();
    }

    // ------------------------------------------------------------------ effects & 3D models

    private Border EffectsCard()
    {
        var combo = new ComboBox { MinWidth = 260, Margin = new Thickness(0, 0, 8, 8) };
        foreach (var info in EffectCatalog.All)
            combo.Items.Add(new ComboBoxItem { Content = info.Name + (info.NeedsMusic ? "  ♪" : "") + " — " + info.Description, Tag = info.Kind, IsSelected = info.Kind == _newEffect });
        AutomationProperties.SetName(combo, "Effect to add");
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: EffectKind k }) _newEffect = k; };
        return Ui.Card(
            Ui.Label("Effects and 3D"),
            Ui.Muted($"{EffectCatalog.All.Count} live effects drawn by your graphics card (♪ = moves with the music playing on your PC). Put one in a frame, fill the whole wall with it, or place it anywhere in Desktop Mapping › Content.", 8),
            Ui.Row(combo),
            Ui.Row(
                Ui.Button("Add in a frame", (_, _) => Guarded(() => _c.AddFramedEffect(_newEffect, _newStyle)), "Primary", "The effect in a frame at a free spot"),
                Ui.Button("Fill the wall", (_, _) => Guarded(() => _c.AddFullScreenEffect(_newEffect)), null, "The effect covers the whole projector, behind everything"),
                Ui.Button("Add 3D model…", (_, _) => AddModel(), null, "An .obj, .stl or .glb model, lit and slowly turning")));
    }

    private void AddModel()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a 3D model", Filter = "3D models (*.glb;*.obj;*.stl)|*.glb;*.obj;*.stl|All files|*.*" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        Guarded(() => _c.AddFramed(_c.CreateModelSource(dlg.FileName), FrameSpec.ForStyle(FrameStyle.None) with { Depth = 0.3 }, maxWidth: 0.25));
    }

    /// <summary>Extra settings under an item for effects (kind, speed, colours, music) and models (spin).</summary>
    private void AddSourceControls(Surface s)
    {
        var src = _c.Profile.Sources.FirstOrDefault(x => x.Id == s.SourceId);
        if (src?.Kind == SourceKind.Effect && src.Effect is { } fx)
        {
            var row = new WrapPanel { Margin = new Thickness(170, 0, 0, 8) };
            var kind = new ComboBox { MinWidth = 140, Margin = new Thickness(0, 0, 8, 4) };
            foreach (var info in EffectCatalog.All) kind.Items.Add(new ComboBoxItem { Content = info.Name, Tag = info.Kind, IsSelected = info.Kind == fx.Kind });
            AutomationProperties.SetName(kind, "Effect of " + s.Name);
            kind.SelectionChanged += (_, _) =>
            {
                if (kind.SelectedItem is ComboBoxItem { Tag: EffectKind k } && k != fx.Kind)
                {
                    _ = BubbyBeam.App.Rendering.EffectSource.PrepareAsync(k);
                    _c.UpdateSource(src.Id, x => x with { Name = EffectCatalog.Info(k).Name, Effect = EffectCatalog.Default(k) with { Speed = fx.Speed, Scale = fx.Scale } });
                }
            };
            row.Children.Add(kind);
            row.Children.Add(ColorCombo(fx.Color, c => _c.UpdateSource(src.Id, x => x with { Effect = x.Effect! with { Color = c } }), "First colour of " + s.Name));
            row.Children.Add(ColorCombo(fx.Color2, c => _c.UpdateSource(src.Id, x => x with { Effect = x.Effect! with { Color2 = c } }), "Second colour of " + s.Name));
            row.Children.Add(SmallSlider("Speed", fx.Speed, 0, 3, v => _c.UpdateSource(src.Id, x => x with { Effect = x.Effect! with { Speed = v } })));
            row.Children.Add(SmallSlider("Size", fx.Scale, 0.25, 4, v => _c.UpdateSource(src.Id, x => x with { Effect = x.Effect! with { Scale = v } })));
            if (!EffectCatalog.Info(fx.Kind).NeedsMusic)
            {
                var music = Ui.Switch("Music", fx.MusicReact > 0, v => _c.UpdateSource(src.Id, x => x with { Effect = x.Effect! with { MusicReact = v ? 1 : 0 } }), "Pulse with the music playing on this PC");
                music.Margin = new Thickness(8, 0, 0, 4);
                row.Children.Add(music);
            }
            _items.Children.Add(row);
        }
        else if (src?.Kind == SourceKind.Model && src.Model is { } m)
        {
            var row = new WrapPanel { Margin = new Thickness(170, 0, 0, 8) };
            row.Children.Add(SmallSlider("Turn speed", m.Spin, -90, 90, v => _c.UpdateSource(src.Id, x => x with { Model = x.Model! with { Spin = v } })));
            row.Children.Add(SmallSlider("Tilt", m.Tilt, -60, 60, v => _c.UpdateSource(src.Id, x => x with { Model = x.Model! with { Tilt = v } })));
            row.Children.Add(SmallSlider("Shine", m.Shine, 0, 1, v => _c.UpdateSource(src.Id, x => x with { Model = x.Model! with { Shine = v } })));
            _items.Children.Add(row);
        }
        else if (src?.Kind == SourceKind.Window)
        {
            var sharp = new WrapPanel { Margin = new Thickness(170, 0, 0, 6) };
            sharp.Children.Add(Ui.Button("Sharp: fit app to frame", (_, _) =>
            {
                var msg = _c.FitWindowToFrame(s.Id);
                if (msg != null) MessageBox.Show(Window.GetWindow(this), msg, "BubbyBeam");
            }, "Small", "Resizes the real app window to the frame's size on the projector, so it draws its text for that size (1:1 pixels) instead of being shrunk — the sharpest result. Undo puts the old size back."));
            sharp.Children.Add(Ui.Button("Undo size", (_, _) => _c.RestoreWindowSize(s.Id), "Small", "Put the app window back to the size it had before"));
            foreach (FrameworkElement fe in sharp.Children) fe.Margin = new Thickness(0, 0, 8, 0);
            _items.Children.Add(sharp);
            if (!BubbyBeam.App.Rendering.WindowCaptureSource.IsBrowserProcess(src.Window?.ProcessName ?? "")) return;
            var row = new WrapPanel { Margin = new Thickness(170, 0, 0, 8) };
            row.Children.Add(new TextBlock { Text = "Video freezes when you switch apps?", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Foreground = R<Brush>("Muted") });
            if (string.Equals(src.Window?.ProcessName, "firefox", StringComparison.OrdinalIgnoreCase))
                row.Children.Add(Ui.Button("Fix for Firefox…", (_, _) => BrowserFix.AskAndApply(Window.GetWindow(this)), "Small", "Firefox stops drawing covered windows; this turns that off (asks first)"));
            else
                row.Children.Add(new TextBlock { Text = "Start the browser with --disable-features=CalculateNativeWinOcclusion", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            _items.Children.Add(row);
        }
    }

    private static ComboBox ColorCombo(string current, Action<string> set, string name)
    {
        var combo = new ComboBox { Width = 58, Margin = new Thickness(0, 0, 6, 4), ToolTip = "Colour" };
        var colors = NeonColors.Contains(current) ? NeonColors : [current, .. NeonColors];
        foreach (var hex in colors)
            combo.Items.Add(new ComboBoxItem { Tag = hex, IsSelected = hex == current, ToolTip = hex,
                Content = new Rectangle { Width = 26, Height = 14, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)) } });
        AutomationProperties.SetName(combo, name);
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string hex } && hex != current) set(hex); };
        return combo;
    }

    /// <summary>A compact labelled slider that applies its value when the user lets go (one undo step).</summary>
    private static FrameworkElement SmallSlider(string label, double value, double min, double max, Action<double> commit)
    {
        var text = new TextBlock { Text = $"{label}: {value:0.##}", Width = 105, VerticalAlignment = VerticalAlignment.Center };
        var s = new Slider { Minimum = min, Maximum = max, Value = value, Width = 120, VerticalAlignment = VerticalAlignment.Center, SmallChange = (max - min) / 50, LargeChange = (max - min) / 10 };
        AutomationProperties.SetName(s, label);
        s.ValueChanged += (_, e) => text.Text = $"{label}: {e.NewValue:0.##}";
        void Apply() { if (Math.Abs(s.Value - value) > 1e-9) commit(s.Value); }
        s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Apply()));
        s.PreviewMouseLeftButtonUp += (_, _) => { if (!s.IsMouseCaptureWithin) s.Dispatcher.BeginInvoke(Apply); };
        s.KeyUp += (_, _) => Apply();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 4) };
        row.Children.Add(text);
        row.Children.Add(s);
        return row;
    }

    // ------------------------------------------------------------------ neon

    private Border NeonCard() => Ui.Card(
        Ui.Label("Neon lights"),
        Ui.Muted("LED-strip style light along a cut-out's outline — e.g. trace your desk, TV or shelf in Desktop Mapping › Cut-outs, then switch its neon on here. The cut-out hides the inner half, so the glow seems to spill around the real object. “Light only” turns the shape into just a glowing line (no black cut-out).", 8),
        _neonItems,
        _musicStatus);

    private void RefreshNeon()
    {
        _neonItems.Children.Clear();
        _musicStatus.Text = "Music sync: " + AudioMonitor.Status + ". Only the loudness of the PC's sound is used, in memory — nothing is recorded or sent.";
        _musicStatus.Foreground = R<Brush>("Muted");
        if (_c.Profile.Masks.Count == 0) { _neonItems.Children.Add(Ui.Muted("No cut-outs yet. Draw one around your desk (or any shape) in Desktop Mapping › Cut-outs.", 4)); return; }
        foreach (var m in _c.Profile.Masks)
        {
            var id = m.Id;
            var n = m.Neon;
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = m.Name, Width = 170, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var on = Ui.Switch("Neon", n != null, v => SetNeon(id, v ? new NeonSpec() : null), "Glowing light along this outline");
            on.Margin = new Thickness(0, 0, 12, 4);
            AutomationProperties.SetName(on, "Neon on " + m.Name);
            row.Children.Add(on);
            if (n != null)
            {
                var fx = new ComboBox { ItemsSource = Enum.GetValues<NeonEffect>(), SelectedItem = n.Effect, MinWidth = 100, Margin = new Thickness(0, 0, 8, 4) };
                AutomationProperties.SetName(fx, "Neon effect of " + m.Name);
                fx.SelectionChanged += (_, _) => { if (fx.SelectedItem is NeonEffect e && e != n.Effect) SetNeon(id, n with { Effect = e }); };
                row.Children.Add(fx);
                row.Children.Add(ColorCombo(n.Color, c => SetNeon(id, n with { Color = c }), "Neon colour of " + m.Name));
                row.Children.Add(ColorCombo(n.Color2, c => SetNeon(id, n with { Color2 = c }), "Second neon colour of " + m.Name));
                row.Children.Add(SmallSlider("Glow", n.Glow / NeonSpec.MaxGlow, 0, 1, v => SetNeon(id, n with { Glow = v * NeonSpec.MaxGlow })));
                row.Children.Add(SmallSlider("Speed", n.Speed, 0, 3, v => SetNeon(id, n with { Speed = v })));
                var only = Ui.Switch("Light only", n.LightOnly, v => SetNeon(id, n with { LightOnly = v }), "Just the glowing line: no black cut-out, clicks pass through");
                only.Margin = new Thickness(0, 0, 12, 4);
                row.Children.Add(only);
            }
            _neonItems.Children.Add(row);
        }
    }

    private void SetNeon(Guid maskId, NeonSpec? spec) =>
        _c.UpdateMasks(list => list.Select(x => x.Id == maskId ? x with { Neon = spec?.Sanitized() } : x).ToList());
}
