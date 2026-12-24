// WoT Loading Doctor: finds out why World of Tanks hangs on loading.
// Only reads information. It never changes, injects into, or closes the game, and does not upload the report.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("WoT Loading Doctor")]
[assembly: AssemblyProduct("WoT Loading Doctor")]

class Sample
{
    public DateTime Time;
    public double Cpu100ns, IoBytes, MemMB, FreeMB, FreeCommitMB;
    public double? CorePct, ReadMBs, DiskBusy;
    public bool Frozen;
}

class Finding { public int Level; public string Title, Why, Fix; }

class Engine
{
    public const int Likely = 0, Possible = 1, Info = 2;
    public static readonly string[] LevelNames = { "LIKELY", "POSSIBLE", "INFO" };

    public int WatchSeconds = 120, StartWait = 300;
    public Action<string> Status = delegate { };
    public Action<Sample> Sampled = delegate { };
    public Action AskStage = delegate { };
    public readonly List<Finding> Findings = new List<Finding>();
    public string ReportFile, ReportText;
    public volatile bool Stop;
    readonly StringBuilder report = new StringBuilder();
    readonly ManualResetEvent answered = new ManualResetEvent(false);
    int stage;

    public void Answer(int n) { stage = n; answered.Set(); }

    void Line(string s = "") { report.Append(s).Append("\r\n"); }
    void Section(string s) { Line(); Line("=== " + s + " ==="); }
    void Add(int level, string title, string why, string fix)
    {
        Findings.Add(new Finding { Level = level, Title = title, Why = why, Fix = fix });
    }

    // ------------------------------------------------------------ main flow
    public void Run()
    {
        Line("WoT Loading Doctor 2.0 - read-only check for World of Tanks (PC)");
        Line("Started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        Dictionary<string, long> sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        string root = null;
        bool fromStart = false;
        Status("Looking for the game...");
        Row proc = Game.Running();
        List<string> folders = Game.FindFolders();
        if (proc == null)
        {
            foreach (string f in folders) { FileInfo l = LogFile(f); if (l != null) sizes[l.FullName] = l.Length; }
            Status("Now start World of Tanks the normal way and let it get stuck.");
            DateTime limit = DateTime.Now.AddSeconds(StartWait);
            while (proc == null && DateTime.Now < limit && !Stop) { Thread.Sleep(1000); proc = Game.Running(); }
            fromStart = proc != null;
        }
        if (proc != null) root = Game.RootOf(proc.S("ExecutablePath"));
        if (root == null) root = folders.FirstOrDefault();
        Line("Game folder: " + (root ?? "not found"));

        if (proc == null)
        {
            bool wgc = Process.GetProcessesByName("wgc").Length > 0;
            Add(Likely, "The game itself never started", "WorldOfTanks.exe was not seen. Wargaming Game Center running: " + (wgc ? "yes" : "no") + ".",
                "The problem is before the game. Close Game Center from the tray, start it as administrator, run \"Check and repair\", and check that antivirus did not quarantine WorldOfTanks.exe.");
        }
        else Watch(proc, ref root);

        Status("Checking the PC, this can take a minute...");
        FileInfo log = LogFile(root);
        bool known = fromStart && log != null && sizes.ContainsKey(log.FullName);
        Part(delegate { CheckLog(log, known ? sizes[log.FullName] : 0, known); });
        if (root != null) Part(delegate { CheckMods(root); });
        Part(delegate { CheckSystem(root); });
        Part(CheckEvents);
        Part(delegate { CheckNetwork(root); });
        Finish();
    }

    void Part(Action check)
    {
        try { check(); } catch (Exception e) { Line("This check could not finish: " + e.Message); }
    }

    void Watch(Row proc, ref string root)
    {
        Section("Watching the game");
        Line("time      CPU%core  read MB/s  disk%  game MB  free MB  window");
        Status("Watching the game. Leave it stuck.");
        Stop = false;
        List<Sample> samples = new List<Sample>();
        Sample prev = null;
        string pid = proc.S("ProcessId");
        int missing = 0;
        DateTime limit = DateTime.Now.AddSeconds(WatchSeconds);
        while (DateTime.Now < limit && !Stop)
        {
            Row p = Game.Running();
            if (p == null) { if (++missing >= 4) break; Thread.Sleep(2000); continue; }
            missing = 0;
            if (p.S("ProcessId") != pid) { prev = null; pid = p.S("ProcessId"); }   // starter handed over to the client
            if (root == null) root = Game.RootOf(p.S("ExecutablePath"));
            Sample s = Take(p, prev);
            samples.Add(s); prev = s;
            Line(string.Format("{0:HH:mm:ss}  {1,8}  {2,9}  {3,5}  {4,7:0}  {5,7:0}  {6}", s.Time, Num(s.CorePct, "0"), Num(s.ReadMBs, "0.00"), Num(s.DiskBusy, "0"), s.MemMB, s.FreeMB, s.Frozen ? "FROZEN" : "ok"));
            Sampled(s);
            for (int i = 0; i < 20 && !Stop; i++) Thread.Sleep(100);
        }
        bool exited = missing > 0 && Game.Running() == null;
        if (!exited)
        {
            Status("Where is the game now?");
            AskStage();
            answered.WaitOne();
            Line("Stage chosen: " + DoctorForm.Stages[stage - 1]);
        }
        Judge(samples, exited);
    }

    static string Num(double? v, string f) { return v.HasValue ? v.Value.ToString(f) : "-"; }

    static Sample Take(Row p, Sample prev)
    {
        Row os = Win.Memory();
        double? idle = Win.First("SELECT PercentIdleTime FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'").D("PercentIdleTime");
        Sample s = new Sample();
        s.Time = DateTime.Now;
        s.Cpu100ns = (p.D("KernelModeTime") ?? 0) + (p.D("UserModeTime") ?? 0);
        s.IoBytes = p.D("ReadTransferCount") ?? 0;
        s.MemMB = (p.D("WorkingSetSize") ?? 0) / 1048576;
        s.FreeMB = (os.D("FreePhysicalMemory") ?? 0) / 1024;
        s.FreeCommitMB = (os.D("FreeVirtualMemory") ?? 0) / 1024;
        if (idle.HasValue) s.DiskBusy = Math.Max(0, 100 - idle.Value);
        try { using (Process q = Process.GetProcessById((int)(p.D("ProcessId") ?? 0))) s.Frozen = !q.Responding; } catch (Exception) { }
        if (prev != null)
        {
            double sec = (s.Time - prev.Time).TotalSeconds;
            if (sec > 0)
            {
                s.CorePct = Math.Max(0, (s.Cpu100ns - prev.Cpu100ns) / 1e7 / sec * 100);
                s.ReadMBs = Math.Max(0, (s.IoBytes - prev.IoBytes) / 1048576 / sec);
            }
        }
        return s;
    }

    void Judge(List<Sample> samples, bool exited)
    {
        if (exited)
        {
            Add(Likely, "The game closed by itself", "WorldOfTanks.exe disappeared while being watched. If you closed it yourself, ignore this.",
                "This is a crash, not slow loading. Try safe mode (no mods), then \"Check and repair\" in Wargaming Game Center.");
            return;
        }
        if (stage == 5) { Add(Info, "The game got past loading this time", "You chose \"not stuck any more\".", "Run this again the next time it gets stuck."); return; }
        List<Sample> valid = samples.Where(s => s.CorePct.HasValue).ToList();
        if (valid.Count < 3)
        {
            Add(Info, "Not enough measurements", valid.Count + " usable samples.", "Run it again and let it watch for at least 30 seconds while the game is stuck.");
            return;
        }
        // The verdict uses the last 30 seconds: that is when the game is stuck.
        DateTime end = valid[valid.Count - 1].Time;
        List<Sample> tail = valid.Where(s => (end - s.Time).TotalSeconds <= 30).ToList();
        double cpu = tail.Average(s => s.CorePct.Value), read = tail.Average(s => s.ReadMBs.Value), busy = tail.Average(s => s.DiskBusy ?? 0);
        double free = tail.Average(s => s.FreeMB), commit = tail.Average(s => s.FreeCommitMB), frozen = tail.Count(s => s.Frozen) / (double)tail.Count;
        string why = string.Format("Last {0} samples: CPU {1:0}% of one core, reading {2:0.0} MB/s, disk busy {3:0}%, window frozen in {4:0}%.", tail.Count, cpu, read, busy, frozen * 100);

        if (free > 0 && (free < 700 || commit < 1000))
            Add(Likely, "The PC is running out of memory", string.Format("Free RAM {0:0} MB, free RAM and page file together {1:0} MB.", free, commit),
                "Close browsers and other apps, set the Windows page file to \"System managed\", and lower the texture quality.");
        if (busy >= 85 && read < 20)
            Add(Likely, "The disk is the bottleneck", why, "Stop downloads, updates and scans. If the game is on a hard disk, move it to an SSD.");
        else if (read >= 1)
            Add(Possible, "The game is still loading files (slow, not frozen)", why, "Give it a few more minutes. If it never finishes, run \"Check and repair\" in Wargaming Game Center.");
        else if (cpu < 5)
            Add(Likely, "The game is waiting for something and doing no work", why, "Usual reasons are the network or login, an overlay, antivirus, or a deadlock. Turn off VPN and overlays, then try safe mode.");
        else if (frozen >= 0.5 && cpu >= 60)
            Add(Likely, "The game is stuck in a busy loop", why, "Usual reasons are a broken mod or damaged game files. Try safe mode first, then \"Check and repair\".");
        else
            Add(Possible, "The game is running but not loading files", why, "It is probably waiting for the server, or a script or mod failed. See the log errors in the report.");
        if (stage == 3)
            Add(Possible, "Stuck while logging in or entering the garage", "You chose this stage.", "Check the server status on the Wargaming site, try another server on the login screen, turn off VPN, or try a phone hotspot.");
        if (stage == 4)
            Add(Possible, "Stuck while loading a battle", "You chose this stage.", "Usual reasons are mods, a slow disk, a damaged map file or packet loss. Try safe mode, then \"Check and repair\".");
    }

    // ------------------------------------------------------------ game log
    static FileInfo LogFile(string root)
    {
        if (root == null) return null;
        return new string[] { "python.log", @"win64\python.log", @"win32\python.log" }
            .Select(n => new FileInfo(Path.Combine(root, n))).Where(f => f.Exists).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
    }

    static List<string> ReadLog(string path, long offset)
    {
        // Full sharing, so the running game is never disturbed.
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (offset > fs.Length) offset = 0;     // the game started a new log
            fs.Seek(Math.Max(offset, fs.Length - 400000), SeekOrigin.Begin);
            using (StreamReader r = new StreamReader(fs, Encoding.UTF8))
                return Regex.Split(r.ReadToEnd(), "\r?\n").Where(l => l.Trim() != "").ToList();
        }
    }

    void CheckLog(FileInfo log, long offset, bool fromStart)
    {
        Section("Game log (python.log)");
        if (log == null) { Line("Not found."); return; }
        Line(string.Format("File: {0}, last written {1:0} minutes ago", log.FullName, (DateTime.Now - log.LastWriteTime).TotalMinutes));
        List<string> lines = ReadLog(log.FullName, offset);
        if (!fromStart)
        {
            lines = lines.Skip(Math.Max(0, lines.Count - 400)).ToList();
            Line("Note: some of these lines may be from an earlier start of the game.");
        }
        string all = string.Join("\n", lines);
        List<string> errors = lines.Where(l => Regex.IsMatch(l, @"\bERROR\b|\bCRITICAL\b|EXCEPTION|Traceback|^\s*\w+(Error|Exception):")).ToList();
        List<string> mods = Regex.Matches(all, @"gui[\\/]mods[\\/](mod_\w+)", RegexOptions.IgnoreCase).Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
        Line("Error lines: " + errors.Count + (errors.Count > 25 ? " (last 25 shown)" : ""));
        foreach (string l in errors.Skip(Math.Max(0, errors.Count - 25))) Line("  " + l);
        Line("Last 15 lines, showing how far the game got:");
        foreach (string l in lines.Skip(Math.Max(0, lines.Count - 15))) Line("  " + l);

        if (errors.Count > 0 && mods.Count > 0)
            Add(Possible, "Mods appear in the log together with errors", string.Join(", ", mods.Take(10)), "Remove these mods first, or start in safe mode.");
        else if (errors.Count > 0)
            Add(Info, "The game log contains errors", errors.Count + " error lines.", "A few errors are normal. The ones just before it got stuck matter most. They are in the report.");
        if (Regex.IsMatch(all, @"MemoryError|out of memory|bad_alloc|E_OUTOFMEMORY", RegexOptions.IgnoreCase))
            Add(Likely, "The game log mentions running out of memory", "See the log section of the report.", "Close other programs, set the page file to system managed, and lower texture quality.");
        if (Regex.IsMatch(all, @"DXGI_ERROR|device (was )?(lost|removed|hung)", RegexOptions.IgnoreCase))
            Add(Likely, "The game log mentions a graphics device failure", "See the log section of the report.", "Reinstall the graphics driver and remove any overclock.");
    }

    // ------------------------------------------------------------ PC checks
    void CheckMods(string root)
    {
        Section("Mods");
        ModInfo m = Game.Mods(root);
        Line("Game version folder: " + (m.Version == "" ? "unknown" : m.Version));
        Line("Active mod files: " + m.Files.Count);
        foreach (FileInfo f in m.Files.Where(f => f.Extension.ToLowerInvariant() == ".wotmod").Take(60)) Line("  " + f.Name);
        if (m.Files.Count > 0)
            Add(Possible, "Mods are installed", m.Files.Count + " active files.", "Mods are a very common reason for endless loading, especially after an update. In Game Center open the arrow next to Play and start in safe mode. If that works, remove the mods.");
    }

    void CheckSystem(string root)
    {
        Section("PC");
        Row os = Win.Memory();
        Line("Windows : " + os.S("Caption") + " build " + os.S("BuildNumber"));
        Line("CPU     : " + Win.First("SELECT Name FROM Win32_Processor").S("Name"));
        Line(string.Format("RAM     : {0:0.0} GB total, {1:0.0} GB free", (os.D("TotalVisibleMemorySize") ?? 0) / 1048576, (os.D("FreePhysicalMemory") ?? 0) / 1048576));
        foreach (Row g in Win.Query("SELECT Name,DriverVersion,DriverDate FROM Win32_VideoController"))
        {
            string name = g.S("Name"), raw = g.S("DriverDate"), date = "unknown";
            DateTime d = DateTime.MaxValue;
            if (raw.Length >= 8 && DateTime.TryParseExact(raw.Substring(0, 8), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out d)) date = d.ToString("yyyy-MM-dd");
            else d = DateTime.MaxValue;
            Line("GPU     : " + name + ", driver " + g.S("DriverVersion") + " from " + date);
            if (name.Contains("Microsoft Basic"))
                Add(Likely, "No real graphics driver is installed", "Windows is using " + name + ".", "Install the driver from NVIDIA, AMD or Intel.");
            else if ((DateTime.Now - d).TotalDays > 730 && !Regex.IsMatch(name, "Virtual|Remote|Hyper-V"))
                Add(Possible, "Old graphics driver", name + " driver is from " + date + ".", "Install the newest driver from NVIDIA, AMD or Intel.");
        }
        string[] drives = new string[] { Environment.SystemDirectory, root }.Where(p => p != null).Select(p => Path.GetPathRoot(p).ToUpperInvariant()).Distinct().ToArray();
        foreach (string r in drives)
        {
            double gb = new DriveInfo(r).AvailableFreeSpace / 1073741824.0;
            Line(string.Format("Drive   : {0} {1:0.0} GB free", r, gb));
            if (gb < 5) Add(Likely, "Drive " + r + " is almost full", string.Format("{0:0.0} GB free.", gb), "Free at least 15-20 GB. Windows and the game need working space.");
        }
        if (root != null && Win.DriveKind(root) == "HDD")
            Add(Possible, "The game is on a hard disk, not an SSD", "Drive " + Path.GetPathRoot(root), "Hard disks make loading much slower. Moving the game to an SSD helps the most.");
        foreach (Row d in Win.Query("SELECT FriendlyName,HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            string h = d.S("HealthStatus");
            Line("Disk    : " + d.S("FriendlyName") + ", health " + (h == "0" ? "ok" : h == "1" ? "WARNING" : h == "2" ? "UNHEALTHY" : "unknown"));
            if (h == "1" || h == "2") Add(Likely, "Windows reports a failing disk", d.S("FriendlyName"), "Back up important files now, then replace the disk.");
        }
        object cfa = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access", "EnableControlledFolderAccess", 0);
        if (cfa is int && (int)cfa == 1)
            Add(Possible, "Windows \"Controlled folder access\" is on", "It can block the game from writing its files.", "Allow WorldOfTanks.exe in Windows Security > Ransomware protection.");
        Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "RTSS", "RivaTuner" }, { "MSIAfterburner", "MSI Afterburner" }, { "Discord", "Discord" }, { "obs64", "OBS" },
            { "NVIDIA Overlay", "NVIDIA overlay" }, { "GameOverlayUI", "Steam overlay" }, { "Overwolf", "Overwolf" } };
        string[] run = Process.GetProcesses().Select(p => p.ProcessName).Where(known.ContainsKey).Select(n => known[n]).Distinct().ToArray();
        if (run.Length > 0) Add(Info, "Overlay or recording programs are running", string.Join(", ", run), "As a test, close them completely and start the game again.");
    }

    static List<EventRecord> Events(string log, string filter)
    {
        List<EventRecord> found = new List<EventRecord>();
        string q = "*[System[" + filter + " and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
        EventLogQuery query = new EventLogQuery(log, PathType.LogName, q);
        query.ReverseDirection = true;
        using (EventLogReader r = new EventLogReader(query))
            for (EventRecord e = r.ReadEvent(); e != null && found.Count < 5000; e = r.ReadEvent()) found.Add(e);
        return found;
    }

    static string Prop(EventRecord e, int i) { return i < e.Properties.Count ? Convert.ToString(e.Properties[i].Value) : ""; }

    void CheckEvents()
    {
        Section("Windows errors in the last 7 days");
        List<EventRecord> app = Events("Application", "(EventID=1000 or EventID=1002)")
            .Where(e => (e.ProviderName == "Application Error" || e.ProviderName == "Application Hang") && Prop(e, 0).IndexOf("WorldOfTanks", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        // Positions are the same in every Windows language: 0 program, 3 faulting module, 6 code
        foreach (EventRecord e in app.Take(8))
            Line(string.Format("{0:yyyy-MM-dd HH:mm}  WorldOfTanks {1}", e.TimeCreated, e.Id == 1000 ? "crash in " + Prop(e, 3) + ", code " + Prop(e, 6) : "stopped responding"));
        if (app.Count > 0)
        {
            string mods = string.Join(", ", app.Where(e => e.Id == 1000).GroupBy(e => Prop(e, 3)).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key + " x" + g.Count()));
            Add(Possible, "Windows recorded game crashes or hangs", app.Count + " in 7 days. Crashed in: " + (mods == "" ? "none, only hangs" : mods),
                "nvwgf2umx, nvlddmkm, atidxx or amdxx mean the graphics driver. Another program's DLL means close or remove that program. WorldOfTanks.exe means try safe mode, then repair.");
        }
        List<EventRecord> sys = Events("System", "(Level=1 or Level=2 or Level=3)");
        List<EventRecord> disk = sys.Where(e => (e.ProviderName == "disk" && new int[] { 7, 11, 51, 153 }.Contains(e.Id)) || (e.ProviderName.Contains("Ntfs") && e.Id == 55)).ToList();
        List<EventRecord> gpu = sys.Where(e => (e.ProviderName == "Display" && e.Id == 4101) || e.ProviderName == "nvlddmkm" || e.ProviderName == "amdkmdag").ToList();
        List<EventRecord> hw = sys.Where(e => e.ProviderName.Contains("WHEA-Logger")).ToList();
        foreach (var g in disk.Concat(gpu).Concat(hw).GroupBy(e => e.ProviderName + " " + e.Id))
            Line(string.Format("{0}x {1}, last {2:yyyy-MM-dd HH:mm}", g.Count(), g.Key, g.First().TimeCreated));
        if (disk.Count > 0) Add(Likely, "Windows recorded disk errors", disk.Count + " in 7 days.", "Back up important files, check the disk with CrystalDiskInfo, and run: chkdsk /scan");
        if (gpu.Count > 0) Add(Possible, "The graphics driver had errors or restarted", gpu.Count + " in 7 days.", "Do a clean driver install and remove any GPU overclock.");
        if (hw.Count > 0) Add(Possible, "Windows recorded hardware errors", hw.Count + " in 7 days.", "Remove CPU, RAM and GPU overclocks (XMP too, as a test) and check temperatures.");
        if (app.Count + disk.Count + gpu.Count + hw.Count == 0) Line("None found.");
    }

    static long? Connect(string host)
    {
        using (TcpClient c = new TcpClient())
            try
            {
                Stopwatch w = Stopwatch.StartNew();
                IAsyncResult a = c.BeginConnect(host, 443, null, null);
                if (!a.AsyncWaitHandle.WaitOne(5000)) return null;
                c.EndConnect(a);
                return w.ElapsedMilliseconds;
            }
            catch (Exception) { return null; }
    }

    void CheckNetwork(string root)
    {
        Section("Network");
        string site = "worldoftanks.eu";
        if (Regex.IsMatch(root ?? "", @"(_|\\)NA$", RegexOptions.IgnoreCase)) site = "worldoftanks.com";
        if (Regex.IsMatch(root ?? "", @"(_|\\)ASIA$", RegexOptions.IgnoreCase)) site = "worldoftanks.asia";
        long? wg = Connect(site), other = Connect("www.microsoft.com");
        Line(site + ": " + (wg.HasValue ? "reachable, " + wg + " ms" : "NOT reachable"));
        Line("Internet: " + (other.HasValue ? "reachable, " + other + " ms" : "NOT reachable"));
        Line("(This tests the website only. The game servers use other ports and can still have a problem.)");
        if (!wg.HasValue && !other.HasValue) Add(Likely, "No internet connection", "Two different sites could not be reached.", "Check the router, cable or Wi-Fi, VPN and firewall.");
        else if (!wg.HasValue) Add(Possible, "Wargaming cannot be reached but the internet works", site + " did not answer.", "Servers may be down, or DNS, firewall, VPN or your provider is blocking it. Try a phone hotspot.");
        string[] vpn = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && Regex.IsMatch(n.Description, "VPN|TAP-|WireGuard|Wintun|NordLynx|Hamachi|ZeroTier"))
            .Select(n => n.Description).Distinct().ToArray();
        if (vpn.Length > 0) Add(Possible, "A VPN or virtual network is active", string.Join(", ", vpn), "Turn it off and try again.");
    }

    // ------------------------------------------------------------ report
    static string Hide(string text)
    {
        string[,] pairs = { { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%" }, { Environment.MachineName, "<PC>" }, { Environment.UserName, "<USER>" } };
        for (int i = 0; i < pairs.GetLength(0); i++)
            if (pairs[i, 0].Length >= 3) text = Regex.Replace(text, Regex.Escape(pairs[i, 0]), pairs[i, 1], RegexOptions.IgnoreCase);
        return text;
    }

    void Finish()
    {
        List<Finding> sorted = Findings.OrderBy(f => f.Level).ToList();     // stable sort
        Findings.Clear(); Findings.AddRange(sorted);
        Section("RESULT");
        if (!Findings.Any(f => f.Level < Info)) Line("No clear cause was found.");
        foreach (Finding f in Findings) { Line(); Line("[" + LevelNames[f.Level] + "] " + f.Title); Line("   Why: " + f.Why); Line("   Try: " + f.Fix); }
        ReportText = Hide(report.ToString());
        string name = "WoT-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
        foreach (string dir in new string[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Path.GetTempPath() })
            try { string file = Path.Combine(dir, name); File.WriteAllText(file, ReportText, Encoding.UTF8); ReportFile = file; break; }
            catch (Exception) { }
    }
}

class DoctorForm : Form
{
    public static readonly string[] Stages = { "Black screen or logo", "Loading before login", "Logging in / entering garage", "Loading a battle", "Not stuck any more" };
    readonly Label status = Ui.Label("Press Start, then open World of Tanks. You can also press it while the game is already stuck.", 11, Ui.Text);
    readonly Label[] tiles = new Label[4];
    readonly ProgressBar bar = new ProgressBar();
    readonly CardList cards = new CardList();
    readonly Button start, finish, open, copy;
    readonly FlowLayoutPanel ask;
    Engine engine;
    readonly int autoStage, autoSeconds;
    readonly string autoShot;

    public DoctorForm(string[] args)
    {
        // --auto STAGE SECONDS SCREENSHOT runs one check by itself; used by the automatic Windows test.
        if (args.Length == 4 && args[0] == "--auto") { autoStage = int.Parse(args[1]); autoSeconds = int.Parse(args[2]); autoShot = args[3]; }
        Ui.Style(this, "WoT Loading Doctor", 820, 720);
        start = Ui.Button("Start check", true, delegate { Begin(); });
        finish = Ui.Button("It is stuck now, finish", false, delegate { engine.Stop = true; finish.Enabled = false; });
        open = Ui.Button("Open report", false, delegate { try { Process.Start("notepad.exe", "\"" + engine.ReportFile + "\""); } catch (Exception e) { MessageBox.Show(this, e.Message, Text); } });
        copy = Ui.Button("Copy report", false, delegate { try { Clipboard.SetText(engine.ReportText); status.Text = "Report copied. It can contain your player name, so look before you post it."; } catch (Exception e) { MessageBox.Show(this, e.Message, Text); } });
        finish.Visible = open.Visible = copy.Visible = false;

        TableLayoutPanel grid = new TableLayoutPanel();
        grid.Dock = DockStyle.Fill; grid.AutoSize = true; grid.ColumnCount = 4; grid.Margin = new Padding(0, Ui.Px(8), 0, 0);
        string[] names = { "CPU (one core)", "Game reading", "Free memory", "Game window" };
        for (int i = 0; i < 4; i++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            tiles[i] = Ui.Label("-", 15, Ui.Text, true);
            TableLayoutPanel tile = Ui.Stack(-1, Ui.Label(names[i], 9, Ui.Dim), tiles[i]);
            tile.AutoSize = true; tile.BackColor = Ui.Panel; tile.Padding = new Padding(Ui.Px(10), Ui.Px(8), 0, Ui.Px(4)); tile.Margin = new Padding(0, 0, i < 3 ? Ui.Px(8) : 0, 0);
            grid.Controls.Add(tile, i, 0);
        }
        List<Control> choices = new List<Control>();
        for (int i = 0; i < Stages.Length; i++) { int n = i + 1; choices.Add(Ui.Button(Stages[i], false, delegate { Choose(n); })); }
        ask = Ui.Flow(choices.ToArray());
        ask.Visible = false;
        bar.Dock = DockStyle.Fill; bar.Height = Ui.Px(6); bar.Visible = false; bar.Margin = new Padding(0, Ui.Px(8), 0, 0);
        Controls.Add(Ui.Stack(6, Ui.Label("WoT Loading Doctor", 18, Ui.Accent, true), status, Ui.Flow(start, finish, open, copy), ask, grid, bar, cards));
        status.Dock = DockStyle.Fill;
        if (autoShot != null) Shown += delegate { Begin(); };
    }

    void On(Action a) { try { BeginInvoke(a); } catch (InvalidOperationException) { } }    // window already closed

    void Choose(int n) { ask.Visible = false; engine.Answer(n); }

    void Begin()
    {
        engine = new Engine();
        if (autoShot != null) engine.WatchSeconds = engine.StartWait = autoSeconds;
        engine.Status = s => On(delegate { status.Text = s; });
        engine.AskStage = () => On(delegate { finish.Visible = false; ask.Visible = true; if (autoShot != null) Choose(autoStage); });
        engine.Sampled = s => On(delegate
        {
            finish.Visible = !ask.Visible;
            tiles[0].Text = s.CorePct.HasValue ? s.CorePct.Value.ToString("0") + "%" : "-";
            tiles[1].Text = s.ReadMBs.HasValue ? s.ReadMBs.Value.ToString("0.0") + " MB/s" : "-";
            tiles[2].Text = (s.FreeMB / 1024).ToString("0.0") + " GB";
            tiles[3].Text = s.Frozen ? "Frozen" : "Responding";
            tiles[3].ForeColor = s.Frozen ? Ui.Red : Ui.Green;
        });
        start.Visible = open.Visible = copy.Visible = false;
        finish.Text = "It is stuck now, finish"; finish.Enabled = true; finish.Visible = false;
        foreach (Label t in tiles) { t.Text = "-"; t.ForeColor = Ui.Text; }
        bar.Style = ProgressBarStyle.Marquee; bar.Visible = true;
        cards.Set(new Card[0]);
        Thread th = new Thread(delegate ()
        {
            string error = null;
            try { engine.Run(); } catch (Exception e) { error = e.ToString(); }
            On(delegate { Done(error); });
        });
        th.IsBackground = true;
        th.Start();
    }

    void Done(string error)
    {
        bar.Visible = finish.Visible = ask.Visible = false;
        start.Text = "Check again"; start.Visible = true;
        if (error != null) { status.Text = "The check failed. Send a screenshot of this."; cards.Set(new Card[] { new Card { Tag = "ERROR", Title = "Something went wrong", Why = error, Color = Ui.Red } }); }
        else
        {
            status.Text = engine.ReportFile != null ? "Done. Most likely causes first. Report saved: " + engine.ReportFile : "Done, but the report could not be saved. Use Copy report.";
            open.Visible = engine.ReportFile != null; copy.Visible = true;
            Color[] colors = { Ui.Red, Ui.Yellow, Ui.Dim };
            List<Card> list = engine.Findings.Select(f => new Card { Tag = Engine.LevelNames[f.Level], Title = f.Title, Why = f.Why, Fix = f.Fix, Color = colors[f.Level] }).ToList();
            if (list.Count == 0) list.Add(new Card { Tag = "RESULT", Title = "No clear cause was found", Why = "Send the report to someone who can read it.", Color = Ui.Dim });
            cards.Set(list);
        }
        if (autoShot != null) { Refresh(); Ui.Shot(this, autoShot); Environment.ExitCode = error == null ? 0 : 1; Close(); }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args) { Ui.Init(); Application.Run(new DoctorForm(args)); }
}
