// Small launcher: runs the embedded WoT-Loading-Doctor.ps1 with Windows PowerShell in this console.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("WoT Loading Doctor")]
[assembly: AssemblyProduct("WoT Loading Doctor")]
[assembly: AssemblyDescription("Read-only check for World of Tanks stuck on loading")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

static class Launcher
{
    static int Main()
    {
        int code = 1;
        string dir = Path.Combine(Path.GetTempPath(), "WoTDoctor-" + Guid.NewGuid().ToString("N"));
        try
        {
            try { Console.Title = "WoT Loading Doctor"; } catch (IOException) { }
            Directory.CreateDirectory(dir);
            string script = Path.Combine(dir, "doctor.ps1");
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("doctor.ps1"))
            using (FileStream f = File.Create(script))
                s.CopyTo(f);

            string ps = Path.Combine(Path.Combine(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell"), "v1.0"), "powershell.exe");
            ProcessStartInfo info = new ProcessStartInfo(ps, "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"");
            info.UseShellExecute = false;   // share this console window
            using (Process p = Process.Start(info))
            {
                p.WaitForExit();
                code = p.ExitCode;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("Could not run the check: " + e.Message);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
        Console.WriteLine();
        Console.WriteLine("Press Enter to close.");
        Console.ReadLine();
        return code;
    }
}
