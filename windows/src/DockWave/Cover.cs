// Dock Wave · the "Cover" colour: the two strongest colours of the cover of whatever is playing (a song's album art,
// a video's thumbnail), read through Windows' media controls (point 9 of the Mac update of 2026-12-16).
// Needs: Windows.Media.Control (Windows 10 1809 or later), WallpaperColour.Strongest. Gives: Colours, Blocked, OnChange.
using System.Security.Cryptography;
using Windows.Media.Control;
using Windows.Storage.Streams;
using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using MediaManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace DockWave;

/// Follows the cover of what is playing. Looks when switched on, whenever Windows says the media or the playing app
/// changed, and every 3 s besides (as the Mac does), one look at a time. Only a playing app counts; with none playing,
/// or no picture, the last cover's colours stay. A picture counts once it has loaded, keyed by its bytes: a new title
/// that still carries the old picture changes nothing until its own picture arrives.
public sealed class CoverColour
{
    /// The last cover's two colours; null until the first cover is read.
    public Rgb[]? Colours { get; private set; }
    /// Windows refused the media controls (privacy settings or policy).
    public bool Blocked { get; private set; }
    /// One line for the status file.
    public string Status { get; private set; } = "off";
    /// A new cover's colours are in (called on the menu's thread).
    public Action? OnChange;

    private readonly SynchronizationContext ui;
    private System.Windows.Forms.Timer? timer;
    private MediaManager? manager;
    private readonly List<MediaSession> watched = new();
    private bool running, busy, again;
    private string lastKey = "";

    public CoverColour() { ui = SynchronizationContext.Current ?? new SynchronizationContext(); }

    public void Start()
    {
        if (running) return;
        running = true;
        timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += (_, _) => Look();
        timer.Start();
        _ = Connect();
    }

    /// Cover isn't chosen any more, or Dock Wave is off: stop looking. The last colours are kept.
    public void Stop()
    {
        if (!running) return;
        running = false;
        timer?.Stop(); timer?.Dispose(); timer = null;
        again = false;                                        // a look still in flight ends quietly
        Unwatch();
        if (manager != null) { manager.SessionsChanged -= Changed; manager.CurrentSessionChanged -= Changed; manager = null; }
        Status = "off";
    }

    private async Task Connect()
    {
        try
        {
            var m = await MediaManager.RequestAsync();
            ui.Post(_ =>
            {
                // switched off meanwhile, or a quick off-and-on already connected
                if (!running || manager != null) return;
                manager = m;
                m.SessionsChanged += Changed; m.CurrentSessionChanged += Changed;
                Rewatch();
                Blocked = false;
                Look();
            }, null);
        }
        catch (UnauthorizedAccessException) { ui.Post(_ => { Blocked = true; Status = Refused; }, null); }
        catch (Exception e) { ui.Post(_ => Status = $"media controls not available: {e.Message}", null); }
    }
    private const string Refused = "blocked by Windows";
    private static string Hexes(Rgb[] cs) => string.Join(" ", cs.Select(c => c.Hex));

    // Windows' events come on other threads: everything is handled on the menu's thread
    private void Changed(MediaManager s, object e) => ui.Post(_ => { if (running) { Rewatch(); Look(); } }, null);
    private void MediaChanged(MediaSession s, object e) => ui.Post(_ => { if (running) Look(); }, null);

    private void Rewatch()
    {
        Unwatch();
        if (manager == null) return;
        try
        {
            foreach (var s in manager.GetSessions())
            {
                s.MediaPropertiesChanged += MediaChanged; s.PlaybackInfoChanged += MediaChanged;
                watched.Add(s);
            }
        }
        catch { }
    }
    private void Unwatch()
    {
        foreach (var s in watched) { try { s.MediaPropertiesChanged -= MediaChanged; s.PlaybackInfoChanged -= MediaChanged; } catch { } }
        watched.Clear();
    }

    private void Look()
    {
        if (!running || manager == null) return;
        if (busy) { again = true; return; }
        busy = true;
        var m = manager; var last = lastKey;
        Task.Run(async () =>
        {
            string status; Rgb[]? found = null; string? key = null;
            try
            {
                // the app Windows shows first, if it's playing, else the first other one that is
                var current = m.GetCurrentSession();
                var sessions = m.GetSessions().ToList();
                if (current != null) sessions.Insert(0, current);
                var playing = sessions.FirstOrDefault(s =>
                {
                    try { return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
                    catch { return false; }
                });
                if (playing == null) status = "nothing playing (last colours kept)";
                else
                {
                    var props = await playing.TryGetMediaPropertiesAsync();
                    string app = playing.SourceAppUserModelId;
                    if (props?.Thumbnail == null) status = $"{app}: no picture yet (last colours kept)";
                    else
                    {
                        byte[] bytes;
                        using (var stream = await props.Thumbnail.OpenReadAsync())
                        {
                            using var reader = new DataReader(stream.GetInputStreamAt(0));
                            uint n = await reader.LoadAsync((uint)Math.Min(stream.Size, 20_000_000));
                            bytes = new byte[n]; reader.ReadBytes(bytes);
                        }
                        key = Convert.ToHexString(SHA1.HashData(bytes));
                        if (key == last) { status = $"{app}: \"{props.Title}\""; key = null; }
                        else
                        {
                            using var ms = new MemoryStream(bytes);
                            using var img = WallpaperColour.LoadThumbnail(ms);
                            found = img == null ? null : WallpaperColour.Strongest(img, null);
                            status = $"{app}: \"{props.Title}\"";
                            if (found == null) key = null;
                        }
                    }
                }
            }
            catch (UnauthorizedAccessException) { status = Refused; }
            catch (Exception e) { status = $"couldn't read the cover: {e.Message}"; }   // tried again at the next look
            ui.Post(_ =>
            {
                busy = false;
                if (!running) return;
                Status = status;
                Blocked = status == Refused;                  // the menu's line goes at the first look that isn't refused
                if (found != null && key != null)
                {
                    lastKey = key; Colours = found;
                    OnChange?.Invoke();
                }
                if (Colours != null) Status += $"  colours {Hexes(Colours)}";
                if (again) { again = false; Look(); }
            }, null);
        });
    }
}
