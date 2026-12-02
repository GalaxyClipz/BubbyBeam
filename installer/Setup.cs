// BubbyBeam Setup / Uninstall. Built with the C# compiler that ships with Windows (.NET Framework 4.x), so the
// installer needs nothing extra. Per-user install: no administrator rights, no services, no drivers.
//
//   Setup.exe      — has the app zip embedded ("payload.zip"); installs to %LocalAppData%\Programs\BubbyBeam,
//                    adds a Start-menu shortcut (desktop optional) and an entry in Settings › Apps for uninstalling.
//   Uninstall.exe  — same code without the payload; removes exactly what Setup added. Settings/profiles are kept
//                    unless you tick the box.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("BubbyBeam Setup")]
[assembly: AssemblyProduct("BubbyBeam")]

static class Setup
{
    const string AppName = "BubbyBeam";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BubbyBeam";
    static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
    static readonly string StartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
    static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            if (args.Length >= 2 && args[0] == "/uninstall-now")
                return UninstallNow(args[1], Array.IndexOf(args, "/purge") >= 2, Array.IndexOf(args, "/quiet") >= 2);
            bool silent = Array.IndexOf(args, "/silent") >= 0;
            using (var payload = Resource("payload.zip"))
            {
                if (payload == null) return AskUninstall();
            }
            // Silent (updates): keep the desktop shortcut the user already has, add none otherwise.
            if (silent) { Install(true, File.Exists(DesktopLink), null); return 0; }
            Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Setup failed: " + ex.Message, AppName + " Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

    static string Version()
    {
        using (var s = Resource("version.txt"))
            return s == null ? "" : new StreamReader(s).ReadToEnd().Trim();
    }

    /// <summary>Closes a running BubbyBeam politely (--shutdown), then waits.</summary>
    static void CloseRunningApp()
    {
        var running = Process.GetProcessesByName(AppName);
        if (running.Length == 0) return;
        foreach (var p in running)
        {
            try
            {
                var exe = p.MainModule.FileName;
                Process.Start(new ProcessStartInfo(exe, "--shutdown") { UseShellExecute = false, CreateNoWindow = true });
                break;
            }
            catch { }
        }
        foreach (var p in running)
        {
            try { if (!p.WaitForExit(8000)) { p.Kill(); p.WaitForExit(3000); } } catch { }
        }
    }

    public static void Install(bool startMenu, bool desktop, Action<int, string> progress)
    {
        progress = progress ?? ((a, b) => { });
        progress(5, "Closing BubbyBeam if it is running…");
        CloseRunningApp();
        Directory.CreateDirectory(InstallDir);
        // Remove the previous version's program files (never the settings/profiles, which live in DataDir).
        foreach (var f in Directory.GetFiles(InstallDir)) TryDelete(f);
        foreach (var d in Directory.GetDirectories(InstallDir)) { try { Directory.Delete(d, true); } catch { } }

        progress(15, "Copying files…");
        using (var s = Resource("payload.zip"))
        using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
        {
            int i = 0, n = zip.Entries.Count;
            foreach (var e in zip.Entries)
            {
                var dest = Path.GetFullPath(Path.Combine(InstallDir, e.FullName));
                if (!dest.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase)) continue;   // never write outside
                if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(dest); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                e.ExtractToFile(dest, true);
                progress(15 + 70 * ++i / Math.Max(1, n), "Copying " + e.Name + "…");
            }
        }
        using (var u = Resource("Uninstall.exe"))
            if (u != null) using (var f = File.Create(Path.Combine(InstallDir, "Uninstall.exe"))) u.CopyTo(f);

        progress(90, "Adding shortcuts…");
        string exe = Path.Combine(InstallDir, AppName + ".exe");
        if (startMenu) Shortcut(StartMenuLink, exe); else TryDelete(StartMenuLink);
        if (desktop) Shortcut(DesktopLink, exe); else TryDelete(DesktopLink);

        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version());
            k.SetValue("Publisher", AppName);
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", "\"" + Path.Combine(InstallDir, "Uninstall.exe") + "\"");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            long kb = 0;
            foreach (var f in Directory.GetFiles(InstallDir, "*", SearchOption.AllDirectories)) kb += new FileInfo(f).Length / 1024;
            k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
        }
        // If "start with Windows" was on for an older copy elsewhere, point it at the installed one.
        using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            if (run != null && run.GetValue(AppName) != null) run.SetValue(AppName, "\"" + exe + "\" --tray");
        progress(100, "Done.");
    }

    static void Shortcut(string link, string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(type);
        object sc = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
        var st = sc.GetType();
        st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
        st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
        st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
        st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Projection mapping and wall illusions" });
        st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
    }

    static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    static int AskUninstall()
    {
        using (var f = new Form { Text = AppName + " Uninstall", Width = 460, Height = 210, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, Font = new Font("Segoe UI", 10) })
        {
            var lbl = new Label { Text = "Remove BubbyBeam from this PC?\nThe program, its shortcuts and its Apps entry are removed.", Left = 16, Top = 14, Width = 420, Height = 48 };
            var purge = new CheckBox { Text = "Also delete my profiles and settings", Left = 16, Top = 70, Width = 400 };
            var ok = new Button { Text = "Uninstall", Left = 228, Top = 116, Width = 100, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 336, Top = 116, Width = 90, DialogResult = DialogResult.Cancel };
            f.Controls.AddRange(new Control[] { lbl, purge, ok, cancel });
            f.AcceptButton = ok; f.CancelButton = cancel;
            if (f.ShowDialog() != DialogResult.OK) return 0;
            if (purge.Checked && MessageBox.Show("This permanently deletes your profiles, pictures, backups and settings in\n" + DataDir +
                    "\n\nThey cannot be brought back. Delete them?", AppName + " Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                purge.Checked = false;
            // Run from a temp copy so the install folder (with this exe in it) can be deleted.
            string tmp = Path.Combine(Path.GetTempPath(), "BubbyBeam-uninstall.exe");
            File.Copy(Assembly.GetExecutingAssembly().Location, tmp, true);
            Process.Start(tmp, "/uninstall-now \"" + InstallDir + "\"" + (purge.Checked ? " /purge" : ""));
            return 0;
        }
    }

    static int UninstallNow(string dir, bool purge, bool quiet)
    {
        CloseRunningApp();
        Thread.Sleep(500);
        bool ours = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar).Equals(InstallDir, StringComparison.OrdinalIgnoreCase);
        if (ours)
            for (int i = 0; i < 10 && Directory.Exists(dir); i++) { try { Directory.Delete(dir, true); } catch { Thread.Sleep(600); } }
        bool leftOver = ours && Directory.Exists(dir);
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            if (run != null && run.GetValue(AppName) != null) run.DeleteValue(AppName, false);
        if (purge) { try { Directory.Delete(DataDir, true); } catch { } }
        else
        {
            // Only throw away what BubbyBeam rebuilds by itself; profiles, pictures, backups, settings and logs stay.
            string cache = Path.Combine(DataDir, "cache");
            for (int i = 0; i < 5 && Directory.Exists(cache); i++) { try { Directory.Delete(cache, true); } catch { Thread.Sleep(500); } }
            TryDelete(Path.Combine(DataDir, "running.json"));
        }
        // When run from the temp copy, remove that copy a few seconds after this exits.
        string self = Assembly.GetExecutingAssembly().Location;
        if (self.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            try { Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 4 127.0.0.1 >nul & del /f /q \"" + self + "\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }); } catch { }
        string msg = "BubbyBeam was removed." + (purge ? "" : "\nYour profiles and settings were kept in " + DataDir + ".");
        if (leftOver) msg += "\n\nSome files in " + dir + " were in use and could not be removed. Restart the PC and delete that folder.";
        if (!quiet) MessageBox.Show(msg, AppName + " Uninstall", MessageBoxButtons.OK, leftOver ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        return leftOver ? 2 : 0;
    }

    sealed class SetupForm : Form
    {
        readonly CheckBox _start = new CheckBox { Text = "Start-menu shortcut", Checked = true, Left = 20, Top = 104, Width = 300 };
        readonly CheckBox _desk = new CheckBox { Text = "Desktop shortcut", Checked = true, Left = 20, Top = 130, Width = 300 };
        readonly CheckBox _run = new CheckBox { Text = "Start BubbyBeam when done", Checked = true, Left = 20, Top = 156, Width = 300 };
        readonly ProgressBar _bar = new ProgressBar { Left = 20, Top = 192, Width = 444, Height = 16 };
        readonly Label _status = new Label { Left = 20, Top = 212, Width = 444, Height = 22, ForeColor = Color.FromArgb(150, 160, 185) };
        readonly Button _go = new Button { Text = "Install", Left = 266, Top = 240, Width = 100, Height = 32, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(63, 216, 255), ForeColor = Color.Black };
        readonly Button _cancel = new Button { Text = "Cancel", Left = 374, Top = 240, Width = 90, Height = 32, FlatStyle = FlatStyle.Flat };

        public SetupForm()
        {
            Text = "BubbyBeam " + Version() + " Setup";
            Width = 500; Height = 330; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(14, 18, 32); ForeColor = Color.White; Font = new Font("Segoe UI", 10);
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }
            var title = new Label { Text = "BubbyBeam " + Version(), Left = 18, Top = 14, Width = 440, Height = 34, Font = new Font("Segoe UI Semibold", 16) };
            var info = new Label
            {
                Text = "Installs for you only (no admin needed) into:\n" + InstallDir + "\nYour profiles and settings are kept.",
                Left = 20, Top = 50, Width = 450, Height = 52, ForeColor = Color.FromArgb(170, 180, 205), Font = new Font("Segoe UI", 9),
            };
            _cancel.ForeColor = Color.White;
            Controls.AddRange(new Control[] { title, info, _start, _desk, _run, _bar, _status, _go, _cancel });
            AcceptButton = _go; CancelButton = _cancel;
            _cancel.Click += (s, e) => Close();
            _go.Click += (s, e) => Go();
        }

        void Go()
        {
            _go.Enabled = _cancel.Enabled = _start.Enabled = _desk.Enabled = _run.Enabled = false;
            bool sm = _start.Checked, dk = _desk.Checked, run = _run.Checked;
            var t = new Thread(() =>
            {
                try
                {
                    Install(sm, dk, (p, msg) => BeginInvoke((Action)(() => { _bar.Value = Math.Min(100, p); _status.Text = msg; })));
                    BeginInvoke((Action)(() =>
                    {
                        if (run) Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, AppName + ".exe")) { WorkingDirectory = InstallDir });
                        _status.Text = "Installed. You can find BubbyBeam in the Start menu.";
                        _cancel.Text = "Close"; _cancel.Enabled = true; CancelButton = _cancel; _cancel.Focus();
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke((Action)(() =>
                    {
                        _status.Text = "Failed: " + ex.Message;
                        MessageBox.Show(this, "Setup failed: " + ex.Message + "\n\nIf BubbyBeam is still open, close it and try again.", "BubbyBeam Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        _go.Enabled = _cancel.Enabled = true;
                    }));
                }
            }) { IsBackground = true };
            t.Start();
        }
    }
}
