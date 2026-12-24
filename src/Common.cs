// Shared by both apps: finding the game, reading Windows information, and the dark look.
// Kept to C# 5 so the compiler that ships with Windows can build it (build.bat).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

class Row : Dictionary<string, object>
{
    public string S(string k) { object v; return TryGetValue(k, out v) && v != null ? v.ToString().Trim() : ""; }
    public double? D(string k)
    {
        object v;
        if (!TryGetValue(k, out v) || v == null) return null;
        try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return null; }
    }
}

static class Win
{
    public static List<Row> Query(string wql, string scope = @"root\cimv2")
    {
        List<Row> rows = new List<Row>();
        try
        {
            EnumerationOptions opt = new EnumerationOptions();
            opt.Timeout = TimeSpan.FromSeconds(15);
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), opt))
            using (ManagementObjectCollection all = s.Get())
                foreach (ManagementBaseObject o in all)
                    using (o)
                    {
                        Row r = new Row();
                        foreach (PropertyData p in o.Properties) r[p.Name] = p.Value;
                        rows.Add(r);
                    }
        }
        catch (Exception) { }   // a missing counter or class must not stop the check
        return rows;
    }

    public static Row First(string wql) { return Query(wql).FirstOrDefault() ?? new Row(); }

    public static Row Memory()
    {
        return First("SELECT Caption,BuildNumber,TotalVisibleMemorySize,FreePhysicalMemory,FreeVirtualMemory FROM Win32_OperatingSystem");
    }

    // "HDD", "SSD" or "" when Windows does not say
    public static string DriveKind(string path)
    {
        try
        {
            char letter = char.ToUpperInvariant(Path.GetPathRoot(path)[0]);
            const string st = @"root\Microsoft\Windows\Storage";
            foreach (Row p in Query("SELECT DiskNumber,DriveLetter FROM MSFT_Partition", st))
            {
                string l = p.S("DriveLetter");
                if (l.Length != 1 || char.ToUpperInvariant(l[0]) != letter) continue;
                foreach (Row d in Query("SELECT DeviceId,MediaType FROM MSFT_PhysicalDisk", st))
                    if (d.S("DeviceId") == p.S("DiskNumber"))
                        return d.S("MediaType") == "3" ? "HDD" : d.S("MediaType") == "4" ? "SSD" : "";
            }
        }
        catch (Exception) { }
        return "";
    }
}

class ModInfo
{
    public string Version = "";
    public List<string> Folders = new List<string>();
    public List<FileInfo> Files = new List<FileInfo>();
}

static class Game
{
    public const string Exe = "WorldOfTanks.exe", TimerFile = "load_timer.wotmod";

    // The small starter and the real client share one name; the client is the bigger one.
    public static Row Running()
    {
        return Win.Query("SELECT ProcessId,ExecutablePath,WorkingSetSize,KernelModeTime,UserModeTime,ReadTransferCount FROM Win32_Process WHERE Name='" + Exe + "'")
            .OrderByDescending(r => r.D("WorkingSetSize") ?? 0).FirstOrDefault();
    }

    public static string RootOf(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        string dir = Path.GetDirectoryName(exePath);
        return Regex.IsMatch(Path.GetFileName(dir), "^win(32|64)$", RegexOptions.IgnoreCase) ? Path.GetDirectoryName(dir) : dir;
    }

    public static bool IsRoot(string dir)
    {
        try { return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, Exe)); } catch (ArgumentException) { return false; }
    }

    static IEnumerable<string> SubDirs(string dir, string pattern)
    {
        try { return Directory.GetDirectories(dir, pattern); } catch (Exception) { return new string[0]; }
    }

    public static List<string> FindFolders()
    {
        List<string> c = new List<string>();
        foreach (RegistryHive hive in new RegistryHive[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (RegistryView view in new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 })
                try
                {
                    using (RegistryKey b = RegistryKey.OpenBaseKey(hive, view))
                    using (RegistryKey u = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        if (u != null)
                            foreach (string n in u.GetSubKeyNames())
                                using (RegistryKey k = u.OpenSubKey(n))
                                    if (k != null && (k.GetValue("DisplayName") as string ?? "").StartsWith("World of Tanks", StringComparison.OrdinalIgnoreCase))
                                        c.Add((k.GetValue("InstallLocation") as string ?? "").Trim('"'));
                }
                catch (Exception) { }
        try
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam != null)
            {
                List<string> libs = new List<string>();
                libs.Add(steam);
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"")) libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                foreach (string l in libs)
                {
                    string s = Path.Combine(l, "steamapps", "common", "World of Tanks");
                    c.Add(s);
                    c.AddRange(SubDirs(s, "*"));
                }
            }
        }
        catch (Exception) { }
        foreach (DriveInfo d in DriveInfo.GetDrives())
            if (d.DriveType == DriveType.Fixed && d.IsReady)
                foreach (string p in new string[] { "Games", "Program Files", "Program Files (x86)", "" })
                    c.AddRange(SubDirs(Path.Combine(d.Name, p), "World_of_Tanks*"));
        return c.Where(IsRoot).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ModInfo Mods(string root)
    {
        ModInfo m = new ModInfo();
        try
        {
            string px = Path.Combine(root, "paths.xml");
            if (File.Exists(px)) m.Version = Regex.Match(File.ReadAllText(px), @"(?<!_)mods[\\/](\d+(\.\d+)+)").Groups[1].Value;
            foreach (string kind in new string[] { "mods", "res_mods" })
                foreach (string d in SubDirs(Path.Combine(root, kind), "*"))
                {
                    string name = Path.GetFileName(d);
                    // the game ignores folders of other versions
                    if (!Regex.IsMatch(name, @"^\d+(\.\d+)+$") || (m.Version != "" && name != m.Version)) continue;
                    m.Folders.Add(d);
                    m.Files.AddRange(new DirectoryInfo(d).GetFiles("*", SearchOption.AllDirectories)
                        .Where(f => !f.Name.StartsWith("readme", StringComparison.OrdinalIgnoreCase) && f.Name != TimerFile));   // our own timer is not worth reporting
                }
        }
        catch (Exception) { }
        return m;
    }
}

static class Ui
{
    public static readonly Color Back = Color.FromArgb(24, 26, 30), Panel = Color.FromArgb(36, 39, 45), Text = Color.FromArgb(235, 235, 235),
        Dim = Color.FromArgb(165, 170, 178), Accent = Color.FromArgb(242, 140, 40), Red = Color.FromArgb(240, 95, 85),
        Yellow = Color.FromArgb(240, 195, 70), Green = Color.FromArgb(110, 200, 120);
    static float scale = 1;

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    public static void Init()
    {
        try { SetProcessDPIAware(); } catch (Exception) { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
    }

    public static int Px(int n) { return (int)Math.Round(n * scale); }

    public static void Style(Form f, string title, int w, int h)
    {
        f.Text = title;
        f.AutoScaleMode = AutoScaleMode.None;
        f.BackColor = Back; f.ForeColor = Text;
        f.Font = new Font("Segoe UI", 10);
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        f.ClientSize = new Size(Math.Min(Px(w), area.Width - Px(40)), Math.Min(Px(h), area.Height - Px(60)));
        f.MinimumSize = new Size(Math.Min(Px(640), area.Width), Math.Min(Px(480), area.Height));
        f.StartPosition = FormStartPosition.CenterScreen;
        f.Padding = new Padding(Px(18), Px(12), Px(18), Px(14));
    }

    public static Label Label(string text, float size, Color color, bool bold = false)
    {
        Label l = new Label();
        l.Text = text; l.AutoSize = true; l.ForeColor = color; l.UseMnemonic = false;
        l.Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
        l.Margin = new Padding(0, 0, 0, Px(4));
        return l;
    }

    public static Button Button(string text, bool primary, EventHandler click)
    {
        Button b = new Button();
        b.Text = text; b.AutoSize = true; b.FlatStyle = FlatStyle.Flat; b.UseMnemonic = false;
        b.Padding = new Padding(Px(10), Px(4), Px(10), Px(4));
        b.Margin = new Padding(0, Px(4), Px(8), Px(4));
        b.BackColor = primary ? Accent : Color.FromArgb(58, 62, 70);
        b.ForeColor = primary ? Color.Black : Text;
        b.FlatAppearance.BorderSize = 0;
        b.Font = new Font("Segoe UI", 10, primary ? FontStyle.Bold : FontStyle.Regular);
        b.Click += click;
        return b;
    }

    public static FlowLayoutPanel Flow(params Control[] items)
    {
        FlowLayoutPanel p = new FlowLayoutPanel();
        p.AutoSize = true; p.AutoSizeMode = AutoSizeMode.GrowAndShrink; p.Dock = DockStyle.Fill; p.Margin = new Padding(0);
        p.Controls.AddRange(items);
        return p;
    }

    // One column; the row given by "fill" takes the remaining height.
    public static TableLayoutPanel Stack(int fill, params Control[] items)
    {
        TableLayoutPanel t = new TableLayoutPanel();
        t.Dock = DockStyle.Fill; t.ColumnCount = 1; t.RowCount = items.Length;
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < items.Length; i++)
        {
            t.RowStyles.Add(i == fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            t.Controls.Add(items[i], 0, i);
        }
        return t;
    }

    public static void Shot(Form f, string file)
    {
        using (Bitmap b = new Bitmap(f.Width, f.Height))
        {
            f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height));
            b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
    }
}

class Card { public string Tag, Title, Why, Fix; public Color Color; }

// Scrolling list of result cards that re-wrap when the window is resized.
class CardList : Panel
{
    readonly List<Card> cards = new List<Card>();
    int builtWidth = -1;

    public CardList() { AutoScroll = true; Dock = DockStyle.Fill; Margin = new Padding(0, Ui.Px(8), 0, Ui.Px(8)); }

    public void Set(IEnumerable<Card> items) { cards.Clear(); cards.AddRange(items); builtWidth = -1; Build(); }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Build(); }

    void Build()
    {
        int w = Width - SystemInformation.VerticalScrollBarWidth - Ui.Px(4);
        if (w < Ui.Px(100) || w == builtWidth) return;
        builtWidth = w;
        SuspendLayout();
        AutoScrollPosition = Point.Empty;
        Control[] old = Controls.Cast<Control>().ToArray();
        Controls.Clear();
        foreach (Control c in old) c.Dispose();
        int y = 0, pad = Ui.Px(12);
        foreach (Card c in cards)
        {
            Panel p = new Panel();
            p.BackColor = Ui.Panel;
            Panel bar = new Panel();
            bar.BackColor = c.Color;
            p.Controls.Add(bar);
            int cy = Ui.Px(9);
            Label[] parts = { Ui.Label(c.Tag, 8, c.Color, true), Ui.Label(c.Title, 11, Ui.Text, true), Ui.Label(c.Why, 9, Ui.Dim), Ui.Label(c.Fix, 10, Ui.Text) };
            foreach (Label l in parts)
            {
                if (string.IsNullOrEmpty(l.Text)) continue;
                l.MaximumSize = new Size(w - 2 * pad, 0);
                l.Location = new Point(pad, cy);
                p.Controls.Add(l);
                cy += l.GetPreferredSize(new Size(w - 2 * pad, 0)).Height + Ui.Px(3);
            }
            p.SetBounds(0, y, w, cy + Ui.Px(6));
            bar.SetBounds(0, 0, Ui.Px(4), p.Height);
            Controls.Add(p);
            y += p.Height + Ui.Px(8);
        }
        ResumeLayout();
    }
}
