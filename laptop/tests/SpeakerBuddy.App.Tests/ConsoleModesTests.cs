using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public sealed class ConsoleModesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public ConsoleModesTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Writes a deck with one notes text per slide (null for a slide without notes).</summary>
    private string Deck(params string?[] notes)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.pptx");
        TestDeckFile.Write(path, notes);
        return path;
    }

    [Fact]
    public void Check_lists_a_clean_deck_and_exits_0()
    {
        var deck = Deck(null, "## 10:00", "## 20:00");

        var code = ConsoleModes.Check(deck, 1800, _output, _error);

        Assert.Equal(0, code);
        Assert.Equal(DeckCheck.Format(DeckCheck.Run(DeckReader.Read(deck), 1800)) + Environment.NewLine, _output.ToString());
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public void Check_exits_1_when_it_reports_problems()
    {
        var deck = Deck("## 10:75", "## 20:00");

        var code = ConsoleModes.Check(deck, null, _output, _error);

        Assert.Equal(1, code);
        Assert.Contains("## 10:75", _output.ToString());
    }

    [Fact]
    public void Check_exits_2_for_a_file_it_cannot_read()
    {
        var path = Path.Combine(_folder, "deck.pptx");
        File.WriteAllText(path, "not a deck");

        var code = ConsoleModes.Check(path, null, _output, _error);

        Assert.Equal(2, code);
        Assert.StartsWith($"Cannot read {path}: ", _error.ToString());
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public void Check_exits_2_for_a_missing_file()
    {
        var path = Path.Combine(_folder, "missing.pptx");

        Assert.Equal(2, ConsoleModes.Check(path, null, _output, _error));
        Assert.StartsWith($"Cannot read {path}: ", _error.ToString());
    }

    [Fact]
    public void Demo_sends_the_pattern_until_stopped_then_the_end_line()
    {
        var link = new FakeTimerLink();
        using var stop = new CancellationTokenSource();
        var now = TimeSpan.FromMinutes(5);
        var steps = 0;

        var code = ConsoleModes.Demo(link, _output, stop.Token, () => now, () =>
        {
            now += TimeSpan.FromSeconds(1);
            if (++steps == DemoSequence.StepSeconds + 1)
            {
                stop.Cancel();
            }
        });

        Assert.Equal(0, code);
        Assert.True(link.Started);
        var expected = Enumerable.Range(0, DemoSequence.StepSeconds + 1)
            .Select(s => (ProtocolLine)DemoSequence.At(s, ColorScheme.Default))
            .Append(new EndedLine());
        Assert.Equal(expected, link.Sent);

        // Neutral for the first step, then green on plan
        var neutral = DemoSequence.At(0, ColorScheme.Default);
        var green = DemoSequence.At(DemoSequence.StepSeconds, ColorScheme.Default);
        Assert.Equal(
            [
                $"demo running (speaker-buddy {AppVersion.Current}), Ctrl+C to stop",
                $"sent colour {neutral.Color} deviation none",
                $"sent colour {green.Color} deviation {green.Deviation}",
            ],
            _output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Demo_reports_only_changes_of_the_sent_state()
    {
        var link = new FakeTimerLink();
        using var stop = new CancellationTokenSource();
        var now = TimeSpan.FromMinutes(5);
        var steps = 0;

        // The clock stands still, so the same state goes out every step but is reported once
        ConsoleModes.Demo(link, _output, stop.Token, () => now, () =>
        {
            if (++steps == 4)
            {
                stop.Cancel();
            }
        });

        Assert.Equal(5, link.Sent.Count);
        Assert.Single(_output.ToString().Split(Environment.NewLine), l => l.StartsWith("sent colour ", StringComparison.Ordinal));
    }

    [Fact]
    public void Demo_reports_the_timer_and_sends_the_length_on_connect()
    {
        var link = new FakeTimerLink();
        using var stop = new CancellationTokenSource();

        ConsoleModes.Demo(link, _output, stop.Token, () => TimeSpan.Zero, () =>
        {
            link.RaiseConnected("COM4");
            link.RaiseFirmware(new FirmwareLine("v0.1.0"));
            link.RaiseFirmware(new FirmwareLine("v0.1.0"));
            link.RaiseStatus(new TimerStatusLine(5, true));
            link.RaiseStatus(new TimerStatusLine(5, true));
            link.RaiseStatus(new TimerStatusLine(6, true));
            link.RaiseDisconnected();
            stop.Cancel();
        });

        var text = _output.ToString();
        Assert.Contains($"connected on COM4{Environment.NewLine}", text);
        Assert.Contains(new LengthLine(DemoSequence.LengthSeconds), link.Sent);
        Assert.Single(text.Split(Environment.NewLine), l => l == "timer firmware v0.1.0");
        Assert.Single(text.Split(Environment.NewLine), l => l == "timer t=5 run=True");
        Assert.Contains($"timer t=6 run=True{Environment.NewLine}", text);
        Assert.Contains($"disconnected, waiting for the timer{Environment.NewLine}", text);
    }

    [Fact]
    public void A_stopped_demo_sends_only_the_end_line()
    {
        var link = new FakeTimerLink();
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        ConsoleModes.Demo(link, _output, stop.Token, () => TimeSpan.Zero, () => { });

        Assert.Equal(new ProtocolLine[] { new EndedLine() }, link.Sent);
    }

    private sealed class FailingLink : ITimerLink
    {
        public event Action<string>? Connected { add { } remove { } }

        public event Action? Disconnected { add { } remove { } }

        public event Action<TimerStatusLine>? StatusReceived { add { } remove { } }

        public event Action<FirmwareLine>? FirmwareReceived { add { } remove { } }

        public bool ReleasePending => false;

        public void Start()
        {
        }

        public bool Send(ProtocolLine line) => false;

        public void Dispose()
        {
        }
    }

    [Fact]
    public void A_state_the_link_could_not_send_is_not_reported()
    {
        using var stop = new CancellationTokenSource();

        ConsoleModes.Demo(new FailingLink(), _output, stop.Token, () => TimeSpan.Zero, stop.Cancel);

        Assert.DoesNotContain("sent colour", _output.ToString());
    }

    // Settings file (#11)

    [Fact]
    public void Check_uses_the_settings_and_lists_their_problems_without_counting_them()
    {
        var file = Path.Combine(_folder, "settings.ini");
        File.WriteAllText(file, "tolerance = 1:30\ndefault talk length = 45\ncolour ahead = red\n");

        var code = ConsoleModes.Check(Deck("## 1:00"), null, _output, _error, SettingsFile.Load(file));

        Assert.Equal(0, code);
        Assert.EndsWith(
            $"""
            0 problems
            Settings ({file}):
              line 3 not used, all three default colours apply: colour ahead must look like #C00000, found "red"

            """.ReplaceLineEndings(), _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Talk length 45:00 from the settings file, tolerance 1:30 from the settings file", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Check_says_that_the_settings_cannot_be_read_and_uses_the_defaults()
    {
        var file = Path.Combine(_folder, "settings.ini");
        File.WriteAllText(file, "tolerance = 1:30\n" + new string('#', SettingsFile.MaxBytes));

        Assert.Equal(0, ConsoleModes.Check(Deck("## 1:00"), 600, _output, _error, SettingsFile.Load(file)));

        Assert.Contains(", tolerance 0:45" + Environment.NewLine, _output.ToString(), StringComparison.Ordinal);
        Assert.EndsWith(
            "  file cannot be used, the defaults apply: it is larger than 64 KB. Delete it and choose \"Open settings\" for a new one"
            + Environment.NewLine, _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Demo_shows_the_colours_of_the_settings()
    {
        var link = new FakeTimerLink();
        using var stop = new CancellationTokenSource();
        var now = TimeSpan.Zero;
        var own = SettingsSnapshot.From("settings.ini", "colour on plan = #006000"u8.ToArray());

        ConsoleModes.Demo(link, _output, stop.Token, () => now, () =>
        {
            now += TimeSpan.FromSeconds(DemoSequence.StepSeconds);
            if (now.TotalSeconds > DemoSequence.StepSeconds)
            {
                stop.Cancel();
            }
        }, own);

        Assert.Contains(new StateLine("#006000", 0), link.Sent);
        Assert.StartsWith("demo running ", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Demo_says_first_which_settings_it_does_not_use()
    {
        using var stop = new CancellationTokenSource();
        var settings = SettingsSnapshot.From("settings.ini", "colour on plan = #00D900"u8.ToArray());

        ConsoleModes.Demo(new FakeTimerLink(), _output, stop.Token, () => TimeSpan.Zero, stop.Cancel, settings);

        var lines = _output.ToString().Split(Environment.NewLine);
        Assert.Equal(
            [
                "Settings (settings.ini):",
                "  line 1 not used, all three default colours apply: colour on plan #00D900 is too bright for the digits, choose a darker colour",
            ],
            lines[..2]);
        Assert.StartsWith("demo running ", lines[2], StringComparison.Ordinal);
    }
}
