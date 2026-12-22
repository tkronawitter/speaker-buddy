using System.Globalization;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>What the talk thread knows about the slide show.</summary>
internal enum ShowPhase
{
    /// <summary>PowerPoint answers, or is not running, and no show is followed.</summary>
    Waiting,

    /// <summary>No show is followed and PowerPoint gives no answer.</summary>
    NotResponding,

    /// <summary>A show is followed; the timer lost its time, so the colours stay off until the show ends.</summary>
    TimeLost,

    /// <summary>A show is followed, but its data is stale: the timer is neutral.</summary>
    Stale,

    /// <summary>A show is followed; the clock came back paused after a reconnect.</summary>
    Paused,

    Following,
}

/// <summary>
/// What one tick of <see cref="TalkRunner"/> saw, handed to the tray as one immutable object. The
/// tray makes its texts from it with <see cref="StatusText"/>.
/// </summary>
/// <param name="LocalNow">Local wall time of the tick.</param>
/// <param name="Timer">The timer's last status, or null while there is none.</param>
/// <param name="Marks">Number of accepted marks of the followed show, as in the log.</param>
/// <param name="NotesStart">Start time from the notes: the followed show's, else the open deck's.</param>
/// <param name="Latched">The latch keeps the laptop from starting the clock.</param>
/// <param name="ShowSpent">Nothing in the followed show can start the clock any more.</param>
/// <param name="StartMissed">The start time passed unused in the followed show.</param>
internal sealed record TalkStatus(
    DateTime LocalNow, TimerStatusLine? Timer, ShowPhase Show, int Marks,
    bool AutoStartEnabled, TimeOnly? TrayStart, TimeOnly? NotesStart,
    bool Latched, bool ShowSpent, bool StartMissed)
{
    /// <summary>True while the timer reports 0 and stopped, the only state a start applies to.</summary>
    public bool ClockUntouched => Timer is { Seconds: 0, Run: false };
}

/// <summary>What starts the clock, as far as the laptop can say.</summary>
internal enum StartHint
{
    Off,
    TapTimer,
    Passed,
    AtStartTime,
    FirstSlideChange,
}

/// <summary>
/// The tray's words. The tooltip uses them as they are, the menu through <see cref="Menu"/>, so both
/// always say the same.
/// </summary>
internal static class StatusText
{
    public const string Starting = "starting";
    public const string WaitingForShow = "waiting for the slide show";
    public const string AutoStartOff = "auto-start off, tap the timer to start";

    /// <summary>NotifyIcon throws on a longer text.</summary>
    public const int MaxTooltip = 127;

    public static string Timer(bool connected, bool lost) =>
        connected ? "timer connected"
        : lost ? "timer connection lost, check the USB cable"
        : "waiting for the timer, check the USB cable";

    public static string Show(TalkStatus status, bool connected) => status.Show switch
    {
        ShowPhase.Stale => "colours off until PowerPoint answers",
        ShowPhase.NotResponding => "PowerPoint not responding, check for an open dialog",
        ShowPhase.TimeLost => "following the slide show, colours off until it ends",
        ShowPhase.Paused when MayAdviseTap(status, connected) => "paused after the reconnect, tap the timer to go on",
        ShowPhase.Following or ShowPhase.Paused => "following the slide show, " + status.Marks switch
        {
            0 => "no time marks",
            1 => "1 time mark",
            var marks => $"{marks} time marks",
        },
        _ => WaitingForShow,
    };

    /// <summary>
    /// Decides what the tray promises about the start of the clock. A start is only promised if the
    /// trigger would still make it. Without a timer its firmware and its own state are unknown, so
    /// only what the laptop knows counts.
    /// </summary>
    public static StartHint Hint(TalkStatus status, bool connected)
    {
        var start = status.TrayStart ?? status.NotesStart;
        var timerRefuses = connected
            && status.Timer is { AutoStart: null } or { Seconds: 0, Run: false, AutoStart: false };
        return !status.AutoStartEnabled ? StartHint.Off
            : status.Latched || timerRefuses || status.ShowSpent ? StartHint.TapTimer
            : start is not { } time ? StartHint.FirstSlideChange
            : status.StartMissed || AutoStart.IsPast(status.LocalNow, time) ? StartHint.Passed
            : StartHint.AtStartTime;
    }

    // Only a timer that is there and has reported its clock: any other may be running, after a
    // restart mid-talk for example, and a tap would pause it
    private static bool MayAdviseTap(TalkStatus status, bool connected) => connected && status.Timer is not null;

    /// <summary>What starts the clock, for tooltip and cascade; null where there is nothing safe to say.</summary>
    public static string? Start(TalkStatus status, bool connected, bool lost)
    {
        if (connected ? !status.ClockUntouched : lost)
        {
            return null;
        }

        var hint = Hint(status, connected);
        if (hint is StartHint.Off or StartHint.TapTimer && !MayAdviseTap(status, connected))
        {
            return null;
        }

        var time = Format(status.TrayStart ?? status.NotesStart ?? default);
        return hint switch
        {
            StartHint.Off => AutoStartOff,
            StartHint.TapTimer => "tap the timer to start the clock",
            StartHint.Passed => $"{time} passed, first slide change starts it",
            StartHint.AtStartTime => $"clock starts at {time} ({(status.TrayStart is null ? "notes" : "menu")})",
            _ => "clock starts at the first slide change",
        };
    }

    /// <summary>The first line of the "Start time" cascade: the start text, or why there is none.</summary>
    public static string CascadeLine(TalkStatus? status, bool connected, bool lost) =>
        status is null || (connected && status.Timer is null) ? Menu(Starting)
        : Start(status, connected, lost) is { } start ? Menu(start)
        : connected ? "Clock already started"
        : lost ? "Timer connection lost"
        : Menu(Timer(connected, lost));

    /// <summary>The title of the brightness menu; it says why there is nothing to pick (#9).</summary>
    public static string BrightnessTitle(TalkStatus? status, bool connected) =>
        !connected ? "Timer brightness (no timer connected)"
        : status?.Timer is { Brightness: null } ? "Timer brightness (needs a timer firmware update)"
        : "Timer brightness";

    public static string BrightnessStep(int percent) =>
        percent == Protocol.DefaultBrightness ? $"{percent}% (default)" : $"{percent}%";

    /// <param name="status">The last tick's status, or null before the first one.</param>
    public static string Tooltip(TalkStatus? status, bool connected, bool lost)
    {
        var parts = new List<string>();
        if (status is null)
        {
            parts.Add(Starting);
        }
        else
        {
            parts.Add(Timer(connected, lost));
            if (connected)
            {
                parts.Add(Show(status, connected));
            }

            if (Start(status, connected, lost) is { } start)
            {
                parts.Add(start);
            }
        }

        // Every combination fits (tested); the cut is there because a throw would end the refresh
        var text = "Speaker Buddy: " + string.Join(", ", parts);
        return text.Length <= MaxTooltip ? text : text[..MaxTooltip];
    }

    /// <summary>The menu form: a capital first letter, and a colon for the first comma.</summary>
    public static string Menu(string text)
    {
        var comma = text.IndexOf(", ", StringComparison.Ordinal);
        var line = comma < 0 ? text : $"{text[..comma]}: {text[(comma + 2)..]}";
        return char.ToUpperInvariant(line[0]) + line[1..];
    }

    /// <summary>The menu's version line, without what is not known.</summary>
    public static string Versions(string app, string? firmware, string? port) =>
        "Speaker Buddy" + (app == "unknown" ? string.Empty : $" {app}")
        + (port is null ? string.Empty : ", timer" + (firmware is null ? string.Empty : $" {firmware}") + $" on {port}");

    public static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}
