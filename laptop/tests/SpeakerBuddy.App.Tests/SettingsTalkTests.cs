using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

/// <summary>What the settings file (#11) changes on the wire over a whole talk, and what it must not.</summary>
public sealed class SettingsTalkTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 1, 1, 9, 0, 0, DateTimeKind.Local);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
    private readonly MemoryLog _log = new();

    public SettingsTalkTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // Slides 2 to 4 carry marks up to 20:00: L = 20:00, tolerance 0:45
    private static ShowState Marked(int slide, int number = 1) => new(@"C:\talks\marked.pptx", slide,
        [new(1, false, null), new(2, false, "## 5:00"), new(3, false, "## 10:00"), new(4, false, "## 20:00")], number);

    // One mark below 5:00: the deck gives no talk length
    private static ShowState Short(int slide, int number) => new(@"C:\talks\short.pptx", slide,
        [new(1, false, null), new(2, false, "## 2:00")], number);

    /// <summary>A talk step by step, one second and one poll each; keeps every line sent to the timer.</summary>
    private sealed class Talk : IDisposable
    {
        private readonly FakeTimerLink _link = new();
        private readonly TalkRunner _runner;
        private ShowState? _show;
        private bool _busy;
        private TimeSpan _now;

        public Talk(MemoryLog log, Func<TalkSettings>? settings) =>
            _runner = new TalkRunner(null, log.Write, poll: () => _busy ? new PollResult(false, null) : new PollResult(true, _show), link: _link,
                clock: () => _now, settings: settings);

        public string[] Lines => [.. _link.Sent.Select(Protocol.Serialize)];

        public void Connect() => _link.RaiseConnected("COM7");

        public void Disconnect() => _link.RaiseDisconnected();

        public void Step(ShowState? show, int seconds, bool run)
        {
            _show = show;
            _link.RaiseStatus(new TimerStatusLine(seconds, run));
            _now += TimeSpan.FromSeconds(1);
            _runner.PollOnce();
            _runner.Tick(_now, T0 + _now);
        }

        /// <summary>PowerPoint gives no answer for longer than the 5 s after which its data is stale.</summary>
        public void Stale(ShowState show, int fromSeconds)
        {
            _busy = true;
            for (var i = 0; i < 8; i++)
            {
                Step(show, fromSeconds + i, true);
            }

            _busy = false;
        }

        public string[] StepLines(ShowState? show, int seconds)
        {
            _link.Clear();
            Step(show, seconds, true);
            return Lines;
        }

        public void Dispose() => _runner.Dispose();
    }

    // Before the show, early, on time, overdue, late, a reconnect, the end, and a deck without a length
    private string[] WholeTalk(Func<TalkSettings>? settings)
    {
        using var talk = new Talk(_log, settings);
        talk.Step(null, 0, false);
        talk.Connect();
        talk.Step(null, 0, false);
        talk.Step(Marked(1), 0, false);
        talk.Step(Marked(1), 1, true);
        talk.Step(Marked(2), 254, true);
        talk.Step(Marked(2), 255, true);
        talk.Step(Marked(3), 645, true);
        talk.Step(Marked(3), 1245, true);
        talk.Step(Marked(3), 1246, true);
        talk.Step(Marked(4), 1250, true);
        talk.Disconnect();
        talk.Connect();
        talk.Step(Marked(4), 1252, false);
        talk.Step(Marked(4), 1253, true);
        talk.Step(null, 1254, true);
        talk.Step(null, 1255, true);
        talk.Step(Short(1, 2), 0, false);
        talk.Step(Short(2, 2), 166, true);
        talk.Step(null, 167, true);
        return talk.Lines;
    }

    // Taken from the program before the settings file existed (a7d4d3d)
    private static readonly string[] Before =
    [
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"L":null}""",
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"L":1200}""",
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"c":"#C00000","d":-46}""",
        """{"v":1,"c":"#00A000","d":null}""",
        """{"v":1,"c":"#00A000","d":null}""",
        """{"v":1,"c":"#00A000","d":null}""",
        """{"v":1,"c":"#8000A0","d":46}""",
        """{"v":1,"c":"#8000A0","d":50}""",
        """{"v":1,"L":1200}""",
        """{"v":1,"c":"#8000A0","d":50}""",
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"c":"#8000A0","d":50}""",
        """{"v":1,"state":"ended"}""",
        """{"v":1,"L":null}""",
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"L":null}""",
        """{"v":1,"c":"#000000","d":null}""",
        """{"v":1,"c":"#8000A0","d":46}""",
        """{"v":1,"state":"ended"}""",
        """{"v":1,"L":null}""",
    ];

    [Fact]
    public void Without_settings_every_line_is_as_before()
    {
        Assert.Equal(Before, WholeTalk(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_a_file_and_with_the_untouched_new_file_every_line_is_as_before(bool created)
    {
        var path = Path.Combine(_folder, "settings.ini");
        if (created)
        {
            SettingsFile.Create(path);
        }

        using var watcher = new SettingsWatcher(path, _log.Write);
        watcher.Check(TimeSpan.Zero);
        watcher.Check(TimeSpan.FromSeconds(1));

        Assert.Equal(Before, WholeTalk(() => watcher.Current.Settings));
        Assert.Contains(created ? "settings: loaded: defaults" : "settings: defaults apply (no settings file)", _log.Lines);
    }

    private static readonly TalkSettings Own =
        new(10, 1800, new ColorScheme("#000000", "#006000", "#0000C0", "#A00000"));

    // Everything that can change does, right after the show started; the talk goes on as if nothing
    // had happened, also after a reconnect
    [Fact]
    public void A_change_during_a_show_waits_for_the_next_show()
    {
        var settings = TalkSettings.Default;
        using var unchanged = new Talk(_log, null);
        using var changed = new Talk(_log, () => settings);
        foreach (var talk in new[] { unchanged, changed })
        {
            talk.Connect();
            talk.Step(Short(1, 1), 0, true);
            settings = Own;
            talk.Step(Short(2, 1), 90, true);
            talk.Step(Short(2, 1), 91, true);
            talk.Disconnect();
            talk.Connect();
            talk.Step(Short(2, 1), 95, true);

            // And a change that comes while PowerPoint gives no answer
            settings = TalkSettings.Default;
            talk.Step(Short(2, 1), 96, true);
            settings = Own;
            talk.Stale(Short(2, 1), 97);
            talk.Step(Short(2, 1), 105, true);

            // The start belongs to the second talk's default settings again
            settings = TalkSettings.Default;
        }

        Assert.Equal(unchanged.Lines, changed.Lines);
        Assert.Contains("""{"v":1,"c":"#00A000","d":null}""", changed.Lines);

        // The next show, here without a pause in between, takes all of it: length, tolerance, colour
        settings = Own;
        Assert.Equal(
            ["""{"v":1,"L":1800}""", """{"v":1,"c":"#0000C0","d":-30}"""],
            changed.StepLines(Short(2, 2), 90));
        Assert.Contains("talk length 1800 s from SettingsFile", _log.Lines);
    }

    // The default length must not reach the timer before a show starts, and goes with it
    [Fact]
    public void The_default_length_belongs_to_the_show()
    {
        using var talk = new Talk(_log, () => Own);
        talk.Connect();
        talk.Step(null, 0, false);
        Assert.Equal(["""{"v":1,"L":null}""", """{"v":1,"c":"#000000","d":null}"""], talk.Lines);

        Assert.Contains("""{"v":1,"L":1800}""", talk.StepLines(Short(1, 1), 1));
        Assert.Contains("""{"v":1,"L":null}""", talk.StepLines(null, 2));
    }
}
