// Stand-in for the game in the automatic test: idle, or "loop" = frozen window using the CPU.
using System.IO;
using System.Threading;
using System.Windows.Forms;
static class P
{
    static void Main()
    {
        Form f = new Form();
        f.Text = "Fake game";
        if (File.Exists("loop.txt")) f.Shown += delegate { while (true) { } };
        Application.Run(f);
    }
}
