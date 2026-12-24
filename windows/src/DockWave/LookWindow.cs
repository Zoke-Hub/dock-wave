// Dock Wave · one see-through window the looks are drawn into (through DirectComposition, by the renderer).
// Clicks pass straight through it, it never takes focus, and it isn't in Alt+Tab or on the taskbar.
// Needs: Native.cs. Gives: LookWindow (Place, Show, SetZ, Hide), for Overlay.cs.
using System.Runtime.InteropServices;
using static DockWave.Native;

namespace DockWave;

internal sealed class LookWindow : IDisposable
{
    public const string ClassName = "DockWave.Look";
    public IntPtr Handle { get; private set; }
    public bool Visible { get; private set; }
    public RECT Rect { get; private set; }
    /// The window's monitor changed its scale (Windows sends WM_DPICHANGED).
    public Action? OnDpiChanged;

    private static WndProc? proc;                       // kept alive: Windows calls it
    private static readonly Dictionary<IntPtr, LookWindow> all = new();

    /// TOPMOST: over app windows, as the Mac's look is over a full-screen app. TRANSPARENT + LAYERED: the mouse goes
    /// through to whatever is beneath. TOOLWINDOW: not in Alt+Tab or on the taskbar. NOACTIVATE: never takes focus.
    /// NOREDIRECTIONBITMAP: no GDI surface, only the DirectComposition visuals the renderer puts there.
    public const uint ExStyle = WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP;

    public LookWindow(string name)
    {
        var inst = GetModuleHandle(null);
        if (proc == null)
        {
            proc = Proc;
            var wc = new WNDCLASSEX { cbSize = Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc), hInstance = inst, lpszClassName = ClassName };
            RegisterClassEx(ref wc);
        }
        Handle = CreateWindowEx(ExStyle, ClassName, "Dock Wave " + name, WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        // a layered window shows nothing until it has an alpha: fully opaque, so only the drawn pixels' own alpha counts
        SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA);
        lock (all) all[Handle] = this;
    }

    private static IntPtr Proc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        switch (msg)
        {
            case WM_NCHITTEST: return new IntPtr(HTTRANSPARENT);          // belt and braces: never a target for the mouse
            case WM_MOUSEACTIVATE: return new IntPtr(MA_NOACTIVATE);
            case WM_DPICHANGED:
                LookWindow? lw; lock (all) all.TryGetValue(h, out lw);
                lw?.OnDpiChanged?.Invoke();
                return IntPtr.Zero;                                        // placed again by the app, not by Windows
        }
        return DefWindowProc(h, msg, w, l);
    }

    /// Moves and sizes it (physical pixels), only when that changed.
    public void Place(RECT r)
    {
        if (r == Rect) return;
        Rect = r;
        SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }
    /// Shows it, placed in the z-order just below `after` (HWND_TOPMOST: at the very top).
    public void Show(IntPtr after)
    {
        SetZ(after);
        if (!Visible) { ShowWindow(Handle, SW_SHOWNOACTIVATE); Visible = true; }
    }
    public void SetZ(IntPtr after) => SetWindowPos(Handle, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    public void Hide() { if (Visible) { ShowWindow(Handle, SW_HIDE); Visible = false; } }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        lock (all) all.Remove(Handle);
        DestroyWindow(Handle); Handle = IntPtr.Zero;
    }

    /// Test only: can DirectComposition bind to a window with these styles? (The renderer does this for real.)
    public static unsafe int CheckComposition(IntPtr hwnd)
    {
        var iid = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");    // IDCompositionDevice
        int hr = DCompositionCreateDevice2(IntPtr.Zero, ref iid, out var dev);
        if (hr < 0) return hr;
        try
        {
            var vt = *(IntPtr**)dev;
            // IUnknown (3), Commit, WaitForCommitCompletion, GetFrameStatistics, then CreateTargetForHwnd
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)vt[6];
            IntPtr target;
            hr = create(dev, hwnd, 1, &target);
            if (hr >= 0 && target != IntPtr.Zero) Marshal.Release(target);
            return hr;
        }
        finally { Marshal.Release(dev); }
    }
}
