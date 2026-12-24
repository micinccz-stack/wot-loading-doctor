// WoT Garage Booster: shortens the way into the garage from outside the game.
//  - reads the files the garage needs into memory (Windows keeps them cached)
//  - can switch all mods off and on again (moves them to a backup folder)
//  - times each start, so you can see whether it helps on this PC
//  - can install the load timer, a small mod that measures each part in ms (Times.cs, mod/load_timer.py)
// It does not modify game files or touch the running game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("WoT Garage Booster")]
[assembly: AssemblyProduct("WoT Garage Booster")]

static class Preload
{
    // Most useful first. Battle maps (01_karelia.pkg ...), tanks and sounds are left out.
    static readonly string[] Wanted = { "scripts", "gui", "misc", "shaders", "hangar", "shared_content", "particles" };

    public static List<FileInfo> Files(string root)
    {
        List<FileInfo> list = new List<FileInfo>();
        DirectoryInfo bin = new DirectoryInfo(Path.Combine(root, "win64"));
        if (bin.Exists) list.AddRange(bin.GetFiles().Where(f => Regex.IsMatch(f.Extension, @"^\.(exe|dll)$", RegexOptions.IgnoreCase)));
        DirectoryInfo pk = new DirectoryInfo(Path.Combine(root, "res", "packages"));
        if (pk.Exists)
        {
            FileInfo[] all = pk.GetFiles("*.pkg");
            foreach (string w in Wanted) list.AddRange(all.Where(f => f.Name.StartsWith(w, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Name));
        }
        return list;
    }

    // Never more than half of the free memory. Less on a hard disk, where reading takes long itself.
    public static long Limit(string kind)
    {
        double free = (Win.Memory().D("FreePhysicalMemory") ?? 0) * 1024;
        return (long)Math.Min(free / 2, (kind == "SSD" ? 4 : 2) * 1073741824.0);
    }

    public static long Run(List<FileInfo> files, long limit, Action<int> progress, Func<bool> cancelled)
    {
        long goal = Math.Max(1, Math.Min(limit, files.Sum(f => f.Length))), done = 0;
        byte[] buf = new byte[4 << 20];
        foreach (FileInfo f in files)
            try
            {
                using (FileStream s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    for (int n; !cancelled() && done < limit && (n = s.Read(buf, 0, (int)Math.Min(buf.Length, limit - done))) > 0; )
                    {
                        done += n;
                        progress((int)Math.Min(100, done * 100 / goal));
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        return done;
    }
}

static class ModSwitch
{
    public const string BackupName = "_mods_off_by_booster";
    static string Backup(string root) { return Path.Combine(root, BackupName); }

    public static bool IsOff(string root)
    {
        return Directory.Exists(Backup(root)) && Directory.GetFiles(Backup(root), "*", SearchOption.AllDirectories).Length > 0;
    }

    static void MoveAll(List<KeyValuePair<string, string>> moves)
    {
        List<KeyValuePair<string, string>> done = new List<KeyValuePair<string, string>>();
        try
        {
            foreach (KeyValuePair<string, string> m in moves)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(m.Value));
                if (Directory.Exists(m.Value)) Directory.Delete(m.Value);   // only succeeds when empty
                Directory.Move(m.Key, m.Value);
                done.Add(m);
                Directory.CreateDirectory(m.Key);                           // the game expects the folder
            }
        }
        catch (Exception)
        {
            // put everything back, so mods are never left half switched
            foreach (KeyValuePair<string, string> m in done)
            {
                if (Directory.Exists(m.Key)) Directory.Delete(m.Key);
                Directory.Move(m.Value, m.Key);
            }
            throw;
        }
    }

    public static void Off(string root)
    {
        if (IsOff(root)) throw new IOException("There is already a backup of mods in " + Backup(root) + ". Switch those back on first.");
        MoveAll(Game.Mods(root).Folders.Select(f => new KeyValuePair<string, string>(f,
            Path.Combine(Backup(root), Path.GetFileName(Path.GetDirectoryName(f)), Path.GetFileName(f)))).ToList());
    }

    public static void On(string root)
    {
        List<KeyValuePair<string, string>> moves = new List<KeyValuePair<string, string>>();
        foreach (string kind in new string[] { "mods", "res_mods" })
        {
            string from = Path.Combine(Backup(root), kind);
            if (!Directory.Exists(from)) continue;
            foreach (string d in Directory.GetDirectories(from))
            {
                string to = Path.Combine(root, kind, Path.GetFileName(d));
                if (Directory.Exists(to) && Directory.GetFileSystemEntries(to).Length > 0)
                    throw new IOException("New files are already in " + to + ". Nothing was moved. Move or delete them first.");
                moves.Add(new KeyValuePair<string, string>(d, to));
            }
        }
        MoveAll(moves);
        // only empty folders are left now
        foreach (string d in Directory.GetDirectories(Backup(root), "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length)) Directory.Delete(d);
        Directory.Delete(Backup(root));
    }
}

class BoosterForm : Form
{
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WoTGarageBooster");
    static readonly string TimesFile = Path.Combine(DataDir, "times.txt");
    readonly Label folder = Ui.Label("", 9, Ui.Dim), status = Ui.Label("Looking for the game...", 11, Ui.Text), clock = Ui.Label("0:00", 26, Ui.Text, true), times = Ui.Label("", 9, Ui.Dim);
    readonly ProgressBar bar = new ProgressBar();
    readonly CardList cards = new CardList();
    readonly Button boost, plain, garage, cancel, change, mods, timerMod, showTimes;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Stopwatch watch = new Stopwatch();
    string root, kind = "";
    bool boosted;
    volatile bool stop;
    readonly string autoShot;

    public BoosterForm(string[] args)
    {
        // --auto SCREENSHOT starts one boosted run by itself; used by the automatic Windows test.
        if (args.Length == 2 && args[0] == "--auto") autoShot = args[1];
        Ui.Style(this, "WoT Garage Booster", 820, 720);
        boost = Ui.Button("Boost and start game", true, delegate { Launch(true); });
        plain = Ui.Button("Start without boost", false, delegate { Launch(false); });
        garage = Ui.Button("I am in the garage", true, delegate { InGarage(); });
        cancel = Ui.Button("Cancel", false, delegate { stop = true; EndRun("Cancelled. Nothing was recorded."); });
        change = Ui.Button("Choose game folder", false, delegate { Pick(); });
        mods = Ui.Button("Switch mods off", false, delegate { ToggleMods(); });
        timerMod = Ui.Button("Install load timer", false, delegate { ToggleTimer(); });
        showTimes = Ui.Button("Show load times", false, delegate { ShowLoadTimes(); });
        garage.Visible = cancel.Visible = timerMod.Enabled = showTimes.Enabled = false;
        boost.Enabled = plain.Enabled = mods.Enabled = false;
        bar.Dock = DockStyle.Fill; bar.Height = Ui.Px(8); bar.Margin = new Padding(0, Ui.Px(4), 0, Ui.Px(8));
        status.Dock = DockStyle.Fill;
        Controls.Add(Ui.Stack(8, Ui.Label("WoT Garage Booster", 18, Ui.Accent, true), folder, status, Ui.Flow(boost, plain, garage, cancel),
            Ui.Flow(timerMod, showTimes, mods, change), clock, bar, times, cards));
        timer.Interval = 250;
        timer.Tick += delegate { clock.Text = Clock(watch.Elapsed.TotalSeconds); };
        ShowTimes();
        Shown += delegate { Background(delegate { string f = Game.FindFolders().FirstOrDefault(); On(delegate { SetRoot(f); }); }); };
    }

    static string Clock(double sec) { return string.Format("{0}:{1:00}", (int)sec / 60, (int)sec % 60); }
    void On(Action a) { try { BeginInvoke(a); } catch (InvalidOperationException) { } }
    void Background(Action a)
    {
        Thread t = new Thread(delegate () { try { a(); } catch (Exception e) { On(delegate { status.Text = "Problem: " + e.Message; }); } });
        t.IsBackground = true;
        t.Start();
    }

    void Pick()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            d.Description = "Choose the folder that contains WorldOfTanks.exe";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            if (Game.IsRoot(d.SelectedPath)) SetRoot(d.SelectedPath);
            else MessageBox.Show(this, "WorldOfTanks.exe is not in that folder.", Text);
        }
    }

    void SetRoot(string dir)
    {
        root = dir;
        folder.Text = root ?? "";
        if (root == null) { status.Text = "The game was not found. Choose the game folder."; return; }
        status.Text = "Checking this PC...";
        Background(delegate
        {
            string k = Win.DriveKind(root);
            Row os = Win.Memory();
            double free = (os.D("FreePhysicalMemory") ?? 0) / 1048576, total = (os.D("TotalVisibleMemorySize") ?? 0) / 1048576;
            ModInfo m = Game.Mods(root);
            bool off = ModSwitch.IsOff(root);
            List<FileInfo> files = Preload.Files(root);
            double gb = Math.Min(files.Sum(f => f.Length), Preload.Limit(k)) / 1073741824.0;
            // Only sizes and names of programs, to show what is worth closing. Nothing is closed.
            string heavy = string.Join(", ", Process.GetProcesses().GroupBy(p => p.ProcessName)
                .Select(g => new { g.Key, MB = g.Sum(p => { try { return p.WorkingSet64; } catch (Exception) { return 0L; } }) / 1048576 })
                .Where(x => x.MB > 500 && !Regex.IsMatch(x.Key, "^(WorldOfTanks|Memory Compression|svchost|explorer|dwm|MsMpEng|vmmem.*|System)$", RegexOptions.IgnoreCase))
                .OrderByDescending(x => x.MB).Take(5).Select(x => x.Key + " " + x.MB + " MB"));

            bool timerOn = LoadTimer.Installed(root), measured = File.Exists(LoadTimer.ResultFile(root));

            List<Card> c = new List<Card>();
            if (!timerOn && !off) c.Add(new Card { Tag = "START HERE", Color = Ui.Accent, Title = "Install the load timer to see what is slow", Why = "A small mod that measures each part of loading in milliseconds.", Fix = "Install it, start the game, go into the garage, then press \"Show load times\". You can also delay slow mods there." });
            if (k == "HDD") c.Add(new Card { Tag = "BIGGEST WIN", Color = Ui.Red, Title = "Move the game to an SSD", Why = "It is on a hard disk now.", Fix = "This helps far more than anything a program can do. Until then, the boost should help most on a PC like this." });
            if (m.Files.Count > 0) c.Add(new Card { Tag = "WORTH TRYING", Color = Ui.Yellow, Title = "Switch mods off", Why = m.Files.Count + " mod files are loaded on every start.", Fix = "Compare the time with and without them. The button above moves them to a backup folder and can put them back." });
            if (off) c.Add(new Card { Tag = "NOTE", Color = Ui.Yellow, Title = "Your mods are switched off", Why = "They are in the folder " + ModSwitch.BackupName + ".", Fix = "Use \"Switch mods on\" to put them back." });
            if (total > 0 && free < 4) c.Add(new Card { Tag = "WORTH TRYING", Color = Ui.Yellow, Title = "Free up memory", Why = string.Format("{0:0.0} of {1:0.0} GB is free.", free, total) + (heavy == "" ? "" : " Biggest programs: " + heavy), Fix = "Close what you do not need before starting the game." });
            if (files.Count == 0) c.Add(new Card { Tag = "NOTE", Color = Ui.Yellow, Title = "No game packages found to load early", Why = "Expected them in res\\packages.", Fix = "The boost can do nothing here. Check that this is the right game folder." });
            else c.Add(new Card { Tag = "BOOST", Color = Ui.Green, Title = string.Format("Up to {0:0.0} GB will be read into memory", gb), Why = "Garage, interface and script files. Battle maps are left out. Drive type: " + (k == "" ? "unknown" : k) + ".",
                Fix = k == "SSD" ? "On an SSD the difference is usually small. It reads while the game starts, so it costs no extra waiting." : "It reads first and then starts the game. The clock includes that time, so the comparison is fair." });
            c.Add(new Card { Tag = "FAIR TEST", Color = Ui.Dim, Title = "Restart the PC before each start you compare", Why = "The second start is always faster, because Windows still has the files in memory.", Fix = "Do one start with boost and one without, each after a restart." });
            On(delegate
            {
                kind = k;
                cards.Set(c);
                mods.Text = off ? "Switch mods on" : "Switch mods off";
                mods.Enabled = off || m.Files.Count > 0;
                timerMod.Text = timerOn ? "Remove load timer" : "Install load timer";
                timerMod.Enabled = !off; showTimes.Enabled = measured;
                boost.Enabled = plain.Enabled = true;
                status.Text = "Ready.";
                if (autoShot != null) Launch(true);
            });
        });
    }

    void ToggleMods()
    {
        if (Game.Running() != null) { MessageBox.Show(this, "Close World of Tanks first.", Text); return; }
        try { if (ModSwitch.IsOff(root)) ModSwitch.On(root); else ModSwitch.Off(root); }
        catch (Exception e) { MessageBox.Show(this, "Could not switch the mods: " + e.Message, Text); }
        SetRoot(root);
    }

    void ToggleTimer()
    {
        if (Game.Running() != null) { MessageBox.Show(this, "Close World of Tanks first.", Text); return; }
        try
        {
            if (!LoadTimer.Installed(root)) LoadTimer.Install(root);
            else if (LoadTimer.Delayed(root).Count == 0 || MessageBox.Show(this, "Without the load timer your delayed mods load at the normal time again. Remove it?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes) LoadTimer.Remove(root);
        }
        catch (Exception e) { MessageBox.Show(this, "Could not change the load timer: " + e.Message, Text); }
        SetRoot(root);
    }

    void ShowLoadTimes()
    {
        try { using (TimesForm f = new TimesForm(root)) f.ShowDialog(this); }
        catch (Exception e) { MessageBox.Show(this, "Could not read the load times: " + e.Message, Text); }
    }

    void Launch(bool useBoost)
    {
        if (Game.Running() != null) { status.Text = "World of Tanks is already running. Close it first."; return; }
        boosted = useBoost; stop = false;
        boost.Visible = plain.Visible = false; cancel.Visible = true;
        mods.Enabled = change.Enabled = timerMod.Enabled = false;
        bar.Value = 0;
        watch.Restart(); timer.Start();
        string dir = root;
        bool first = useBoost && kind != "SSD";     // on a hard disk two readers at once slow each other down
        status.Text = first ? "Reading garage files into memory..." : "Starting the game...";
        Background(delegate
        {
            if (!first) On(delegate { StartGame(dir); });
            if (useBoost)
            {
                int last = -1;
                Preload.Run(Preload.Files(dir), Preload.Limit(kind), p => { if (p != last) { last = p; On(delegate { bar.Value = p; }); } }, () => stop);
            }
            if (first) On(delegate { StartGame(dir); });
        });
    }

    void StartGame(string dir)
    {
        if (stop) return;
        try
        {
            ProcessStartInfo i = new ProcessStartInfo(Path.Combine(dir, Game.Exe));
            i.WorkingDirectory = dir;
            i.UseShellExecute = true;
            using (Process.Start(i)) { }
        }
        catch (Exception e) { stop = true; EndRun("Could not start the game: " + e.Message); if (autoShot != null) { Environment.ExitCode = 1; Close(); } return; }
        garage.Visible = true;
        status.Text = "The game is starting. Press \"I am in the garage\" as soon as you see your tanks.";
        if (autoShot != null)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 5000;
            t.Tick += delegate { t.Stop(); InGarage(); Refresh(); Ui.Shot(this, autoShot); Close(); };
            t.Start();
        }
    }

    void InGarage()
    {
        double sec = watch.Elapsed.TotalSeconds;
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(TimesFile, string.Join("|", DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), boosted ? "boost" : "no boost",
                ModSwitch.IsOff(root) ? "mods off" : Game.Mods(root).Files.Count > 0 ? "mods on" : "no mods", ((int)sec).ToString()) + "\r\n");
        }
        catch (Exception) { }
        EndRun("In the garage after " + Clock(sec) + ".");
        clock.Text = Clock(sec);     // the last tick can be a moment behind
        ShowTimes();
    }

    void EndRun(string text)
    {
        watch.Stop(); timer.Stop();
        status.Text = text;
        garage.Visible = cancel.Visible = false;
        boost.Visible = plain.Visible = true;
        mods.Enabled = mods.Text == "Switch mods on" || Game.Mods(root).Files.Count > 0;
        change.Enabled = true;
        timerMod.Enabled = !ModSwitch.IsOff(root);
        showTimes.Enabled = File.Exists(LoadTimer.ResultFile(root));
    }

    void ShowTimes()
    {
        try
        {
            string[] last = File.Exists(TimesFile) ? File.ReadAllLines(TimesFile) : new string[0];
            times.Text = last.Length == 0 ? "No starts timed yet." : "Your last starts:\n" + string.Join("\n", last.Reverse().Take(4)
                .Select(l => l.Split('|')).Where(p => p.Length == 4).Select(p => { int s; int.TryParse(p[3], out s); return Clock(s) + "   " + p[1] + ", " + p[2] + "   (" + p[0] + ")"; }));
        }
        catch (Exception) { times.Text = ""; }
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // --mods off|on FOLDER: the mod switch without a window; used by the automatic Windows test.
        if (args.Length == 3 && args[0] == "--mods")
        {
            try { if (args[1] == "off") ModSwitch.Off(args[2]); else ModSwitch.On(args[2]); return 0; }
            catch (Exception) { return 1; }
        }
        // --timer on|off FOLDER and --times FOLDER SCREENSHOT: also for the automatic test.
        if (args.Length == 3 && args[0] == "--timer")
        {
            try { if (args[1] == "on") LoadTimer.Install(args[2]); else LoadTimer.Remove(args[2]); return 0; }
            catch (Exception) { return 1; }
        }
        Ui.Init();
        if (args.Length == 3 && args[0] == "--times")
        {
            TimesForm f = new TimesForm(args[1]);
            f.Shown += delegate { f.Refresh(); Ui.Shot(f, args[2]); f.Close(); };
            Application.Run(f);
            return 0;
        }
        Application.Run(new BoosterForm(args));
        return Environment.ExitCode;
    }
}
