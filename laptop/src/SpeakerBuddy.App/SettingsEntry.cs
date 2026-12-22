using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>
/// The tray's "Open settings" (#11): its text says whether the file is used as written, a click opens
/// the file and creates it first if there is none. The file system and the shell are only touched on a
/// thread of the click's own, so a folder that does not answer never freezes the menu.
/// </summary>
/// <param name="current">Returns the state of the file without waiting.</param>
/// <param name="openFile">Opens a file in its associated program or a folder.</param>
internal sealed class SettingsEntry(Func<SettingsSnapshot> current, Action<string> openFile, Action<string> log)
{
    private int _opening;
    private volatile bool _failed;

    /// <summary>True while a click is still being served; another click then does nothing.</summary>
    internal bool Opening => Volatile.Read(ref _opening) != 0;

    /// <summary>The menu text.</summary>
    public string Text
    {
        get
        {
            var settings = current();

            // A single & in a menu text is not shown, it marks the access key
            return _failed
                ? SettingsText.NotOpened(Path.GetDirectoryName(settings.Path)!.Replace("&", "&&", StringComparison.Ordinal))
                : SettingsText.OpenEntry(settings.Problems, settings.Unreadable is not null);
        }
    }

    public void Open()
    {
        if (Interlocked.Exchange(ref _opening, 1) != 0)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            try
            {
                CreateAndOpen(current().Path);
            }
            finally
            {
                Volatile.Write(ref _opening, 0);
            }
        })
        { IsBackground = true, Name = "open settings" };

        // The shell wants the same kind of thread as the tray's own
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    // The file, else its folder, else the entry names the folder; never a dialog
    private void CreateAndOpen(string file)
    {
        log("settings opened from the tray");
        Try("creating the settings file", () =>
        {
            if (!File.Exists(file))
            {
                SettingsFile.Create(file);
            }
        });
        _failed = !Try("opening the settings", () => openFile(file))
            && !Try("opening the settings folder", () => openFile(Path.GetDirectoryName(file)!));
    }

    // Every exception: on this thread one that gets out would end the program mid-talk
    private bool Try(string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e)
        {
            log($"{what} failed: {e.Message}");
            return false;
        }
    }
}
