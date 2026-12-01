using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BubbyBeam.App.Projection;
using BubbyBeam.App.Services;

namespace BubbyBeam.App.UI.Pages;

public sealed class ProfilesPage : UserControl, IPage, IDisposable
{
    private readonly ProjectionController _c;
    private readonly ListBox _list = new() { MinHeight = 160, MaxHeight = 420 };
    private readonly TextBox _name = new() { Margin = new Thickness(0, 0, 8, 8), MinWidth = 260 };
    private readonly TextBlock _current = Ui.Text("");

    public ProfilesPage(ProjectionController c)
    {
        _c = c;
        System.Windows.Automation.AutomationProperties.SetName(_name, "New profile name");
        System.Windows.Automation.AutomationProperties.SetName(_list, "Saved profiles");
        Content = Ui.PageRoot(
            Ui.H1("Profiles"),
            Ui.Muted("A setup remembers your projector and all its cut-outs. Make one per room or arrangement. Changes are saved automatically."),
            Ui.Card(Ui.Label("Current setup"), _current,
                Ui.Row(new TextBlock { Text = "Rename to", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 8) }, _name,
                    Ui.Button("Rename", (_, _) => Try(() => _c.RenameProfile(_name.Text)), "Small"),
                    Ui.Button("Duplicate", (_, _) => Try(_c.DuplicateProfile), "Small", "Makes a copy you can change without touching this one."),
                    Ui.Button("Save now", (_, _) => _c.SaveNow(), "Small"))),
            Ui.Card(Ui.Label("All setups"), _list,
                Ui.Row(
                    Ui.Button("Open selected", (_, _) => OpenSelected(), "Primary"),
                    Ui.Button("New empty setup", (_, _) => Try(() => _c.NewProfile("My Setup"))),
                    Ui.Button("Delete selected…", (_, _) => DeleteSelected(), "DangerButton"),
                    Ui.Button("Show files", (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Profiles}\"") { UseShellExecute = true }),
                        null, "Opens the folder with your saved setups (JSON files).")))
        );
        _list.MouseDoubleClick += (_, _) => OpenSelected();
        _c.StateChanged += Refresh;
        Refresh(this, EventArgs.Empty);
    }

    public void OnShown() => Refresh(this, EventArgs.Empty);
    public void OnHidden() { }

    private void Refresh(object? sender, EventArgs e)
    {
        _current.Text = $"{_c.Profile.Name} — {_c.Profile.Masks.Count} cut-outs{(_c.HasUnsavedChanges ? " (saving…)" : " (saved)")}";
        if (!_name.IsKeyboardFocused) _name.Text = _c.Profile.Name;
        var names = _c.Profiles.ListNames();
        if (!names.SequenceEqual(_list.Items.Cast<string>()))
        {
            _list.Items.Clear();
            foreach (var n in names) _list.Items.Add(n);
        }
        _list.SelectedItem = _c.Profile.Name;
    }

    private void OpenSelected()
    {
        if (_list.SelectedItem is string n && n != _c.Profile.Name) Try(() => _c.LoadProfile(n));
    }

    private void DeleteSelected()
    {
        if (_list.SelectedItem is not string n) return;
        if (MessageBox.Show(Window.GetWindow(this)!, $"Delete the setup \"{n}\" and its cut-outs?\n\nThis cannot be undone.", "Delete setup",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            Try(() => _c.DeleteProfile(n));
    }

    private void Try(Action a)
    {
        try { a(); }
        catch (Exception ex)
        {
            Log.Warn($"Profile action failed: {ex.Message}");
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "BubbyBeam", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    public void Dispose() => _c.StateChanged -= Refresh;
}
