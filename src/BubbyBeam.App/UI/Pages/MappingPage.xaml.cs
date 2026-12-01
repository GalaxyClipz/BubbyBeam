using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;
using BubbyBeam.App.UI.Controls;
using BubbyBeam.Core.Displays;
using BubbyBeam.Core.Masks;
using BubbyBeam.Core.Profiles;
using BubbyBeam.Core.Settings;

namespace BubbyBeam.App.UI.Pages;

public partial class MappingPage : UserControl, IPage, IDisposable
{
    private sealed record GroupChoice(Guid? Id, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly ProjectionController _c;
    private readonly ScreenPreview _preview;
    private bool _syncing;
    private bool _confirmed;
    private bool _visible;
    private Profile? _sliderBefore;
    private bool _sliderDragging;
    private ContentEditorView? _contentView;

    public MappingPage(ProjectionController c)
    {
        _c = c;
        InitializeComponent();
        _preview = new ScreenPreview(Dispatcher, TimeSpan.FromSeconds(1));
        _preview.FrameReady += bmp => { Editor.SetPreview(bmp); _contentView?.SetPreview(bmp); };

        Editor.LiveEdit += masks => _c.PreviewMasks(masks);
        Editor.DraftChanged += (pts, cursor) => _c.SetDraft(pts, cursor);
        Editor.Committed += (before, after) => _c.CommitMasks(_c.Profile with { Masks = before }, after);
        Editor.SelectionChanged += OnCanvasSelection;
        Editor.HintChanged += h => Hint.Text = h;

        HookSlider(FeatherSlider, (m, v) => m with { Feather = v });
        HookSlider(SmoothSlider, (m, v) => m with { Smoothing = (int)Math.Round(v) });
        HookSlider(RotateSlider, (m, v) => m.IsParametric ? m with { RotationDegrees = v } : m);

        _c.StateChanged += OnState;
        _c.ProfileChanged += OnProfile;
        KeyDown += OnPageKeyDown;
        Editor.SetTool(EditorTool.Select);
        RefreshDisplays();
        OnProfile(this, EventArgs.Empty);
        OnState(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------ lifecycle

    public void OnShown()
    {
        _visible = true;
        Editor.AdvancedMode = _c.Settings.Mode == UserMode.Advanced;
        if (LivePreview.IsChecked == true) _preview.Start(_c.TargetDisplay);
        Editor.Focus();
    }

    public void OnHidden()
    {
        _visible = false;
        _preview.Stop();
        _c.SetHighlight(null);
    }

    private void EditMode_Checked(object sender, RoutedEventArgs e)
    {
        if (CutoutBody == null) return;
        bool content = ModeContent.IsChecked == true;
        if (content && _contentView == null)
        {
            _contentView = new ContentEditorView(_c);
            ContentHost.Content = _contentView;
        }
        CutoutBody.Visibility = content ? Visibility.Collapsed : Visibility.Visible;
        ContentHost.Visibility = content ? Visibility.Visible : Visibility.Collapsed;
        Steps.Visibility = content || _c.Settings.Mode == UserMode.Advanced ? Visibility.Collapsed : Visibility.Visible;
        _c.SetHighlight(null);
        if (content) _contentView!.Canvas.Focus(); else Editor.Focus();
    }

    public void Dispose()
    {
        _contentView?.Dispose();
        _c.StateChanged -= OnState;
        _c.ProfileChanged -= OnProfile;
        _preview.Dispose();
    }

    // ------------------------------------------------------------ state → UI

    private void OnState(object? sender, EventArgs e)
    {
        bool advanced = _c.Settings.Mode == UserMode.Advanced;
        Editor.AdvancedMode = advanced;
        Steps.Visibility = advanced || ModeContent.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        GroupsCard.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.IsEnabled = _c.CanUndo;
        RedoButton.IsEnabled = _c.CanRedo;
        if (!ReferenceEquals(DisplayCombo.ItemsSource, _c.Displays.Current)) RefreshDisplays();
        else SyncDisplaySelection();
        BuildSteps();
        UpdatePropsVisibility();
    }

    private void OnProfile(object? sender, EventArgs e)
    {
        Editor.SetMasks(_c.Profile.Masks, _c.Profile.Groups);
        if (Editor.IsDrafting) return; // don't rebuild lists on every mouse move
        RebuildMaskList();
        RebuildGroups();
        LoadProps();
        BuildSteps();
    }

    private void RefreshDisplays()
    {
        _syncing = true;
        DisplayCombo.ItemsSource = _c.Displays.Current;
        _syncing = false;
        SyncDisplaySelection();
    }

    private void SyncDisplaySelection()
    {
        _syncing = true;
        var t = _c.TargetDisplay;
        DisplayCombo.SelectedItem = t == null ? null : _c.Displays.Current.FirstOrDefault(d => d.GdiName == t.GdiName);
        _syncing = false;
        if (t != null)
        {
            Editor.SetDisplaySize(t.Width, t.Height);
            DisplayInfoText.Text = $"{t.Width} × {t.Height} px · scale {t.DpiScale * 100:0}%{(t.RotationDegrees != 0 ? $" · rotated {t.RotationDegrees}°" : "")}{(t.RefreshHz > 0 ? $" · {t.RefreshHz} Hz" : "")}" +
                                   (t.IsPrimary ? "\nThis is your main screen. Cut-outs will cover part of it — use a second screen for the projector if you can." : "");
        }
        else
        {
            DisplayInfoText.Text = "No projector selected. Connect it as an extended display (Win + P → Extend), then choose it here.";
        }
        if (_visible && LivePreview.IsChecked == true) _preview.Start(t);
    }

    private void BuildSteps()
    {
        if (_c.Settings.Mode == UserMode.Advanced) return;
        bool hasDisplay = _c.TargetDisplay != null;
        bool hasMasks = _c.Profile.Masks.Count > 0;
        bool saved = hasMasks && !_c.HasUnsavedChanges;
        var steps = new (string Text, bool Done, Action? Act, string Tip)[]
        {
            ("Choose projector", hasDisplay, () => DisplayCombo.IsDropDownOpen = true, "Pick the projector in the box on the right."),
            ("Check the picture", hasDisplay && LivePreview.IsChecked == true, () => LivePreview.IsChecked = true, "The big picture shows what the projector shows."),
            ("Draw around objects", hasMasks, () => ToolRect.IsChecked = true, "Pick Box and drag over your desk in the picture."),
            ("Check on the wall", _confirmed, ConfirmOnWall, "Turn projection on and look at the wall. Adjust until the black areas cover your objects."),
            ("Save", saved, () => _c.SaveNow(), "Saved automatically a moment after each change."),
            ("Turn on", _c.IsProjecting, () => _c.StartProjection(), "Starts the projection with your cut-outs."),
        };
        int current = Array.FindIndex(steps, s => !s.Done);
        Steps.Items.Clear();
        for (int i = 0; i < steps.Length; i++)
        {
            var s = steps[i];
            bool isCurrent = i == current;
            var chip = new Button
            {
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(12, 6, 14, 6),
                MinHeight = 36,
                ToolTip = s.Tip,
                BorderBrush = (Brush)FindResource(s.Done ? "Ok" : isCurrent ? "Accent" : "Line"),
                Background = (Brush)FindResource(isCurrent ? "AccentGlass" : "PanelHi"),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = s.Done ? "" : (i + 1).ToString(),
                            FontFamily = s.Done ? (FontFamily)FindResource("IconFont") : (FontFamily)FindResource("UiFont"),
                            Foreground = (Brush)FindResource(s.Done ? "Ok" : isCurrent ? "Accent" : "Muted"),
                            FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                        },
                        new TextBlock { Text = s.Text, VerticalAlignment = VerticalAlignment.Center, FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal },
                    },
                },
            };
            var act = s.Act;
            if (act != null) chip.Click += (_, _) => act();
            Steps.Items.Add(chip);
        }
        if (current >= 0 && string.IsNullOrEmpty(Hint.Text)) Hint.Text = steps[current].Tip;
    }

    private void ConfirmOnWall()
    {
        if (!_c.IsProjecting)
        {
            _c.StartProjection();
            Hint.Text = "Projection is on. Look at the wall: the black areas should cover your objects. Adjust them here, then click \"Check on the wall\" again to confirm.";
            return;
        }
        _confirmed = true;
        BuildSteps();
    }

    // ------------------------------------------------------------ mask list

    private void RebuildMaskList()
    {
        _syncing = true;
        MaskList.Items.Clear();
        foreach (var m in _c.Profile.Masks.Reverse()) // top-most first
        {
            var eye = new CheckBox { Style = (Style)FindResource("IconToggle"), IsChecked = m.Visible, ToolTip = "Show or hide this cut-out",
                Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 15, Text = m.Visible ? "" : "" } };
            var lk = new CheckBox { Style = (Style)FindResource("IconToggle"), IsChecked = m.Locked, ToolTip = "Lock so it can't be moved by accident",
                Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 15, Text = m.Locked ? "" : "" } };
            var id = m.Id;
            System.Windows.Automation.AutomationProperties.SetName(eye, $"Show {m.Name}");
            System.Windows.Automation.AutomationProperties.SetName(lk, $"Lock {m.Name}");
            eye.Click += (_, _) => _c.UpdateMasks(list => list.Select(x => x.Id == id ? x with { Visible = !x.Visible } : x).ToList());
            lk.Click += (_, _) => _c.UpdateMasks(list => list.Select(x => x.Id == id ? x with { Locked = !x.Locked } : x).ToList());
            var kind = m.Kind switch { MaskKind.Rectangle => "Box", MaskKind.Ellipse => "Oval", MaskKind.Polygon => "Points", _ => "Trace" };
            var row = new DockPanel { Tag = id };
            DockPanel.SetDock(eye, Dock.Right);
            DockPanel.SetDock(lk, Dock.Right);
            row.Children.Add(eye);
            row.Children.Add(lk);
            row.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = m.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
                    new TextBlock { Text = kind + (m.Feather > 0 ? " · soft edge" : ""), FontSize = 12, Foreground = (Brush)FindResource("Muted") },
                },
            });
            var item = new ListBoxItem { Content = row, Tag = id };
            System.Windows.Automation.AutomationProperties.SetName(item, m.Name);
            MaskList.Items.Add(item);
            if (id == Editor.SelectedId) item.IsSelected = true;
        }
        MaskCountText.Text = $"CUT-OUTS ({_c.Profile.Masks.Count})";
        EmptyText.Visibility = _c.Profile.Masks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.IsEnabled = _c.Profile.Masks.Count > 0;
        _syncing = false;
    }

    private void MaskList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        Editor.Select((MaskList.SelectedItem as ListBoxItem)?.Tag as Guid?);
    }

    private void OnCanvasSelection(Guid? id)
    {
        _syncing = true;
        foreach (ListBoxItem item in MaskList.Items) item.IsSelected = (Guid)item.Tag == id;
        _syncing = false;
        _c.SetHighlight(id);
        LoadProps();
        UpdatePropsVisibility();
    }

    // ------------------------------------------------------------ properties

    private Mask? SelectedMask => Editor.SelectedId is Guid id ? _c.Profile.Masks.FirstOrDefault(m => m.Id == id) : null;

    private void UpdatePropsVisibility()
    {
        var m = SelectedMask;
        bool advanced = _c.Settings.Mode == UserMode.Advanced;
        PropsCard.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
        DuplicateButton.IsEnabled = DeleteButton.IsEnabled = m != null;
        if (m == null) return;
        SmoothPanel.Visibility = m.IsParametric ? Visibility.Collapsed : Visibility.Visible;
        RotatePanel.Visibility = m.IsParametric ? Visibility.Visible : Visibility.Collapsed;
        AdvancedProps.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        ToPointsButton.Visibility = m.IsParametric ? Visibility.Visible : Visibility.Collapsed;
        bool editable = !m.Locked;
        FeatherSlider.IsEnabled = SmoothSlider.IsEnabled = RotateSlider.IsEnabled = ToPointsButton.IsEnabled = editable;
    }

    private void LoadProps()
    {
        var m = SelectedMask;
        if (m == null) return;
        _syncing = true;
        if (!NameBox.IsKeyboardFocused) NameBox.Text = m.Name;
        if (!_sliderDragging)
        {
            FeatherSlider.Value = m.Feather;
            SmoothSlider.Value = m.Smoothing;
            RotateSlider.Value = m.RotationDegrees;
        }
        double h = _c.TargetDisplay?.Height ?? 1080;
        FeatherValue.Text = m.Feather <= 0 ? "sharp" : $"{m.Feather * h:0} px";
        SmoothValue.Text = m.Smoothing == 0 ? "off" : m.Smoothing.ToString();
        RotateValue.Text = $"{m.RotationDegrees:0}°";
        var choices = new List<GroupChoice> { new(null, "No group") };
        choices.AddRange(_c.Profile.Groups.Select(g => new GroupChoice(g.Id, g.Name)));
        GroupCombo.ItemsSource = choices;
        GroupCombo.SelectedItem = choices.FirstOrDefault(x => x.Id == m.GroupId);
        _syncing = false;
    }

    /// <summary>Slider edits preview live and become a single undo step when the drag ends.</summary>
    private void HookSlider(Slider slider, Func<Mask, double, Mask> apply)
    {
        slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => { _sliderDragging = true; _sliderBefore = _c.Profile; }));
        slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _sliderDragging = false;
            if (_sliderBefore != null) _c.CommitMasks(_sliderBefore, _c.Profile.Masks);
            _sliderBefore = null;
        }));
        slider.ValueChanged += (_, e) =>
        {
            if (_syncing || SelectedMask is not { } m || m.Locked) return;
            var updated = apply(m, e.NewValue).Sanitized();
            var list = _c.Profile.Masks.Select(x => x.Id == m.Id ? updated : x).ToList();
            if (_sliderDragging) _c.PreviewMasks(list);
            else _c.CommitMasks(_c.Profile, list);
            LoadProps();
        };
    }

    private void NameBox_Commit(object sender, KeyboardFocusChangedEventArgs e) => CommitName();

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitName(); Editor.Focus(); }
    }

    private void CommitName()
    {
        if (SelectedMask is not { } m) return;
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || name == m.Name) return;
        _c.UpdateMasks(list => list.Select(x => x.Id == m.Id ? (x with { Name = name }).Sanitized() : x).ToList());
    }

    private void GroupCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || SelectedMask is not { } m || GroupCombo.SelectedItem is not GroupChoice g || g.Id == m.GroupId) return;
        _c.UpdateMasks(list => list.Select(x => x.Id == m.Id ? x with { GroupId = g.Id } : x).ToList());
    }

    private void ToPoints_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedMask is not { } m || _c.TargetDisplay is not { } d) return;
        var poly = MaskGeometry.ToPolygon(m, d.Width, d.Height);
        _c.UpdateMasks(list => list.Select(x => x.Id == m.Id ? poly : x).ToList());
        UpdatePropsVisibility();
    }

    // ------------------------------------------------------------ groups (advanced)

    private void RebuildGroups()
    {
        GroupList.Items.Clear();
        foreach (var g in _c.Profile.Groups)
        {
            var id = g.Id;
            int count = _c.Profile.Masks.Count(m => m.GroupId == id);
            var eye = new CheckBox { Style = (Style)FindResource("IconToggle"), IsChecked = g.Visible, ToolTip = "Show or hide every cut-out in this group",
                Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 15, Text = g.Visible ? "" : "" } };
            var lk = new CheckBox { Style = (Style)FindResource("IconToggle"), IsChecked = g.Locked, ToolTip = "Lock every cut-out in this group",
                Content = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 15, Text = g.Locked ? "" : "" } };
            var del = new Button { Style = (Style)FindResource("Small"), Content = "Remove", Margin = new Thickness(4, 0, 0, 0), ToolTip = "Removes the group. Its cut-outs are kept." };
            eye.Click += (_, _) => _c.UpdateGroups(_c.Profile.Groups.Select(x => x.Id == id ? x with { Visible = !x.Visible } : x).ToList());
            lk.Click += (_, _) => _c.UpdateGroups(_c.Profile.Groups.Select(x => x.Id == id ? x with { Locked = !x.Locked } : x).ToList());
            del.Click += (_, _) => _c.UpdateGroups(_c.Profile.Groups.Where(x => x.Id != id).ToList(),
                _c.Profile.Masks.Select(m => m.GroupId == id ? m with { GroupId = null } : m).ToList());
            var row = new DockPanel();
            foreach (var el in new UIElement[] { del, eye, lk }) { DockPanel.SetDock(el, Dock.Right); row.Children.Add(el); }
            row.Children.Add(new TextBlock { Text = $"{g.Name} ({count})", VerticalAlignment = VerticalAlignment.Center });
            GroupList.Items.Add(row);
        }
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        var name = NewGroupName.Text.Trim();
        if (name.Length == 0) name = $"Group {_c.Profile.Groups.Count + 1}";
        _c.UpdateGroups(_c.Profile.Groups.Append(new MaskGroup { Name = name }).ToList());
        NewGroupName.Text = "";
    }

    // ------------------------------------------------------------ commands

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string t } && Editor != null && Enum.TryParse<EditorTool>(t, out var tool))
        {
            Editor.SetTool(tool);
            Editor.Focus();
        }
    }

    private void OnPageKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || Keyboard.Modifiers != ModifierKeys.None || ModeContent.IsChecked == true) return;
        RadioButton? rb = e.Key switch { Key.V => ToolSelect, Key.R => ToolRect, Key.E => ToolEllipse, Key.P => ToolPolygon, Key.F => ToolFreehand, _ => null };
        if (rb != null) { rb.IsChecked = true; e.Handled = true; }
    }

    private void DisplayCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || DisplayCombo.SelectedItem is not DisplayInfo d) return;
        if (_c.TargetDisplay?.GdiName == d.GdiName && _c.TargetDisplay?.DevicePath == d.DevicePath) return;
        _c.SelectDisplay(d);
    }

    private void Identify_Click(object sender, RoutedEventArgs e)
    {
        int i = 1;
        foreach (var d in _c.Displays.Current) new IdentifyWindow(d, i++).Show();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _c.Displays.Refresh();

    private void LivePreview_Changed(object sender, RoutedEventArgs e)
    {
        if (_preview == null) return;
        if (LivePreview.IsChecked == true && _visible) _preview.Start(_c.TargetDisplay);
        else { _preview.Stop(); Editor.SetPreview(null); }
        BuildSteps();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => _c.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => _c.Redo();
    private void Duplicate_Click(object sender, RoutedEventArgs e) => Editor.DuplicateSelected();

    // ------------------------------------------------------------ cut-out order (list shows top-most first)

    private void MaskForward_Click(object sender, RoutedEventArgs e) { if (SelectedMask is { } m) MoveMaskTo(m.Id, _c.Profile.Masks.ToList().FindIndex(x => x.Id == m.Id) + 1); }
    private void MaskBackward_Click(object sender, RoutedEventArgs e) { if (SelectedMask is { } m) MoveMaskTo(m.Id, _c.Profile.Masks.ToList().FindIndex(x => x.Id == m.Id) - 1); }

    /// <summary>Moves a cut-out to a new position in the drawing order (0 = bottom). One undo step.</summary>
    private void MoveMaskTo(Guid id, int index)
    {
        var list = _c.Profile.Masks.ToList();
        int i = list.FindIndex(x => x.Id == id);
        if (i < 0) return;
        index = Math.Clamp(index, 0, list.Count - 1);
        if (index == i) return;
        var m = list[i];
        list.RemoveAt(i); list.Insert(index, m);
        _c.UpdateMasks(_ => list);
        Editor.Select(id);
    }

    private Point _dragStart;
    private Guid? _dragId;

    private void MaskList_PreviewDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(MaskList);
        _dragId = ItemAt(e.OriginalSource as DependencyObject)?.Tag as Guid?;
        if (e.OriginalSource is DependencyObject d && FindParent<CheckBox>(d) != null) _dragId = null;   // eye/lock buttons
    }

    private void MaskList_PreviewMove(object sender, MouseEventArgs e)
    {
        if (_dragId is not Guid id || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(MaskList);
        if (Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragId = null;
        DragDrop.DoDragDrop(MaskList, new DataObject(typeof(Guid), id), DragDropEffects.Move);
    }

    private void MaskList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(Guid)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void MaskList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(Guid)) is not Guid id) return;
        var target = ItemAt(e.OriginalSource as DependencyObject);
        int n = _c.Profile.Masks.Count;
        // Row r in the list (top-most first) is order index n-1-r. Dropping on empty space = bottom of the list.
        int row = target != null ? MaskList.Items.IndexOf(target) : n - 1;
        MoveMaskTo(id, n - 1 - row);
        e.Handled = true;
    }

    private ListBoxItem? ItemAt(DependencyObject? d) => d == null ? null : FindParent<ListBoxItem>(d);

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var x = d; x != null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is T t) return t;
        return null;
    }
    private void Delete_Click(object sender, RoutedEventArgs e) => Editor.DeleteSelected();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(Window.GetWindow(this)!, $"Remove all {_c.Profile.Masks.Count} cut-outs from \"{_c.Profile.Name}\"?\n\nYou can undo this with Ctrl+Z.",
            "Remove all cut-outs", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r == MessageBoxResult.Yes) _c.UpdateMasks(_ => Array.Empty<Mask>());
    }
}
