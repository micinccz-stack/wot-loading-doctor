// The load timer (a small mod inside the game) and the window that shows what it measured.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

class Part { public string Kind, Name; public double Ms; }

static class LoadTimer
{
    static string Dir(string root) { return Path.Combine(root, "mods", "configs", "load_timer"); }
    public static string ResultFile(string root) { return Path.Combine(Dir(root), "last_start.txt"); }
    static string DelayFile(string root) { return Path.Combine(Dir(root), "delay.txt"); }

    static string Target(string root)
    {
        string v = Game.Mods(root).Version;
        return v == "" ? null : Path.Combine(root, "mods", v, Game.TimerFile);
    }

    public static bool Installed(string root) { string t = Target(root); return t != null && File.Exists(t); }

    public static void Install(string root)
    {
        string t = Target(root);
        if (t == null) throw new IOException("The game version could not be read from paths.xml.");
        if (ModSwitch.IsOff(root)) throw new IOException("Mods are switched off. Switch them on first.");
        Directory.CreateDirectory(Path.GetDirectoryName(t));
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Game.TimerFile))
        using (FileStream f = File.Create(t)) s.CopyTo(f);
    }

    public static void Remove(string root) { if (Installed(root)) File.Delete(Target(root)); }

    public static List<string> Delayed(string root)
    {
        return File.Exists(DelayFile(root)) ? File.ReadAllLines(DelayFile(root)).Select(l => l.Trim().ToLowerInvariant()).Where(l => l.StartsWith("mod_")).Distinct().ToList() : new List<string>();
    }

    public static void SetDelayed(string root, IEnumerable<string> names)
    {
        Directory.CreateDirectory(Dir(root));
        File.WriteAllLines(DelayFile(root), new string[] { "# Mods loaded after the garage is ready" }.Concat(names), new UTF8Encoding(false));
    }

    // Load and init time of one mod are added together.
    public static List<Part> Read(string root, out bool finished, out string last)
    {
        finished = false; last = "";
        List<Part> parts = new List<Part>();
        foreach (string line in File.ReadAllLines(ResultFile(root), Encoding.UTF8))
        {
            string[] p = line.Split('\t');
            if (p[0] == "finished" && p.Length == 2) finished = p[1] == "1";
            if (p[0] == "last" && p.Length == 2) last = p[1];
            double ms;
            if (p.Length != 3 || !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ms)) continue;
            string name = p[0] == "mod" ? p[2].Replace(" (load)", "").Replace(" (init)", "") : p[2];
            Part same = parts.FirstOrDefault(x => x.Kind == p[0] && x.Name == name);
            if (same != null && p[0] == "mod") same.Ms += ms;
            else parts.Add(new Part { Kind = p[0], Name = name, Ms = ms });
        }
        return parts.OrderByDescending(x => x.Ms).ToList();
    }
}

class TimesForm : Form
{
    readonly ListView game = List(false), mods = List(true);
    readonly string root;

    static ListView List(bool boxes)
    {
        ListView v = new ListView();
        v.View = View.Details; v.FullRowSelect = true; v.CheckBoxes = boxes; v.Dock = DockStyle.Fill; v.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        v.BackColor = Ui.Panel; v.ForeColor = Ui.Text; v.BorderStyle = BorderStyle.None; v.MultiSelect = false;
        v.Columns.Add(boxes ? "Mod (tick to load it after the garage)" : "Part of the game", Ui.Px(430));
        v.Columns.Add("Time", Ui.Px(110), HorizontalAlignment.Right);
        v.Columns.Add("", Ui.Px(170));
        return v;
    }

    static string Ms(double ms) { return ms.ToString("#,0", CultureInfo.InvariantCulture) + " ms"; }

    static void Row(ListView v, string name, string time, string note, double ms)
    {
        ListViewItem i = new ListViewItem(new string[] { name, time, note });
        i.ForeColor = ms >= 3000 ? Ui.Red : ms >= 500 ? Ui.Yellow : Ui.Text;
        v.Items.Add(i);
    }

    public TimesForm(string gameRoot)
    {
        root = gameRoot;
        Ui.Style(this, "Load times", 780, 700);
        bool finished; string last;
        List<Part> parts = LoadTimer.Read(root, out finished, out last);
        Part total = parts.FirstOrDefault(p => p.Kind == "total");
        double modMs = parts.Where(p => p.Kind == "mod").Sum(p => p.Ms);
        string head = finished && total != null ? "Login to garage: " + Ms(total.Ms) + ".   Mods at game start: " + Ms(modMs) + "."
            : "This start did not reach the garage. Last stage seen: " + (last == "" ? "before login" : last.Replace('_', ' ').ToLowerInvariant()) + ".";
        Label title = Ui.Label(head, 12, finished ? Ui.Text : Ui.Yellow, true);
        Label when = Ui.Label("Measured " + File.GetLastWriteTime(LoadTimer.ResultFile(root)).ToString("yyyy-MM-dd HH:mm") + ". Longest first. Stages and steps overlap, so they do not add up to the total.", 9, Ui.Dim);

        foreach (Part p in parts.Where(p => p.Kind == "stage" || p.Kind == "step")) Row(game, p.Name, Ms(p.Ms), p.Kind == "stage" ? "Garage stage" : "Account step", p.Ms);
        List<string> delayed = LoadTimer.Delayed(root);
        foreach (Part p in parts.Where(p => p.Kind == "mod" || p.Kind == "delayed" || p.Kind == "early"))
            Row(mods, p.Name, p.Kind == "early" ? "not measured" : Ms(p.Ms), p.Kind == "delayed" ? "Loaded after garage" : "", p.Ms);
        foreach (string d in delayed.Where(d => !parts.Any(p => p.Name == d))) Row(mods, d, "-", "Not seen last time", 0);
        foreach (ListViewItem i in mods.Items) i.Checked = delayed.Contains(i.Text);

        Label info = Ui.Label("Only mods can be delayed. The game's own steps each need the one before, so delaying them would break the login.\nA delayed mod may not work properly. If something is wrong, untick it. Try the slowest one first.", 9, Ui.Dim);
        Button save = Ui.Button("Save delayed mods", true, delegate
        {
            try { LoadTimer.SetDelayed(root, mods.CheckedItems.Cast<ListViewItem>().Select(i => i.Text)); Close(); }
            catch (Exception e) { MessageBox.Show(this, "Could not save: " + e.Message, Text); }
        });
        save.Enabled = mods.Items.Count > 0;
        Button open = Ui.Button("Open as text", false, delegate { System.Diagnostics.Process.Start("notepad.exe", "\"" + LoadTimer.ResultFile(root) + "\""); });
        TableLayoutPanel lists = new TableLayoutPanel();
        lists.Dock = DockStyle.Fill; lists.ColumnCount = 1; lists.RowCount = 2;
        lists.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); lists.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        lists.Controls.Add(game, 0, 0); lists.Controls.Add(mods, 0, 1);
        Controls.Add(Ui.Stack(2, title, when, lists, info, Ui.Flow(save, open)));
    }
}
