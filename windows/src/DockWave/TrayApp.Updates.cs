// Dock Wave · the tray app's side of updates: the daily check, "Check for Updates…", the offer and the notification.
// Holds: what the person sees. Needs: Updater.cs (the check, the download and the setup), the tray icon (TrayApp.cs).
using System.Windows.Forms;
using static DockWave.Native;

namespace DockWave;

internal sealed partial class TrayApp
{
    /// The daily check: silent unless it finds something. Then it installs by itself, or says so once in a notification.
    private async void AutoCheck()
    {
        if (!settings.AutoCheckUpdates || updater.Busy || !Updater.DueForCheck()) return;
        if (await updater.Check() != Updater.Outcome.Available || updater.Found is not { } rel) return;
        if (settings.AutoInstallUpdates) { InstallUpdate(); return; }
        if (notifiedVersion == rel.Text) return;
        notifiedVersion = rel.Text;
        Notify($"Dock Wave {rel.Text} is available", "Click here, or open the menu, to install it.");
    }

    /// "Check for Updates…": always says what it found.
    private async void CheckByHand()
    {
        if (updater.Busy) return;
        var outcome = await updater.Check();
        if (outcome == Updater.Outcome.Available) { OfferUpdate(); return; }
        ShowDialog(new TaskDialogPage
        {
            Caption = "Dock Wave",
            Heading = outcome == Updater.Outcome.UpToDate ? $"Dock Wave {Updater.CurrentText} is up to date" : "Couldn't reach GitHub",
            Text = outcome == Updater.Outcome.UpToDate ? "" : "Dock Wave keeps working as it is. Try again when you're online.",
            Icon = outcome == Updater.Outcome.UpToDate ? TaskDialogIcon.Information : TaskDialogIcon.Warning,
            Buttons = { TaskDialogButton.OK },
        });
    }

    /// The offer: Install now, Later (asked again at the next check), or What's new (the release on GitHub).
    private void OfferUpdate()
    {
        if (updater.Found is not { } rel || updater.Busy) return;
        var install = new TaskDialogButton("Install now");
        var later = new TaskDialogButton("Later");
        var notes = new TaskDialogButton("What's new") { AllowCloseDialog = false };
        notes.Click += (_, _) => OpenUri(rel.NotesUrl);
        var page = new TaskDialogPage
        {
            Caption = "Dock Wave",
            Heading = $"Dock Wave {rel.Text} is available",
            Text = $"You have {Updater.CurrentText}. Dock Wave closes for a moment while it updates, then opens again. Your settings stay as they are.",
            Icon = TaskDialogIcon.Information,
            Buttons = { install, later, notes },
            DefaultButton = install,
        };
        if (ShowDialog(page) == install) InstallUpdate();
    }

    private async void InstallUpdate()
    {
        if (await updater.Install())
        {
            // the setup waits for this copy to quit, then replaces it and opens the new one
            Quit();
            return;
        }
        if (updater.FailReason is string why) Notify("Dock Wave couldn't update", why + " It keeps working as it is.");
    }

    private TaskDialogButton? ShowDialog(TaskDialogPage page)
    {
        SetForegroundWindow(Handle);
        try { return TaskDialog.ShowDialog(Handle, page, TaskDialogStartupLocation.CenterScreen); }
        catch { return null; }
    }

    /// A notification from the tray icon (a click on it opens the update offer).
    private void Notify(string title, string text)
    {
        if (!iconAdded) return;
        var nid = NotifyData();
        nid.uFlags = NIF_INFO; nid.szInfoTitle = title; nid.szInfo = text; nid.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }
}
