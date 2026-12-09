using System.Runtime.InteropServices;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

public class PowerPointSourceTests
{
    private const string Talk = @"C:\talks\talk.pptx";
    private const string Other = @"C:\talks\other.pptx";
    private const int MkEUnavailable = unchecked((int)0x800401E3);
    private const int RpcSServerUnavailable = unchecked((int)0x800706BA);

    private readonly MemoryLog _log = new();
    private readonly FakeApplication _application = new();
    private Func<object> _connect;
    private readonly PowerPointSource _source;
    private TimeSpan _now = TimeSpan.FromMinutes(1);

    public PowerPointSourceTests()
    {
        _connect = () => _application;
        _source = new PowerPointSource(_log.Write, () => _connect(), () => _now);
    }

    private static FakePresentation Deck(string name = Talk) =>
        new(name, FakeSlide.WithNotes(1, "[0:30]"), new FakeSlide(2, hidden: true), FakeSlide.WithNotes(3, "[1:00]"));

    private void NotRunning() => _connect = () => throw new COMException("not running", MkEUnavailable);

    [Fact]
    public void Without_a_running_powerpoint_there_is_no_show()
    {
        NotRunning();

        Assert.Equal(new PollResult(true, null), _source.Poll());
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public void An_unreachable_powerpoint_skips_the_tick()
    {
        _connect = () => throw new COMException("The RPC server is unavailable.", RpcSServerUnavailable);

        Assert.Equal(new PollResult(false, null), _source.Poll());
        Assert.Equal(["PowerPoint not reachable, tick skipped: The RPC server is unavailable."], _log.Lines);
    }

    [Fact]
    public void A_powerpoint_without_a_show_has_no_show()
    {
        Assert.Equal(new PollResult(true, null), _source.Poll());
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public void A_starting_show_reads_the_slides_once_and_follows_the_current_slide()
    {
        var window = _application.Run(Deck(), slideIndex: 1);

        var first = _source.Poll();
        window.View.Slide = Deck().Slides.Item(3);
        var second = _source.Poll();

        Assert.True(first.Ok);
        Assert.Equal(Talk, first.Show!.PresentationName);
        Assert.Equal(1, first.Show.SlideIndex);
        Assert.Equal(
            [new SlideNotes(1, false, "[0:30]"), new SlideNotes(2, true, null), new SlideNotes(3, false, "[1:00]")],
            first.Show.Slides);
        Assert.Equal(3, second.Show!.SlideIndex);
        Assert.Same(first.Show.Slides, second.Show.Slides);
        Assert.Equal([$"slide show of {Talk} started, 3 slides"], _log.Lines);
    }

    [Fact]
    public void Of_two_running_shows_the_first_is_taken()
    {
        _application.Run(Deck(Talk));
        _application.Run(Deck(Other));

        var poll = _source.Poll();

        Assert.Equal(Talk, poll.Show!.PresentationName);
        Assert.Equal([$"slide show of {Talk} started, 3 slides, 2 shows running, took the first"], _log.Lines);
    }

    [Fact]
    public void The_locked_show_keeps_its_place_when_another_show_starts_before_it()
    {
        var talk = _application.Run(Deck(Talk), slideIndex: 3);
        _source.Poll();

        _application.Windows.All.Insert(0, new FakeShowWindow(Deck(Other)) { View = { Slide = Deck(Other).Slides.Item(1) } });
        var poll = _source.Poll();

        Assert.Equal(Talk, poll.Show!.PresentationName);
        Assert.Equal(3, poll.Show.SlideIndex);
        Assert.Single(_log.Lines);
        Assert.Same(talk, _application.Windows.Item(2));
    }

    [Fact]
    public void The_lock_matches_the_presentation_name_without_case()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation);
        _source.Poll();

        presentation.FullName = Talk.ToUpperInvariant();

        Assert.Equal(Talk, _source.Poll().Show!.PresentationName);
        Assert.Single(_log.Lines);
    }

    [Fact]
    public void A_show_still_running_when_the_locked_show_ends_is_never_taken()
    {
        _application.Run(Deck(Talk));
        var other = _application.Run(Deck(Other), slideIndex: 1);
        _source.Poll();

        _application.Windows.All.RemoveAt(0);
        var ended = _source.Poll();
        other.View.Slide = Deck(Other).Slides.Item(3);
        var later = _source.Poll();

        Assert.Equal(new PollResult(true, null), ended);
        Assert.Equal(new PollResult(true, null), later);
        Assert.Equal(
            [
                $"slide show of {Talk} started, 3 slides, 2 shows running, took the first",
                $"slide show of {Talk} ended",
                $"ignoring the running show of {Other} until it is started again",
            ],
            _log.Lines);
    }

    [Fact]
    public void The_ended_show_started_again_is_taken_while_the_ignored_one_still_runs()
    {
        var talk = Deck(Talk);
        _application.Run(talk);
        _application.Run(Deck(Other));
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        _application.Run(talk, slideIndex: 2);
        var poll = _source.Poll();

        Assert.Equal(Talk, poll.Show!.PresentationName);
        Assert.Equal(2, poll.Show.SlideIndex);
        Assert.Equal($"slide show of {Talk} started, 3 slides", _log.Lines[^1]);
    }

    [Fact]
    public void A_show_started_after_the_end_is_taken()
    {
        _application.Run(Deck(Talk));
        _application.Run(Deck(Other));
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        _application.Run(Deck(@"C:\talks\third.pptx"));
        var poll = _source.Poll();

        Assert.Equal(@"C:\talks\third.pptx", poll.Show!.PresentationName);
        Assert.Equal(@"slide show of C:\talks\third.pptx started, 3 slides", _log.Lines[^1]);
    }

    [Fact]
    public void An_ignored_show_that_ends_is_taken_when_it_is_started_again()
    {
        _application.Run(Deck(Talk));
        _application.Run(Deck(Other));
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        _application.Windows.All.Clear();
        Assert.Equal(new PollResult(true, null), _source.Poll());
        _application.Run(Deck(Other));
        var poll = _source.Poll();

        Assert.Equal(Other, poll.Show!.PresentationName);
        Assert.Equal($"slide show of {Other} started, 3 slides", _log.Lines[^1]);
    }

    [Fact]
    public void Closing_powerpoint_forgets_the_ignored_shows()
    {
        _application.Run(Deck(Talk));
        _application.Run(Deck(Other));
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        NotRunning();
        _source.Poll();
        _connect = () => _application;
        var poll = _source.Poll();

        Assert.Equal(Other, poll.Show!.PresentationName);
    }

    [Fact]
    public void The_end_of_show_screen_keeps_the_last_slide()
    {
        var window = _application.Run(Deck(), slideIndex: 3);
        _source.Poll();

        window.View.State = FakeView.Done;
        var poll = _source.Poll();

        Assert.True(poll.Ok);
        Assert.Equal(3, poll.Show!.SlideIndex);
    }

    [Fact]
    public void Notes_come_only_from_a_body_placeholder_with_a_text_frame()
    {
        _application.Run(new FakePresentation(Talk,
            new FakeSlide(1),
            new FakeSlide(2, false, FakeShape.Title()),
            new FakeSlide(3, false, FakeShape.Title(), FakeShape.BodyWithoutTextFrame()),
            new FakeSlide(4, false, FakeShape.Body("first body"), FakeShape.Body("second body"))));

        var slides = _source.Poll().Show!.Slides;

        Assert.Equal([null, null, null, "first body"], slides.Select(slide => slide.Notes));
    }

    public static TheoryData<Exception> BusyExceptions => new()
    {
        new COMException("busy", unchecked((int)0x8001010A)),
        new MissingMemberException("Could not get dispatch ID for SlideShowWindows"),
        new InvalidComObjectException("detached"),
        new InvalidCastException("cast"),
        new ArgumentException("argument"),
    };

    [Theory]
    [MemberData(nameof(BusyExceptions))]
    public void A_busy_powerpoint_skips_the_tick_and_keeps_the_lock(Exception busy)
    {
        _application.Run(Deck());
        _source.Poll();

        _application.Busy = busy;
        var skipped = _source.Poll();
        _application.Busy = null;
        var after = _source.Poll();

        Assert.Equal(new PollResult(false, null), skipped);
        Assert.Equal($"PowerPoint call failed, tick skipped: {busy.GetType().Name} {busy.Message}", _log.Lines[1]);
        Assert.Equal(Talk, after.Show!.PresentationName);
        Assert.Equal(2, _log.Lines.Count);
    }

    [Fact]
    public void An_object_without_the_expected_members_skips_the_tick()
    {
        _connect = () => new object();

        var poll = _source.Poll();

        Assert.Equal(new PollResult(false, null), poll);
        Assert.StartsWith("PowerPoint call failed, tick skipped: RuntimeBinderException ", _log.Lines[0], StringComparison.Ordinal);
    }

    // Save As and the first AutoSave rename the deck while the same show window goes on (#87)
    [Fact]
    public void A_renamed_deck_keeps_the_lock_and_its_slides()
    {
        const string Saved = "https://d.docs.live.net/0/talk.pptx";
        var presentation = Deck("Presentation1");
        var window = _application.Run(presentation, slideIndex: 1);
        var first = _source.Poll();

        presentation.FullName = Saved;
        window.View.Slide = presentation.Slides.Item(3);
        var renamed = _source.Poll();

        Assert.Equal(new PollResult(true, new ShowState(Saved, 3, first.Show!.Slides, first.Show.ShowNumber)), renamed);
        Assert.Equal(["slide show of Presentation1 started, 3 slides", $"slide show of Presentation1 is now {Saved}"], _log.Lines);
    }

    [Fact]
    public void A_show_of_the_old_name_started_after_a_rename_is_not_taken()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation, slideIndex: 3);
        _source.Poll();
        presentation.FullName = Other;

        _application.Windows.All.Insert(0, new FakeShowWindow(Deck(Talk)) { View = { Slide = Deck(Talk).Slides.Item(1) } });
        var poll = _source.Poll();

        Assert.Equal(Other, poll.Show!.PresentationName);
        Assert.Equal(3, poll.Show.SlideIndex);
    }

    [Fact]
    public void Each_new_show_gets_a_new_number()
    {
        var talk = Deck(Talk);
        _application.Run(talk);
        var first = _source.Poll();
        _application.Windows.All.Clear();
        _source.Poll();

        _application.Run(talk);
        var second = _source.Poll();

        Assert.NotEqual(first.Show!.ShowNumber, second.Show!.ShowNumber);
    }

    // A cloud save takes the show out of the list for seconds while its presentation reads no name
    [Fact]
    public void A_show_missing_with_a_nameless_presentation_is_waited_for()
    {
        var presentation = Deck(Talk);
        var window = _application.Run(presentation, slideIndex: 3);
        var first = _source.Poll();

        _application.Windows.All.Clear();
        presentation.FullName = string.Empty;
        var missing = _source.Poll();
        _now += TimeSpan.FromSeconds(6);
        var stillMissing = _source.Poll();
        presentation.FullName = Other;
        _application.Windows.All.Add(window);
        var back = _source.Poll();

        Assert.Equal(new PollResult(false, null), missing);
        Assert.Equal(new PollResult(false, null), stillMissing);
        Assert.Equal(new ShowState(Other, 3, first.Show!.Slides, first.Show.ShowNumber), back.Show);
        Assert.Equal(
            [
                $"slide show of {Talk} started, 3 slides",
                $"slide show of {Talk} not listed, waiting up to 20 s",
                $"slide show of {Talk} back after 6 s",
                $"slide show of {Talk} is now {Other}",
            ],
            _log.Lines);
    }

    [Fact]
    public void A_show_missing_past_the_grace_has_ended()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation);
        _application.Run(Deck(Other));
        _source.Poll();

        _application.Windows.All.RemoveAt(0);
        presentation.FullName = string.Empty;
        _source.Poll();
        _now += PowerPointSource.MissingGrace - TimeSpan.FromSeconds(1);
        var inGrace = _source.Poll();
        _now += TimeSpan.FromSeconds(1);
        var ended = _source.Poll();

        Assert.False(inGrace.Ok);
        Assert.Equal(new PollResult(true, null), ended);
        Assert.Equal(
            [
                $"slide show of {Talk} ended",
                $"ignoring the running show of {Other} until it is started again",
            ],
            _log.Lines.TakeLast(2));
    }

    [Fact]
    public void A_show_started_while_the_followed_one_is_missing_ends_it_and_is_followed()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation);
        var first = _source.Poll();
        _application.Windows.All.Clear();
        presentation.FullName = string.Empty;
        _source.Poll();

        _application.Run(Deck(Other));
        var ended = _source.Poll();
        var next = _source.Poll();

        Assert.Equal(new PollResult(true, null), ended);
        Assert.Equal(Other, next.Show!.PresentationName);
        Assert.NotEqual(first.Show!.ShowNumber, next.Show.ShowNumber);
        Assert.Equal([$"slide show of {Talk} ended", $"slide show of {Other} started, 3 slides"], _log.Lines.TakeLast(2));
    }

    // Right after Esc a busy PowerPoint may not answer for the presentation: asked again each poll
    [Fact]
    public void A_missing_show_whose_name_turns_up_after_a_busy_read_ends_at_once()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation);
        _source.Poll();
        _application.Windows.All.Clear();

        presentation.NameBusy = new COMException("busy", unchecked((int)0x8001010A));
        var busy = _source.Poll();
        presentation.NameBusy = null;
        var ended = _source.Poll();

        Assert.Equal(new PollResult(false, null), busy);
        Assert.Equal(new PollResult(true, null), ended);
        Assert.Equal($"slide show of {Talk} ended", _log.Lines[^1]);
    }

    // A deck closed mid-show cannot be asked for its name any more: it ends after the grace
    [Fact]
    public void A_missing_show_whose_name_cannot_be_read_ends_after_the_grace()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation);
        _source.Poll();
        _application.Windows.All.Clear();
        presentation.NameBusy = new COMException("The object does not exist.", unchecked((int)0x80048240));

        var missing = _source.Poll();
        _now += PowerPointSource.MissingGrace;
        var ended = _source.Poll();

        Assert.Equal(new PollResult(false, null), missing);
        Assert.Equal(new PollResult(true, null), ended);
        Assert.Equal(
            [$"slide show of {Talk} not listed, waiting up to 20 s", $"slide show of {Talk} ended"],
            _log.Lines.TakeLast(2));
    }

    [Fact]
    public void The_same_deck_under_a_new_show_window_goes_on_as_the_same_show()
    {
        var presentation = Deck(Talk);
        _application.Run(presentation, slideIndex: 1);
        var first = _source.Poll();

        _application.Windows.All.Clear();
        _application.Run(presentation, slideIndex: 3);
        var next = _source.Poll();
        _application.Windows.Item(1).View.Slide = presentation.Slides.Item(1);
        var later = _source.Poll();

        Assert.Equal(new ShowState(Talk, 3, first.Show!.Slides, first.Show.ShowNumber), next.Show);
        Assert.Equal(1, later.Show!.SlideIndex);
        Assert.Single(_log.Lines);
    }

    // With two decks in slide show a cloud save may drop the other show one poll before the followed one
    [Fact]
    public void A_show_beside_the_followed_one_dropping_out_first_is_no_new_start_when_it_returns()
    {
        var presentation = Deck(Talk);
        var other = Deck(Other);
        var talk = _application.Run(presentation, slideIndex: 3);
        var otherWindow = _application.Run(other);
        var first = _source.Poll();

        _application.Windows.All.Remove(otherWindow);
        other.FullName = string.Empty;
        _source.Poll();
        _application.Windows.All.Remove(talk);
        presentation.FullName = string.Empty;
        other.FullName = Other;
        _application.Windows.All.Add(otherWindow);
        var otherBack = _source.Poll();
        presentation.FullName = Talk;
        _application.Windows.All.Insert(0, talk);
        var back = _source.Poll();

        Assert.Equal(new PollResult(false, null), otherBack);
        Assert.Equal(first.Show, back.Show);
    }

    // During a cloud save every show may drop out; the one beside the followed show may come back first
    [Fact]
    public void A_show_running_beside_the_followed_one_coming_back_first_is_no_new_start()
    {
        var presentation = Deck(Talk);
        var talk = _application.Run(presentation, slideIndex: 3);
        var other = _application.Run(Deck(Other));
        var first = _source.Poll();

        _application.Windows.All.Clear();
        presentation.FullName = string.Empty;
        _source.Poll();
        _application.Windows.All.Add(other);
        var otherBack = _source.Poll();
        presentation.FullName = Talk;
        _application.Windows.All.Insert(0, talk);
        var back = _source.Poll();

        Assert.Equal(new PollResult(false, null), otherBack);
        Assert.Equal(first.Show, back.Show);
    }

    // Two decks with AutoSave: the ignored one was in a save gap when the next show was locked
    [Fact]
    public void An_ignored_show_coming_back_while_the_followed_one_is_missing_is_no_new_start()
    {
        var ignoredDeck = Deck(Other);
        _application.Run(Deck(@"C:\talks\first.pptx"));
        var ignored = _application.Run(ignoredDeck);
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        _application.Windows.All.Remove(ignored);
        ignoredDeck.FullName = string.Empty;
        var presentation = Deck(Talk);
        var talk = _application.Run(presentation, slideIndex: 3);
        var first = _source.Poll();

        _application.Windows.All.Remove(talk);
        presentation.FullName = string.Empty;
        ignoredDeck.FullName = Other;
        _application.Windows.All.Add(ignored);
        var missing = _source.Poll();
        presentation.FullName = Talk;
        _application.Windows.All.Insert(0, talk);
        var back = _source.Poll();

        Assert.Equal(Talk, first.Show!.PresentationName);
        Assert.Equal(new PollResult(false, null), missing);
        Assert.Equal(first.Show, back.Show);
    }

    [Fact]
    public void An_ignored_show_stays_ignored_when_its_deck_is_renamed()
    {
        var other = Deck(Other);
        _application.Run(Deck(Talk));
        _application.Run(other);
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        other.FullName = @"C:\talks\renamed.pptx";

        Assert.Equal(new PollResult(true, null), _source.Poll());
    }

    [Fact]
    public void An_ignored_show_missing_with_a_nameless_presentation_stays_ignored_within_the_grace()
    {
        var other = Deck(Other);
        _application.Run(Deck(Talk));
        var otherWindow = _application.Run(other);
        _source.Poll();
        _application.Windows.All.RemoveAt(0);
        _source.Poll();

        _application.Windows.All.Clear();
        other.FullName = string.Empty;
        _source.Poll();
        other.FullName = Other;
        _application.Windows.All.Add(otherWindow);

        Assert.Equal(new PollResult(true, null), _source.Poll());
    }

    [Fact]
    public void A_closed_powerpoint_releases_the_lock()
    {
        _application.Run(Deck());
        _source.Poll();

        NotRunning();
        _source.Poll();
        _connect = () => _application;
        _source.Poll();

        Assert.Equal([$"slide show of {Talk} started, 3 slides", $"slide show of {Talk} started, 3 slides"], _log.Lines);
    }
}
