// Dock Wave · where the taskbar's apps group is: from the Start button's left to the last app button's right, read
// with UI Automation from Explorer's taskbar and followed live, so the Dock looks round it keep up when apps open and
// close and the centred group shifts (Mac update item 7: the looks keep up when the Dock changes size).
// It waits on UI Automation's events (structure changed, bounding rectangle changed), never a fast poll; when the
// events can't be had, it checks once a second instead.
// Needs: UI Automation, Native.cs. Gives: IconGroupTracker (the apps group's and tray's spans, for OverlayDock.cs).
using System.Runtime.InteropServices;
using static DockWave.Native;

namespace DockWave;

public sealed class IconGroupTracker : IDisposable
{
    /// The taskbar is on the left or right: Group and Tray are then their top and bottom.
    /// Set on the frame thread, read on the tracker's thread.
    public bool Vertical => vertical;
    private volatile bool vertical;
    /// The taskbar moved to another side: the old spans are on the wrong axis, so they're forgotten and read again.
    public void SetVertical(bool v)
    {
        if (v == vertical) return;
        vertical = v;
        Interlocked.Exchange(ref packed, 0); Interlocked.Exchange(ref packedTray, 0);
        Note();
    }
    /// The group's start and end along the taskbar (across the screen, or down it when Vertical) in physical screen
    /// pixels, packed (start << 32 | end); 0 = not known yet.
    /// Written on the tracker's own thread, read by the frame thread every frame without a lock.
    private long packed, packedTray;
    public (int Left, int Right)? Group => Unpack(ref packed);
    /// The tray's row on the right (the hidden-icons arrow, the tray icons, network, volume and the clock; not the
    /// thin show-desktop strip at the end), packed the same way. It widens and narrows as tray icons come and go.
    public (int Left, int Right)? Tray => Unpack(ref packedTray);
    private static (int, int)? Unpack(ref long field)
    {
        long p = Interlocked.Read(ref field); return p == 0 ? null : ((int)(p >> 32), (int)(p & 0xFFFFFFFF));
    }
    /// "events" or "1 s check" (and why), for the log and the tests.
    public volatile string How = "starting";
    public int Reads;

    private readonly Thread thread;
    private readonly AutoResetEvent wake = new(false);
    private volatile bool quitting, refind = true;
    private long lastEventTicks;          // when the last event came in (Environment.TickCount64)
    private long lastReadTicks;           // when the icons were last read

    private readonly Action<string>? log;

    public IconGroupTracker(Action<string>? log = null)
    {
        this.log = log;
        // its own MTA thread: UI Automation's calls go across to Explorer and its events arrive on its own threads, so
        // none of this ever holds up a frame
        thread = new Thread(Run) { Name = "Dock Wave icon group", IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// Read it again now (the taskbar moved or changed size).
    public void Poke() => wake.Set();
    /// A taskbar setting changed (its alignment, its button size): read now and every frame while the icons glide to
    /// their new places, as after an event (Windows sends no event for an alignment change until the glide is over).
    public void Follow() => Note();
    /// Explorer restarted: the taskbar's window is new, so its events are registered again.
    public void Refind() { refind = true; wake.Set(); }

    private void Run()
    {
        IUIAutomation? uia = null;
        IUIAutomationElement? root = null;
        IUIAutomationCondition? cond = null;
        IUIAutomationCacheRequest? cache = null;
        bool events = false;
        var handler = new Handler(this);
        // after an event, read at once and then every frame while the taskbar's own slide runs (the centred group
        // glides to its new place in about half a second), and once more at 800 ms: the boxes move with the icons
        // instead of catching up in jumps (Zoke, 2026-12-18; it read at 60, 300 and 800 ms only)
        long[] settle = Enumerable.Range(0, 38).Select(i => (long)(i * 16)).Append(800).ToArray();
        int settleStep = settle.Length;
        try
        {
            uia = (IUIAutomation)new CUIAutomation();
            // A read under way while Windows builds the taskbar anew (it moved to another side) may never be answered:
            // it's given up after about ReadLimit instead of Windows' 20 s, and the taskbar is found again.
            var limits = (IUIAutomation2)uia;
            limits.ConnectionTimeout = ReadLimit; limits.TransactionTimeout = ReadLimit;
            log?.Invoke($"icon group: reads are given up after {limits.TransactionTimeout} ms");
            cache = uia.CreateCacheRequest();
            cache.AddProperty(UIA_BoundingRectanglePropertyId);
            cache.AddProperty(UIA_AutomationIdPropertyId);
            cache.AddProperty(UIA_ClassNamePropertyId);
            cond = uia.CreateOrCondition(
                uia.CreateOrCondition(
                    uia.CreatePropertyCondition(UIA_AutomationIdPropertyId, "StartButton"),
                    uia.CreatePropertyCondition(UIA_ClassNamePropertyId, "Taskbar.TaskListButtonAutomationPeer")),
                uia.CreatePropertyCondition(UIA_AutomationIdPropertyId, "SystemTrayIcon"));
        }
        catch (Exception ex) { How = "UI Automation unavailable: " + ex.Message; return; }

        while (!quitting)
        {
            if (refind)
            {
                refind = false;
                try { uia.RemoveAllEventHandlers(); } catch { }
                root = null; events = false;
                var tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                {
                    try
                    {
                        // The icons are read from the taskbar's inner window. The looks' windows are owned by the taskbar
                        // while they show, and UI Automation lists owned windows inside their owner: read from the top,
                        // every read went through them too and waited for their frames (about 500 ms, not 30).
                        // The events are asked for at the top: the inner window's never come.
                        var inner = FindWindowEx(tray, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
                        root = uia.ElementFromHandle(inner != IntPtr.Zero ? inner : tray);
                        var top = uia.ElementFromHandle(tray);
                        uia.AddStructureChangedEventHandler(top, TreeScope_Subtree, null, handler);
                        uia.AddPropertyChangedEventHandler(top, TreeScope_Subtree, null, handler, new[] { UIA_BoundingRectanglePropertyId });
                        events = true; How = "events";
                    }
                    catch (Exception ex) { How = "1 s check (events failed: " + ex.Message + ")"; }
                }
                // Windows builds the taskbar anew when it turns upright or flat, and a read can come too early for it:
                // then it's found again below. Once it reads, the icons are followed while they take their places.
                if (Read(root, cond, cache)) { Interlocked.Exchange(ref lastEventTicks, Environment.TickCount64); settleStep = 1; }
                else { root = null; settleStep = settle.Length; }
                log?.Invoke($"icon group: taskbar {(root == null ? "not readable yet" : "found")}, group {Group}");
            }

            // the next wait: until the next settle read, else (with events) until an event, else a second; while the
            // apps group isn't known there may be no event to wait for, so it's looked for again soon
            int timeout;
            if (settleStep < settle.Length)
            {
                long since = Environment.TickCount64 - Interlocked.Read(ref lastEventTicks);
                timeout = (int)Math.Max(0, settle[settleStep] - since);
            }
            else timeout = Group == null ? 250 : events && root != null ? Timeout.Infinite : 1000;
            bool woke = wake.WaitOne(timeout);
            if (quitting) break;
            if (refind) continue;
            if (woke && Interlocked.Read(ref lastEventTicks) != 0 && Environment.TickCount64 - Interlocked.Read(ref lastEventTicks) < 50)
            {
                // an event: the settle reads start again from now, and it's read at once, unless that was done less
                // than a frame ago (a sliding group sends events all the time: those mustn't hold the reads up)
                settleStep = 1;
                if (Environment.TickCount64 - lastReadTicks < 16) continue;
            }
            else if (settleStep < settle.Length) settleStep++;
            if (root == null) { refind = true; continue; }       // no taskbar yet: look again
            lastReadTicks = Environment.TickCount64;
            if (!Read(root, cond, cache)) refind = true;          // Explorer gone: find it again
        }
        try { uia.RemoveAllEventHandlers(); } catch { }
    }

    /// Reads the boxes once (one round trip, the three properties cached). False when the taskbar's element is gone.
    private bool Read(IUIAutomationElement? root, IUIAutomationCondition? cond, IUIAutomationCacheRequest? cache)
    {
        if (root == null || cond == null || cache == null) return false;
        long began = Environment.TickCount64;
        try
        {
            var all = root.FindAllBuildCache(TreeScope_Descendants, cond, cache);
            int n = all?.Length ?? 0;
            long took = Environment.TickCount64 - began;
            if (took >= 200 || n == 0) log?.Invoke($"icon group: a read took {took} ms, {n} icons");
            int start = int.MaxValue, left = int.MaxValue, right = int.MinValue, tLeft = int.MaxValue, tRight = int.MinValue;
            for (int i = 0; i < n; i++)
            {
                var e = all!.GetElement(i);
                if (e.GetCachedPropertyValue(UIA_BoundingRectanglePropertyId) is not double[] { Length: 4 } b) continue;
                if (b[2] < 1 || b[3] < 1) continue;                       // a button with no box (scrolled away, closing)
                // along the taskbar: across the screen, or down it for a taskbar on the left or right
                int l = (int)Math.Round(Vertical ? b[1] : b[0]), r = (int)Math.Round(Vertical ? b[1] + b[3] : b[0] + b[2]);
                var id = e.GetCachedPropertyValue(UIA_AutomationIdPropertyId) as string;
                if (id == "StartButton") start = l;
                else if (id == "SystemTrayIcon")
                {
                    if (e.GetCachedPropertyValue(UIA_ClassNamePropertyId) as string == "SystemTray.ShowDesktopButton") continue;
                    tLeft = Math.Min(tLeft, l); tRight = Math.Max(tRight, r);
                }
                else { left = Math.Min(left, l); right = Math.Max(right, r); }
            }
            // a read with no tray (a right-click menu or flyout opening: the icons report no box for a moment) keeps
            // the last one, as for the apps group, so the tray's box doesn't blink
            if (tRight > tLeft) Interlocked.Exchange(ref packedTray, ((long)tLeft << 32) | (uint)tRight);
            Reads++;
            // from the Start button's left to the last app button's right (Start alone when no app is pinned or open)
            long p = 0;
            if (start != int.MaxValue) p = ((long)Math.Min(start, left) << 32) | (uint)Math.Max(right, start + 1);
            else if (right != int.MinValue) p = ((long)left << 32) | (uint)right;
            if (p != 0) Interlocked.Exchange(ref packed, p);     // the frame thread reads it every frame
            return true;
        }
        catch (Exception ex) { log?.Invoke($"icon group: a read failed after {Environment.TickCount64 - began} ms: {ex.Message}"); return false; }
    }

    public void Dispose()
    {
        quitting = true; wake.Set();
        thread.Join(2000);
    }

    /// UI Automation calls these on its own threads: they only note the time and wake the tracker's thread.
    private sealed class Handler : IUIAutomationStructureChangedEventHandler, IUIAutomationPropertyChangedEventHandler
    {
        private readonly IconGroupTracker owner;
        public Handler(IconGroupTracker o) { owner = o; }
        public void HandleStructureChangedEvent(IntPtr sender, int changeType, IntPtr runtimeId) => owner.Note();
        public void HandlePropertyChangedEvent(IntPtr sender, int propertyId, [MarshalAs(UnmanagedType.Struct)] object newValue) => owner.Note();
    }
    private void Note() { Interlocked.Exchange(ref lastEventTicks, Environment.TickCount64); wake.Set(); }

    // ---------------------------------------------------------------- UI Automation (UIAutomationClient.h), only what's used

    private const int ReadLimit = 1500;      // ms; a read takes about 30 ms
    private const int UIA_BoundingRectanglePropertyId = 30001, UIA_AutomationIdPropertyId = 30011, UIA_ClassNamePropertyId = 30012;
    private const int TreeScope_Descendants = 4, TreeScope_Subtree = 7;

    [ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")] private class CUIAutomation { }      // CUIAutomation8: the one with time limits

    // the unused methods before the used ones keep each used one at its place in the table (_N: its slot)
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void _3(); void _4(); void _5();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);                                    // 6
        void _7(); void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19();
        IUIAutomationCacheRequest CreateCacheRequest();                                         // 20
        void _21(); void _22();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);   // 23
        void _24(); void _25(); void _26(); void _27();
        IUIAutomationCondition CreateOrCondition(IUIAutomationCondition a, IUIAutomationCondition b);                    // 28
        void _29(); void _30(); void _31(); void _32(); void _33(); void _34();
        void AddPropertyChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cache,
            IUIAutomationPropertyChangedEventHandler handler, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[] properties);   // 35
        void _36();
        void AddStructureChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cache,
            IUIAutomationStructureChangedEventHandler handler);                                 // 37
        void _38(); void _39(); void _40();
        void RemoveAllEventHandlers();                                                          // 41
    }

    // IUIAutomation (slots 3 to 57) with the time limits after it
    [ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation2
    {
        void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12(); void _13();
        void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22(); void _23(); void _24();
        void _25(); void _26(); void _27(); void _28(); void _29(); void _30(); void _31(); void _32(); void _33(); void _34(); void _35();
        void _36(); void _37(); void _38(); void _39(); void _40(); void _41(); void _42(); void _43(); void _44(); void _45(); void _46();
        void _47(); void _48(); void _49(); void _50(); void _51(); void _52(); void _53(); void _54(); void _55(); void _56(); void _57();
        void _58(); void _59();
        int ConnectionTimeout { get; set; }                                                     // 60, 61
        int TransactionTimeout { get; set; }                                                    // 62, 63
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void _3(); void _4(); void _5(); void _6(); void _7();
        IUIAutomationElementArray FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cache);   // 8
        void _9(); void _10(); void _11();
        [return: MarshalAs(UnmanagedType.Struct)] object GetCachedPropertyValue(int propertyId);                                      // 12
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        int Length { get; }                                    // 3
        IUIAutomationElement GetElement(int index);            // 4
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCacheRequest
    {
        void AddProperty(int propertyId);                      // 3
    }

    [ComImport, Guid("e81d1b4e-11c5-42f8-9754-e7036c79f054"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationStructureChangedEventHandler
    {
        void HandleStructureChangedEvent(IntPtr sender, int changeType, IntPtr runtimeId);
    }

    [ComImport, Guid("40cd37d4-c756-4b0c-8c6f-bddfeeb13b50"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationPropertyChangedEventHandler
    {
        void HandlePropertyChangedEvent(IntPtr sender, int propertyId, [MarshalAs(UnmanagedType.Struct)] object newValue);
    }
}
