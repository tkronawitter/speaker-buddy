using System.Runtime.InteropServices;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

// #136: before F5 the source reports the session start of the deck open in front, read from its
// file, so the tray shows it; a followed show makes no extra call for it (#76)
public sealed class PowerPointSourceOpenDeckTests : IDisposable
{
    private const int MsoTrue = -1;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
    private readonly MemoryLog _log = new();
    private readonly FakeApplication _application = new();
    private readonly PowerPointSource _source;
    private TimeSpan _now;
    private bool _closed;

    public PowerPointSourceOpenDeckTests()
    {
        Directory.CreateDirectory(_folder);
        _source = new PowerPointSource(_log.Write,
            () => _closed ? throw new COMException("Operation unavailable", unchecked((int)0x800401E3)) : _application,
            () => _now);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string DeckFile(params string?[] notes)
    {
        var path = Path.Combine(_folder, "talk.pptx");
        TestDeckFile.Write(path, notes);
        return path;
    }

    // Two slides over COM with other notes than the file, so a COM read would show
    private static FakePresentation Deck(string name, int saved = MsoTrue) =>
        new(name, FakeSlide.WithNotes(1, "com 1"), FakeSlide.WithNotes(2, "## session start 23:59")) { Saved = saved };

    private PollResult PollLater()
    {
        _now += PowerPointSource.OpenDeckInterval;
        return _source.Poll();
    }

    [Fact]
    public void A_saved_local_deck_reports_its_session_start_before_the_show()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));

        var result = _source.Poll();

        Assert.Equal(new PollResult(true, null, new SessionStart(2, new TimeOnly(9, 30))), result);
        Assert.StartsWith($"open deck {path}: session start 9:30 from the notes on slide 2, read from the file in ",
            _log.Lines.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_deck_without_a_session_start_reports_none_once()
    {
        var path = DeckFile("## 1:00", null);
        _application.OpenDeck(Deck(path));

        _source.Poll();
        var later = PollLater();

        Assert.Equal(new PollResult(true, null), later);
        Assert.StartsWith($"open deck {path}: no session start", _log.Lines.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unchanged_deck_is_read_once_and_looked_at_once_a_second()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));

        _source.Poll();
        var calls = _application.OpenDeckCalls;
        _source.Poll();
        _source.Poll();
        Assert.Equal(calls, _application.OpenDeckCalls);

        var later = PollLater();
        Assert.True(_application.OpenDeckCalls > calls);
        Assert.Equal(new TimeOnly(9, 30), later.OpenDeckStart!.Time);
        Assert.Single(_log.Lines);
    }

    [Fact]
    public void Switching_between_two_decks_reads_each_on_its_change()
    {
        var first = DeckFile(null, "## session start 9:30");
        var secondPath = Path.Combine(_folder, "other.pptx");
        TestDeckFile.Write(secondPath, "## session start 14:00", null);
        var a = _application.OpenDeck(Deck(first));
        var b = _application.OpenDeck(Deck(secondPath));

        var onB = _source.Poll();
        _application.Front = a;
        var onA = PollLater();
        _application.Front = b;
        var backOnB = PollLater();

        Assert.Equal(new TimeOnly(14, 0), onB.OpenDeckStart!.Time);
        Assert.Equal(new TimeOnly(9, 30), onA.OpenDeckStart!.Time);
        Assert.Equal(new TimeOnly(14, 0), backOnB.OpenDeckStart!.Time);
    }

    // A scanner or sync client holding the file right after a save: tried again, logged once
    [Fact]
    public void A_file_held_by_another_program_is_tried_again_and_logged_once()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));

        PollResult held1, held2;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            held1 = _source.Poll();
            held2 = PollLater();
        }

        var free = PollLater();

        Assert.Null(held1.OpenDeckStart);
        Assert.Null(held2.OpenDeckStart);
        Assert.Equal(new TimeOnly(9, 30), free.OpenDeckStart!.Time);
        Assert.Equal(2, _log.Lines.Count);
        Assert.StartsWith($"open deck {path}: session start shown once the slide show runs, the file could not be read: ",
            _log.Lines[0], StringComparison.Ordinal);
    }

    // A share can block for its timeout once the network is gone: never touched before the show
    [Fact]
    public void A_deck_on_a_share_is_not_read_before_the_show()
    {
        _application.OpenDeck(Deck(@"\\nas\talks\talk.pptx"));

        var result = _source.Poll();

        Assert.Null(result.OpenDeckStart);
        Assert.Equal(@"open deck \\nas\talks\talk.pptx: session start shown once the slide show runs (not saved on a local drive)",
            _log.Lines.Single());
    }

    [Fact]
    public void A_powerpoint_that_keeps_failing_drops_the_value()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));
        _source.Poll();

        _application.FrontBusy = new MissingMemberException("Could not get dispatch ID for ActivePresentation (error: 0x8001010A)");
        for (var i = 1; i < PowerPointSource.MaxFailedLooks; i++)
        {
            Assert.NotNull(PollLater().OpenDeckStart);
        }

        Assert.Null(PollLater().OpenDeckStart);
    }

    [Fact]
    public void A_save_that_changes_the_notes_is_read_again()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));
        _source.Poll();

        TestDeckFile.Write(path, null, "## session start 11:05 and more");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var none = PollLater();
        TestDeckFile.Write(path, "## session start 11:05", null);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
        var changed = PollLater();

        Assert.Null(none.OpenDeckStart);
        Assert.Equal(new SessionStart(1, new TimeOnly(11, 5)), changed.OpenDeckStart);
        Assert.Equal(3, _log.Lines.Count);
    }

    [Fact]
    public void An_unsaved_or_cloud_deck_reports_none_and_says_so_once()
    {
        var path = DeckFile(null, "## session start 9:30");
        var deck = _application.OpenDeck(Deck(path, saved: 0));

        var unsaved = _source.Poll();
        PollLater();
        _application.OpenDeck(Deck("https://d.docs.live.net/0/talk.pptx"));
        var cloud = PollLater();
        _application.Front!.Saved = 0;
        PollLater();

        Assert.Null(unsaved.OpenDeckStart);
        Assert.Null(cloud.OpenDeckStart);
        Assert.Equal(
            [
                $"open deck {path}: session start shown once the slide show runs (unsaved changes)",
                "open deck https://d.docs.live.net/0/talk.pptx: session start shown once the slide show runs (not saved on a local drive)",
            ],
            _log.Lines);

        // Saving the local deck reads its file
        _application.Front = deck;
        deck.Saved = MsoTrue;
        Assert.Equal(new TimeOnly(9, 30), PollLater().OpenDeckStart!.Time);
    }

    [Fact]
    public void A_file_with_another_slide_count_reports_none()
    {
        var path = DeckFile("## session start 9:30");
        _application.OpenDeck(Deck(path));

        var result = _source.Poll();

        Assert.Null(result.OpenDeckStart);
        Assert.Equal($"open deck {path}: session start shown once the slide show runs: the file has 1 slides, PowerPoint 2",
            _log.Lines.Single());
    }

    [Fact]
    public void A_busy_powerpoint_keeps_the_value_and_the_poll_ok()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));
        _source.Poll();

        _application.FrontBusy = new COMException("Call was rejected by callee.");
        var busy = PollLater();

        Assert.Equal(new PollResult(true, null, new SessionStart(2, new TimeOnly(9, 30))), busy);
        Assert.Single(_log.Lines);
    }

    [Fact]
    public void No_deck_open_reports_none_without_a_line()
    {
        var result = _source.Poll();

        _application.Front = Deck("ignored");
        _application.FrontBusy = new COMException("No active presentation.");
        _application.Open.All.Add(_application.Front);
        PollLater();

        Assert.Equal(new PollResult(true, null), result);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public void Closing_the_last_deck_or_powerpoint_clears_the_value()
    {
        var path = DeckFile(null, "## session start 9:30");
        _application.OpenDeck(Deck(path));
        _source.Poll();

        _application.Open.All.Clear();
        _application.Front = null;
        Assert.Null(PollLater().OpenDeckStart);

        _application.OpenDeck(Deck(path));
        Assert.NotNull(PollLater().OpenDeckStart);

        // PowerPoint closed: none, and the deck is read anew when it is back
        _closed = true;
        Assert.Equal(new PollResult(true, null), PollLater());
        _closed = false;
        Assert.NotNull(PollLater().OpenDeckStart);
        Assert.Equal(3, _log.Lines.Count);
    }

    [Fact]
    public void A_followed_show_makes_no_call_for_the_open_deck()
    {
        var path = DeckFile(null, "## session start 9:30");
        var deck = _application.OpenDeck(Deck(path));
        _application.Run(deck);

        _source.Poll();
        for (var i = 0; i < 5; i++)
        {
            PollLater();
        }

        Assert.Equal(0, _application.OpenDeckCalls);
    }

    [Fact]
    public void After_the_show_ends_the_open_deck_value_is_back()
    {
        var path = DeckFile(null, "## session start 9:30");
        var deck = _application.OpenDeck(Deck(path));
        Assert.NotNull(_source.Poll().OpenDeckStart);

        _application.Run(deck);
        var inShow = PollLater();
        _application.Windows.All.Clear();
        var ended = PollLater();

        Assert.Null(inShow.OpenDeckStart);
        Assert.Equal(new TimeOnly(9, 30), ended.OpenDeckStart!.Time);

        // The first look after the show finds the same deck and keeps its value
        var calls = _application.OpenDeckCalls;
        Assert.Equal(new TimeOnly(9, 30), PollLater().OpenDeckStart!.Time);
        Assert.True(_application.OpenDeckCalls > calls);
    }
}
