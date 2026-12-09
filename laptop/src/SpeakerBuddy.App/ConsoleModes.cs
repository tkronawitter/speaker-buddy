using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>
/// The console modes --check and --demo, writing to the given writers instead of the console so
/// the tests run them without a console, a board or a real clock.
/// </summary>
internal static class ConsoleModes
{
    /// <summary>Exit code 0 without problems, 1 with problems, 2 when the deck cannot be read.</summary>
    public static int Check(string path, int? length, TextWriter output, TextWriter error)
    {
        IReadOnlyList<SlideNotes> slides;
        try
        {
            slides = DeckReader.Read(path);
        }
        catch (Exception e) when (DeckReader.IsUnreadable(e))
        {
            error.WriteLine($"Cannot read {path}: {e.Message}");
            return 2;
        }

        var result = DeckCheck.Run(slides, length);
        output.WriteLine(DeckCheck.Format(result));
        return result.ProblemCount == 0 ? 0 : 1;
    }

    /// <summary>
    /// Sends the demo pattern once per <paramref name="wait"/> until <paramref name="stop"/> is
    /// cancelled, then the end line. Returns 0.
    /// </summary>
    /// <param name="elapsed">
    /// The monotonic clock the pattern follows (a <see cref="System.Diagnostics.Stopwatch"/>), so a
    /// wall-clock step never moves the pattern (#74).
    /// </param>
    /// <param name="wait">Waits for the next step; returns early once <paramref name="stop"/> is cancelled.</param>
    public static int Demo(ITimerLink link, TextWriter output, CancellationToken stop, Func<TimeSpan> elapsed, Action wait)
    {
        TimerStatusLine? lastStatus = null;

        link.Connected += port =>
        {
            output.WriteLine($"connected on {port}");
            link.Send(new LengthLine(DemoSequence.LengthSeconds));
        };
        link.Disconnected += () => output.WriteLine("disconnected, waiting for the timer");
        link.StatusReceived += status =>
        {
            if (status != lastStatus)
            {
                output.WriteLine(status.AutoStart is { } auto
                    ? $"timer t={status.Seconds} run={status.Run} auto={auto}"
                    : $"timer t={status.Seconds} run={status.Run}");
                lastStatus = status;
            }
        };

        string? lastFirmware = null;
        link.FirmwareReceived += firmware =>
        {
            if (firmware.Version != lastFirmware)
            {
                output.WriteLine($"timer firmware {firmware.Version}");
                lastFirmware = firmware.Version;
            }
        };

        output.WriteLine($"demo running (speaker-buddy {AppVersion.Current}), Ctrl+C to stop");
        link.Start();

        var started = elapsed();
        StateLine? lastSent = null;
        while (!stop.IsCancellationRequested)
        {
            var seconds = (int)(elapsed() - started).TotalSeconds;
            var state = DemoSequence.At(seconds, ColorScheme.Default);
            if (link.Send(state) && state != lastSent)
            {
                output.WriteLine($"sent colour {state.Color} deviation {state.Deviation?.ToString() ?? "none"}");
                lastSent = state;
            }

            wait();
        }

        link.Send(new EndedLine());
        return 0;
    }
}
