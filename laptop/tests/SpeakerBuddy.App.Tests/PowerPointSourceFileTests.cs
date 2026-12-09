using SpeakerBuddy.Core;

namespace SpeakerBuddy.App.Tests;

// A saved local deck is read from its file at show start, PowerPoint only as the fallback (#76)
public sealed class PowerPointSourceFileTests : IDisposable
{
    private const int MsoTrue = -1;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"speaker-buddy-tests-{Guid.NewGuid():N}");
    private readonly MemoryLog _log = new();
    private readonly FakeApplication _application = new();
    private readonly PowerPointSource _source;

    public PowerPointSourceFileTests()
    {
        Directory.CreateDirectory(_folder);
        _source = new PowerPointSource(_log.Write, () => _application, () => TimeSpan.Zero);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // The file and the COM fakes carry different notes, so each test sees where the notes came from
    private string FileWithNotes(params string?[] notes)
    {
        var path = Path.Combine(_folder, "talk.pptx");
        TestDeckFile.Write(path, notes);
        return path;
    }

    private static FakePresentation ComDeck(string name, int saved) =>
        new(name, FakeSlide.WithNotes(1, "com 1"), FakeSlide.WithNotes(2, "com 2")) { Saved = saved };

    [Fact]
    public void A_saved_local_deck_is_read_from_its_file()
    {
        var path = FileWithNotes("file 1", null);
        _application.Run(ComDeck(path, MsoTrue));

        var show = _source.Poll().Show!;

        Assert.Equal([new SlideNotes(1, false, "file 1"), new SlideNotes(2, false, null)], show.Slides);
        Assert.StartsWith($"slide show of {path} started, 2 slides, notes read from the file in ", _log.Lines.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unsaved_deck_is_read_over_powerpoint()
    {
        var path = FileWithNotes("file 1", "file 2");
        _application.Run(ComDeck(path, saved: 0));

        var show = _source.Poll().Show!;

        Assert.Equal(["com 1", "com 2"], show.Slides.Select(slide => slide.Notes));
        Assert.Equal([$"slide show of {path} started, 2 slides"], _log.Lines);
    }

    [Fact]
    public void A_cloud_deck_is_read_over_powerpoint()
    {
        _application.Run(ComDeck("https://d.docs.live.net/0/talk.pptx", MsoTrue));

        var show = _source.Poll().Show!;

        Assert.Equal(["com 1", "com 2"], show.Slides.Select(slide => slide.Notes));
        Assert.Single(_log.Lines);
    }

    [Fact]
    public void A_file_with_another_slide_count_is_not_used()
    {
        var path = FileWithNotes("file 1");
        _application.Run(ComDeck(path, MsoTrue));

        var show = _source.Poll().Show!;

        Assert.Equal(["com 1", "com 2"], show.Slides.Select(slide => slide.Notes));
        Assert.Equal($"notes of {path} read over PowerPoint: the file has 1 slides, the show 2", _log.Lines[0]);
    }

    [Fact]
    public void An_unreadable_file_falls_back_to_powerpoint()
    {
        var path = Path.Combine(_folder, "talk.pptx");
        File.WriteAllText(path, "no zip");
        _application.Run(ComDeck(path, MsoTrue));

        var show = _source.Poll().Show!;

        Assert.Equal(["com 1", "com 2"], show.Slides.Select(slide => slide.Notes));
        Assert.StartsWith($"notes of {path} read over PowerPoint, the file could not be read: ", _log.Lines[0], StringComparison.Ordinal);
    }

    // PowerPoint is often busy right at the show start: that skips the tick, it is no file error
    [Fact]
    public void A_busy_powerpoint_at_the_show_start_skips_the_tick_without_reading_the_file()
    {
        var path = FileWithNotes("file 1", "file 2");
        var deck = ComDeck(path, MsoTrue);
        _application.Run(deck);
        deck.SlidesBusy = new MissingMemberException("Could not get dispatch ID for Slides (error: 0x8001010A)");

        var busy = _source.Poll();
        deck.SlidesBusy = null;
        var show = _source.Poll().Show!;

        Assert.Equal(new PollResult(false, null), busy);
        Assert.DoesNotContain(_log.Lines, line => line.StartsWith("notes of", StringComparison.Ordinal));
        Assert.Equal(["file 1", "file 2"], show.Slides.Select(slide => slide.Notes));
    }

    // PowerPoint keeps its own handle; the read must share write and delete with it
    [Fact]
    public void A_deck_held_open_for_writing_is_still_read()
    {
        var path = FileWithNotes("file 1", "file 2");
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        _application.Run(ComDeck(path, MsoTrue));

        var show = _source.Poll().Show!;

        Assert.Equal(["file 1", "file 2"], show.Slides.Select(slide => slide.Notes));
    }
}
