using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.App.UI.Controls;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App.UI.Pages;

/// <summary>
/// "Content" half of Desktop Mapping: put pictures and test patterns on any part of the projector, move/resize/rotate
/// them, pin corners for perspective, bend them with a mesh, crop, fade and change their shape.
/// Beginner flow: Add → drag into place → resize with corners → (optional) Perspective → Done.
/// </summary>
public sealed class ContentEditorView : UserControl, IDisposable
{
    private readonly ProjectionController _c;
    private readonly SurfaceCanvas _canvas = new();
    private readonly ListBox _list = new() { MaxHeight = 230 };
    private readonly TextBlock _hint = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _props = new();
    private readonly TextBlock _count = new();
    private readonly TextBlock _empty;
    private bool _syncing;
    private Profile? _sliderBefore;
    private bool _sliderDragging;
    private readonly Button _undo;
    private readonly Button _redo;

    public ContentEditorView(ProjectionController c)
    {
        _c = c;
        AutomationProperties.SetName(_canvas, "Content editor");
        _empty = Ui.Muted("Nothing here yet. Add a picture or a test pattern — it appears in the middle of the projector.", 8);

        _canvas.LiveEdit += s => _c.PreviewSurfaces(s);
        _canvas.Committed += (before, after) => _c.CommitSurfaces(_c.Profile with { Surfaces = before }, after);
        _canvas.SelectionChanged += _ => { SyncListSelection(); BuildProps(); };
        _canvas.HintChanged += h => _hint.Text = h;

        var addPicture = Ui.Button("Add picture, GIF or video…", (_, _) => AddPicture(), "Primary",
            "Photos and GIFs are copied into your setup. Videos are played from where they are, so don't move them.");
        AutomationProperties.SetName(addPicture, "Add picture, GIF or video");
        var addWindow = Ui.Button("Add app window…", (_, _) => AddWindow(), null, "Show a live copy of any open app (browser, player, dashboard) on the projector.");
        AutomationProperties.SetName(addWindow, "Add app window");
        var effectCombo = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 0, 8, 0) };
        foreach (var info in BubbyBeam.Core.Studio.EffectCatalog.All)
            effectCombo.Items.Add(new ComboBoxItem { Content = info.Name + (info.NeedsMusic ? "  ♪" : ""), Tag = info.Kind, ToolTip = info.Description });
        effectCombo.SelectedIndex = 0;
        AutomationProperties.SetName(effectCombo, "Effect to add");
        var addEffect = Ui.Button("Add effect", (_, _) =>
        {
            if (effectCombo.SelectedItem is ComboBoxItem { Tag: BubbyBeam.Core.Studio.EffectKind k })
                TryAdd(() => _c.AddEffect(k), "The effect could not be added");
        }, null, "A live generative effect (plasma, aurora, fire, equalizer …). Move and resize it like a picture.");
        var addModel = Ui.Button("Add 3D model…", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a 3D model", Filter = "3D models (*.glb;*.obj;*.stl)|*.glb;*.obj;*.stl|All files|*.*" };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true) { var f = dlg.FileName; TryAdd(() => _c.AddModel(f), "That 3D model could not be added"); }
        }, null, ".obj, .stl or .glb — lit and slowly turning");
        var patterns = new WrapPanel();
        foreach (var (label, kind) in new[] { ("Grid", TestPatternKind.Grid), ("Checkerboard", TestPatternKind.Checker), ("Colour bars", TestPatternKind.ColorBars), ("Four colours", TestPatternKind.Corners) })
        {
            var b = Ui.Button(label, (_, _) =>
            {
                var s = _c.AddTestPattern(kind);
                _canvas.Select(s.Id);
                StartProjectionHint();
            }, "Small", "Adds a test pattern to help line things up on the wall.");
            AutomationProperties.SetName(b, "Add " + label + " pattern");
            patterns.Children.Add(b);
        }

        var listButtons = Ui.Row(
            Ui.Button("Forward", (_, _) => _canvas.MoveLayer(+1), "Small", "Bring in front of other content (Page Up)"),
            Ui.Button("Backward", (_, _) => _canvas.MoveLayer(-1), "Small", "Send behind other content (Page Down)"),
            Ui.Button("Duplicate", (_, _) => _canvas.DuplicateSelected(), "Small", "Copy (Ctrl+D)"),
            Ui.Button("Delete", (_, _) => _canvas.DeleteSelected(), "DangerButton", "Delete (Del)"));

        var side = new StackPanel();
        side.Children.Add(Ui.Card(Ui.Label("Add content"), Ui.Row(addPicture, addWindow), Ui.Muted("Effects and 3D", 4), Ui.Row(effectCombo, addEffect), Ui.Row(addModel), Ui.Muted("Test patterns", 4), patterns));
        side.Children.Add(Ui.Card(_count, _empty, _list, listButtons));
        side.Children.Add(Ui.Card(_props));

        _undo = Ui.Button("Undo", (_, _) => _c.Undo(), "Small", "Undo (Ctrl+Z)");
        _redo = Ui.Button("Redo", (_, _) => _c.Redo(), "Small", "Redo (Ctrl+Y)");
        var hintRow = new DockPanel();
        var undoRow = Ui.Row(_undo, _redo);
        undoRow.Margin = new Thickness(10, 0, 0, -8);
        DockPanel.SetDock(undoRow, Dock.Right);
        hintRow.Children.Add(undoRow);
        hintRow.Children.Add(_hint);
        var hintBar = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 10, 0, 0), Child = hintRow };
        var canvasBorder = new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = _canvas };
        var left = new DockPanel();
        DockPanel.SetDock(hintBar, Dock.Bottom);
        left.Children.Add(hintBar);
        left.Children.Add(canvasBorder);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(370) });
        var scroll = new ScrollViewer { Content = side, Margin = new Thickness(14, 0, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(left);
        grid.Children.Add(scroll);
        Content = grid;

        _list.SelectionChanged += (_, _) => { if (!_syncing) _canvas.Select((_list.SelectedItem as ListBoxItem)?.Tag as Guid?); };
        _c.ProfileChanged += OnProfile;
        _c.StateChanged += OnState;
        _hint.Text = "Add a picture, GIF, video, app window or test pattern. Drag it into place, drag the corners to resize, the round knob to rotate. Switch corners to Perspective to tilt it like it hangs at an angle.";
        OnState(this, EventArgs.Empty);
        OnProfile(this, EventArgs.Empty);
    }

    public SurfaceCanvas Canvas => _canvas;

    public void SetPreview(BitmapSource? bmp) => _canvas.SetPreview(bmp);

    private void StartProjectionHint()
    {
        if (!_c.IsProjecting) _hint.Text = "Added. Turn projection on (bottom-left) to see it on the wall.";
    }

    private const string MediaFilter = "Pictures, GIFs and videos|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.mp4;*.m4v;*.mov;*.webm;*.mkv;*.avi;*.wmv|All files|*.*";

    private string? PickMediaFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a picture, GIF or video", Filter = MediaFilter };
        return dlg.ShowDialog(Window.GetWindow(this)) == true ? dlg.FileName : null;
    }

    private void AddPicture()
    {
        if (PickMediaFile() is not { } file) return;
        TryAdd(() => _c.AddMedia(file), "That file could not be added");
    }

    private void AddWindow()
    {
        var dlg = new WindowPickerDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true || dlg.Selected == IntPtr.Zero) return;
        var hwnd = dlg.Selected;
        TryAdd(() => _c.AddWindow(hwnd), "That window could not be added");
    }

    private void TryAdd(Func<Surface> add, string what)
    {
        try
        {
            var s = add();
            _canvas.Select(s.Id);
            StartProjectionHint();
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
                                       or System.IO.FileFormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Warn($"{what}: {ex.Message}");
            MessageBox.Show(Window.GetWindow(this)!, $"{what}.\n\n{ex.Message}", "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnState(object? sender, EventArgs e)
    {
        _canvas.AdvancedMode = _c.Settings.Mode == UserMode.Advanced;
        _undo.IsEnabled = _c.CanUndo;
        _redo.IsEnabled = _c.CanRedo;
        var (w, h) = _c.DisplaySize;
        _canvas.SetDisplaySize(w, h);
        _canvas.InvalidateVisual();
    }

    private void OnProfile(object? sender, EventArgs e)
    {
        _canvas.SetContent(_c.Profile.Surfaces, _c.Profile.Sources, _c.Profile.CutoutMasks().ToList());
        if (_canvas.IsDragging || _sliderDragging) return;
        RebuildList();
        BuildProps();
    }

    private Surface? Selected => _canvas.SelectedId is Guid id ? _c.Profile.Surfaces.FirstOrDefault(s => s.Id == id) : null;

    private void RebuildList()
    {
        _syncing = true;
        _list.Items.Clear();
        foreach (var s in _c.Profile.Surfaces.Reverse())
        {
            var id = s.Id;
            var eye = IconToggle(s.Visible, s.Visible ? "" : "", $"Show {s.Name}");
            var lk = IconToggle(s.Locked, s.Locked ? "" : "", $"Lock {s.Name}");
            eye.Click += (_, _) => _c.UpdateSurfaces(l => l.Select(x => x.Id == id ? x with { Visible = !x.Visible } : x).ToList());
            lk.Click += (_, _) => _c.UpdateSurfaces(l => l.Select(x => x.Id == id ? x with { Locked = !x.Locked } : x).ToList());
            var src = _c.Profile.SourceFor(s);
            var row = new DockPanel();
            DockPanel.SetDock(eye, Dock.Right); DockPanel.SetDock(lk, Dock.Right);
            row.Children.Add(eye); row.Children.Add(lk);
            row.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = s.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
                    new TextBlock { Text = $"{ShapeLabel(s.Shape)}{(s.Mesh != null ? " · bent" : "")} · {KindLabel(src?.Kind)}", FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                },
            });
            var item = new ListBoxItem { Content = row, Tag = id, IsSelected = id == _canvas.SelectedId };
            AutomationProperties.SetName(item, s.Name);
            _list.Items.Add(item);
        }
        _count.Text = "";
        _count.Inlines.Clear();
        _count.Inlines.Add(new System.Windows.Documents.Run($"ON THE PROJECTOR ({_c.Profile.Surfaces.Count})") { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent") });
        _empty.Visibility = _c.Profile.Surfaces.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _syncing = false;
    }

    private CheckBox IconToggle(bool on, string glyph, string name)
    {
        var cb = new CheckBox { Style = (Style)FindResource("IconToggle"), IsChecked = on, Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 15, Text = glyph } };
        AutomationProperties.SetName(cb, name);
        return cb;
    }

    private void SyncListSelection()
    {
        _syncing = true;
        foreach (ListBoxItem item in _list.Items) item.IsSelected = (Guid)item.Tag == _canvas.SelectedId;
        _syncing = false;
    }

    private static string KindLabel(SourceKind? k) => k switch
    {
        SourceKind.Image => "picture", SourceKind.Gif => "GIF", SourceKind.Video => "video", SourceKind.Window => "live window", SourceKind.Effect => "effect", SourceKind.Clock => "clock", SourceKind.Model => "3D model", _ => "test pattern",
    };

    private static string ShapeLabel(SurfaceShape s) => s switch
    {
        SurfaceShape.Quad => "Rectangle", SurfaceShape.Triangle => "Triangle", SurfaceShape.Circle => "Circle", _ => "Free shape",
    };

    // ------------------------------------------------------------------ properties

    private void Update(Func<Surface, Surface> f)
    {
        if (Selected is not { } s) return;
        _c.UpdateSurfaces(l => l.Select(x => x.Id == s.Id ? SurfaceGeometry.Sanitized(f(x)) : x).ToList());
    }

    private void BuildProps()
    {
        _props.Children.Clear();
        _mediaSourceId = null; _timeline = null; _timeText = null; _playButton = null;
        _statusTimer?.Stop();
        var s = Selected;
        if (s == null)
        {
            _props.Children.Add(Ui.Label("Selected"));
            _props.Children.Add(Ui.Muted("Click content in the picture (or the list) to change it.", 0));
            return;
        }
        bool adv = _c.Settings.Mode == UserMode.Advanced;
        var (w, h) = _c.DisplaySize;
        var src = _c.Profile.SourceFor(s);

        _props.Children.Add(Ui.Label("Selected"));
        var name = new TextBox { Text = s.Name, Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetName(name, "Surface name");
        AutomationProperties.SetName(name, "Content name");
        name.LostKeyboardFocus += (_, _) => { if (name.Text.Trim().Length > 0 && name.Text.Trim() != s.Name) Update(x => x with { Name = name.Text.Trim() }); };
        _props.Children.Add(name);

        // Corner mode: beginner-friendly switch between resizing and perspective.
        _props.Children.Add(Ui.Muted("Corners", 4));
        var resize = new RadioButton { Content = "Resize", GroupName = "corner", Style = (Style)FindResource("Nav"), Height = 36, IsChecked = _canvas.CornerMode == CornerMode.Resize,
            ToolTip = "Dragging a corner makes it bigger or smaller and keeps its shape." };
        var persp = new RadioButton { Content = "Perspective", GroupName = "corner", Style = (Style)FindResource("Nav"), Height = 36, IsChecked = _canvas.CornerMode == CornerMode.Perspective,
            ToolTip = "Move each corner on its own so the content looks tilted, like it hangs at an angle. Ctrl while dragging swaps modes." };
        AutomationProperties.SetName(resize, "Corners resize");
        AutomationProperties.SetName(persp, "Corners perspective");
        resize.Checked += (_, _) => { _canvas.CornerMode = CornerMode.Resize; _canvas.InvalidateVisual(); };
        persp.Checked += (_, _) => { _canvas.CornerMode = CornerMode.Perspective; _canvas.InvalidateVisual(); };
        var modeRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 10) };
        modeRow.Children.Add(resize); modeRow.Children.Add(persp);
        _props.Children.Add(modeRow);

        _props.Children.Add(Ui.Row(
            Ui.Button("↺ 15°", (_, _) => Update(x => SurfaceGeometry.Rotate(x, -15, w, h)), "Small", "Rotate left"),
            Ui.Button("↻ 15°", (_, _) => Update(x => SurfaceGeometry.Rotate(x, 15, w, h)), "Small", "Rotate right"),
            Ui.Button("Centre", (_, _) => Update(x => SurfaceGeometry.Translate(x, new Core.Geometry.Vec2(0.5, 0.5) - SurfaceGeometry.Center(x))), "Small", "Move to the middle of the projector"),
            Ui.Button("Straighten", (_, _) => Update(x => SurfaceGeometry.ResetWarp(x, src?.Aspect ?? 16.0 / 9, w, h)), "Small", "Remove perspective and bending; keep size and position")));

        // Shape
        _props.Children.Add(Ui.Muted("Shape", 4));
        var shape = new ComboBox { Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetName(shape, "Shape");
        foreach (var v in Enum.GetValues<SurfaceShape>()) shape.Items.Add(ShapeLabel(v));
        shape.SelectedIndex = (int)s.Shape;
        shape.SelectionChanged += (_, _) =>
        {
            var v = (SurfaceShape)shape.SelectedIndex;
            Update(x => x with
            {
                Shape = v,
                ShapePoints = v == SurfaceShape.Triangle ? SurfaceGeometry.DefaultTriangle
                    : v == SurfaceShape.Freeform ? [new(0.1, 0), new(0.9, 0), new(1, 0.5), new(0.9, 1), new(0.1, 1), new(0, 0.5)]
                    : Array.Empty<Core.Geometry.Vec2>(),
            });
        };
        _props.Children.Add(shape);
        if (s.Shape is SurfaceShape.Freeform or SurfaceShape.Triangle)
            _props.Children.Add(Ui.Muted(adv ? "Drag the yellow points to change the shape. Double-click an edge to add a point, Alt+click to remove one."
                                             : "Turn on Advanced mode to edit the shape's points.", 10));

        _props.Children.Add(SliderRow("See-through", 0, 1, s.Opacity, v => $"{(1 - v) * 100:0}%", (x, v) => x with { Opacity = v }, "Opacity"));

        // Crop
        _props.Children.Add(Ui.Muted("Crop (trim the edges of the picture)", 4));
        var cr = s.Crop;
        _props.Children.Add(SliderRow("Left", 0, 0.9, cr.Left, Pct, (x, v) => x with { Crop = x.Crop with { Left = v } }, "Crop left"));
        _props.Children.Add(SliderRow("Right", 0, 0.9, cr.Right, Pct, (x, v) => x with { Crop = x.Crop with { Right = v } }, "Crop right"));
        _props.Children.Add(SliderRow("Top", 0, 0.9, cr.Top, Pct, (x, v) => x with { Crop = x.Crop with { Top = v } }, "Crop top"));
        _props.Children.Add(SliderRow("Bottom", 0, 0.9, cr.Bottom, Pct, (x, v) => x with { Crop = x.Crop with { Bottom = v } }, "Crop bottom"));

        if (adv)
        {
            _props.Children.Add(Ui.Muted("Bend (mesh warp)", 4));
            var mesh = Ui.Switch("Bend with a grid of points", s.Mesh != null, on =>
                Update(x => on ? SurfaceGeometry.EnableMesh(x, 3, 3) : SurfaceGeometry.DisableMesh(x)),
                "Adds a grid of points you can drag to fit curved or uneven surfaces.");
            AutomationProperties.SetName(mesh, "Bend with grid");
            _props.Children.Add(mesh);
            if (s.Mesh is { } m)
            {
                var size = new ComboBox { Margin = new Thickness(0, 0, 0, 10) };
                AutomationProperties.SetName(size, "Grid size");
                for (int n = 2; n <= 8; n++) size.Items.Add($"{n} × {n}");
                size.SelectedIndex = Math.Clamp(m.Cols - 2, 0, 6);
                size.SelectionChanged += (_, _) =>
                {
                    int n = size.SelectedIndex + 2;
                    if (n != m.Cols) Update(x => SurfaceGeometry.EnableMesh(SurfaceGeometry.DisableMesh(x), n, n));
                };
                _props.Children.Add(size);
            }
        }

        if (src is { IsAnimated: true }) BuildMediaProps(src);
        _props.Children.Add(Ui.Muted("Replace what is shown here (position, shape and perspective stay):", 4));
        _props.Children.Add(Ui.Row(
            Ui.Button("With a file…", (_, _) => ReplacePicture(s.Id), "Small", "Picture, GIF or video"),
            Ui.Button("With an app window…", (_, _) => ReplaceWithWindow(s.Id), "Small")));
    }

    private static string Pct(double v) => $"{v * 100:0}%";

    private FrameworkElement SliderRow(string label, double min, double max, double value, Func<double, string> fmt, Func<Surface, double, Surface> apply, string automationName)
    {
        var valueText = new TextBlock { Text = fmt(value), FontSize = 13, Foreground = (Brush)FindResource("Muted") };
        var header = new DockPanel();
        DockPanel.SetDock(valueText, Dock.Right);
        header.Children.Add(valueText);
        header.Children.Add(new TextBlock { Text = label, FontSize = 13 });
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = (max - min) / 100, LargeChange = (max - min) / 10 };
        AutomationProperties.SetName(slider, automationName);
        slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => { _sliderDragging = true; _sliderBefore = _c.Profile; }));
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _sliderDragging = false;
            if (_sliderBefore != null) _c.CommitSurfaces(_sliderBefore, _c.Profile.Surfaces);
            _sliderBefore = null;
        }));
        slider.ValueChanged += (_, e) =>
        {
            if (Selected is not { } s) return;
            valueText.Text = fmt(e.NewValue);
            var updated = SurfaceGeometry.Sanitized(apply(s, e.NewValue));
            var list = _c.Profile.Surfaces.Select(x => x.Id == s.Id ? updated : x).ToList();
            if (_sliderDragging) _c.PreviewSurfaces(list); else _c.CommitSurfaces(_c.Profile, list);
        };
        var sp = new StackPanel();
        sp.Children.Add(header);
        sp.Children.Add(slider);
        return sp;
    }

    private void ReplacePicture(Guid surfaceId)
    {
        if (PickMediaFile() is not { } file) return;
        TryAdd(() => { _c.ReplaceSource(surfaceId, _c.CreateMediaSource(file)); return _c.Profile.Surfaces.First(x => x.Id == surfaceId); }, "That file could not be used");
    }

    private void ReplaceWithWindow(Guid surfaceId)
    {
        var dlg = new WindowPickerDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true || dlg.Selected == IntPtr.Zero) return;
        var hwnd = dlg.Selected;
        TryAdd(() => { _c.ReplaceSource(surfaceId, _c.CreateWindowSource(hwnd)); return _c.Profile.Surfaces.First(x => x.Id == surfaceId); }, "That window could not be used");
    }

    // ------------------------------------------------------------------ playback (GIF / video) and live status

    private readonly TextBlock _liveStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private Slider? _timeline;
    private TextBlock? _timeText;
    private Button? _playButton;
    private bool _timelineDragging;
    private Guid? _mediaSourceId;
    private System.Windows.Threading.DispatcherTimer? _statusTimer;
    private int _statusTicks;

    private void BuildMediaProps(ContentSource src)
    {
        _mediaSourceId = src.Id;
        _props.Children.Add(Ui.Label(src.Kind == SourceKind.Window ? "Live window" : "Playback"));
        _props.Children.Add(_liveStatus);
        if (src.Kind == SourceKind.Window)
        {
            _props.Children.Add(Ui.Muted($"App: {src.Window?.ProcessName} — \"{src.Window?.Title}\". Display-only: clicks on the projection don't reach the app.", 10));
            if (string.Equals(src.Window?.ProcessName, "firefox", StringComparison.OrdinalIgnoreCase))
                _props.Children.Add(Ui.Row(Ui.Button("Video freezes when covered? Fix for Firefox…", (_, _) => BrowserFix.AskAndApply(Window.GetWindow(this)), "Small")));
            EnsureStatusTimer();
            return;
        }
        _playButton = Ui.Button("Play", (_, _) => TogglePlay(), "Small");
        AutomationProperties.SetName(_playButton, "Play or pause");
        var restart = Ui.Button("⏮ Start", (_, _) => _c.Media(src.Id)?.Seek(0), "Small", "Back to the beginning");
        _props.Children.Add(Ui.Row(_playButton, restart));
        _timeText = new TextBlock { FontSize = 13, Foreground = (Brush)FindResource("Muted") };
        _timeline = new Slider { Minimum = 0, Maximum = 1 };
        AutomationProperties.SetName(_timeline, "Timeline");
        _timeline.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _timelineDragging = true));
        _timeline.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _timelineDragging = false; _c.Media(src.Id)?.Seek(_timeline.Value); }));
        _timeline.ValueChanged += (_, e) => { if (!_syncing && !_timelineDragging && Math.Abs(e.NewValue - e.OldValue) > 0.3) _c.Media(src.Id)?.Seek(e.NewValue); };
        _props.Children.Add(_timeText);
        _props.Children.Add(_timeline);

        var loop = Ui.Switch("Loop", src.Loop, v => _c.UpdateSource(src.Id, x => x with { Loop = v }));
        var auto = Ui.Switch("Play automatically", src.AutoPlay, v => _c.UpdateSource(src.Id, x => x with { AutoPlay = v }), "Starts playing when projection starts.");
        _props.Children.Add(loop);
        _props.Children.Add(auto);
        var speed = new ComboBox { Margin = new Thickness(0, 4, 0, 10) };
        AutomationProperties.SetName(speed, "Speed");
        double[] rates = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3];
        foreach (var r in rates) speed.Items.Add($"{r:0.##}× speed");
        speed.SelectedIndex = Math.Max(0, Array.FindIndex(rates, r => Math.Abs(r - src.PlaybackRate) < 0.01));
        speed.SelectionChanged += (_, _) => _c.UpdateSource(src.Id, x => x with { PlaybackRate = rates[speed.SelectedIndex] });
        _props.Children.Add(speed);
        if (src.Kind == SourceKind.Video)
        {
            _props.Children.Add(Ui.Switch("Mute", src.Muted, v => _c.UpdateSource(src.Id, x => x with { Muted = v })));
            var vol = new Slider { Minimum = 0, Maximum = 1, Value = src.Volume };
            AutomationProperties.SetName(vol, "Volume");
            vol.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => _c.UpdateSource(src.Id, x => x with { Volume = vol.Value })));
            _props.Children.Add(Ui.Muted("Volume", 0));
            _props.Children.Add(vol);
        }
        EnsureStatusTimer();
    }

    private void TogglePlay()
    {
        if (_mediaSourceId is not Guid id) return;
        var m = _c.Media(id);
        if (m == null) { _hint.Text = "Turn projection on to play it."; return; }
        if (m.IsPlaying) m.Pause(); else m.Play();
        RefreshLive();
    }

    private void EnsureStatusTimer()
    {
        if (_statusTimer != null) { _statusTimer.Start(); RefreshLive(); return; }
        _statusTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(250), System.Windows.Threading.DispatcherPriority.Background, (_, _) => RefreshLive(), Dispatcher);
        _statusTimer.Start();
        RefreshLive();
    }

    /// <summary>Runs only while this view is visible and something live is selected (stopped otherwise).</summary>
    private void RefreshLive()
    {
        if (!IsVisible || _mediaSourceId is not Guid id || _c.Profile.Sources.All(x => x.Id != id)) { _statusTimer?.Stop(); return; }
        if (++_statusTicks % 8 == 0) _canvas.RefreshLiveThumbnails(); // fresh window snapshots every 2 s for the editor
        var live = _c.Live(id);
        _liveStatus.Text = live == null ? "Not running — turn projection on to see it on the wall." : live.Status;
        _liveStatus.Foreground = (Brush)FindResource(live == null ? "Muted" : live.State is SourceState.Playing or SourceState.Paused or SourceState.Ended ? "Ok" : "Warn");
        var m = _c.Media(id);
        if (_playButton != null) { _playButton.Content = m?.IsPlaying == true ? "Pause" : "Play"; _playButton.IsEnabled = m != null; }
        if (_timeline != null && _timeText != null)
        {
            _timeline.IsEnabled = m != null;
            if (m != null && !_timelineDragging)
            {
                _syncing = true;
                _timeline.Maximum = Math.Max(0.1, m.DurationSeconds);
                _timeline.Value = Math.Clamp(m.PositionSeconds, 0, _timeline.Maximum);
                _syncing = false;
            }
            _timeText.Text = m == null ? "--:-- / --:--" : $"{Fmt(m.PositionSeconds)} / {Fmt(m.DurationSeconds)}";
        }
    }

    private static string Fmt(double s) => TimeSpan.FromSeconds(Math.Max(0, s)).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss");

    public void Dispose()
    {
        _statusTimer?.Stop();
        _c.ProfileChanged -= OnProfile;
        _c.StateChanged -= OnState;
    }
}
