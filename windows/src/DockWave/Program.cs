// Dock Wave · a tray app that makes the taskbar's edge move with whatever Windows is playing.
//   Dock Wave.exe                         runs it (one copy at a time)
//   --settings <file>                     another settings file (the tests use one of their own)
//   --simulate "<state>:<s>,<state>:<s>"  plays taskbar states the tests can't make on a PC in use (TaskbarTracker.cs)
//   --log <file>                          logs every change of the looks' state, for the tests
//   --stubs                               no real drawing or sound: the stubs in Wiring.cs (the shell's own tests)
//   --stub-audio                          the real drawing with the stub sound (repeatable CPU and memory checks)
//   --stub-silent                         the stub sound stays quiet (the 30 s rest)
//   --update-feed <file or url>           checks this JSON (shaped like GitHub's latest-release reply) for updates, not GitHub
//   --send <command>                      tells the running copy: on | off | quit | menu <file> | click <A/B> | state <file>
//                                         | update-check <file> | update-install
//   --check-composition <file>            can DirectComposition bind to the looks' window styles? (written to the file)
// Needs: TrayApp.cs, Settings.cs, Wiring.cs. Gives: the entry point and AppOptions' values.
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static DockWave.Native;

namespace DockWave;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var opt = new AppOptions();
        string? send = null, checkComposition = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--settings": opt.SettingsPath = args[++i]; break;
                case "--simulate": opt.SimulateSpec = args[++i]; break;
                case "--log": opt.LogPath = args[++i]; break;
                case "--stub-silent": StubAudio.Silent = true; break;
                case "--stubs": Wiring.UseStubs(); break;
                case "--stub-audio": Wiring.UseStubAudio(); break;
                case "--send": send = string.Join(' ', args[(i + 1)..]); i = args.Length; break;
                case "--check-composition": checkComposition = args[++i]; break;
                case "--update-feed": opt.UpdateFeed = args[++i]; break;
            }
        }
        if (send != null) return Send(send);
        if (checkComposition != null) return CheckComposition(checkComposition);

        using var single = new Mutex(true, @"Local\DockWave.SingleInstance", out bool first);
        if (!first) return 0;                           // already running: its tray icon is there
        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Settings.Load(opt.SettingsPath);
        using (new TrayApp(opt)) Application.Run();
        return 0;
    }

    /// Sends a command to the running copy and waits until it's done. Exit code 0 = done.
    private static int Send(string cmd)
    {
        var h = FindWindow(null, TrayApp.WindowTitle);
        if (h == IntPtr.Zero) { Console.Error.WriteLine("Dock Wave isn't running"); return 2; }
        var text = Marshal.StringToHGlobalUni(cmd);
        try
        {
            var cds = new COPYDATASTRUCT { dwData = new IntPtr(TrayApp.CopyDataTag), cbData = cmd.Length * 2, lpData = text };
            return SendMessage(h, WM_COPYDATA, IntPtr.Zero, ref cds) == new IntPtr(1) ? 0 : 1;
        }
        finally { Marshal.FreeHGlobal(text); }
    }

    private static int CheckComposition(string file)
    {
        var w = new LookWindow("composition check");
        int hr = LookWindow.CheckComposition(w.Handle);
        w.Dispose();
        File.WriteAllText(file, $"exstyle 0x{LookWindow.ExStyle:X}  CreateTargetForHwnd hr 0x{hr:X8} ({(hr >= 0 ? "ok" : "failed")})");
        return hr >= 0 ? 0 : 1;
    }
}
