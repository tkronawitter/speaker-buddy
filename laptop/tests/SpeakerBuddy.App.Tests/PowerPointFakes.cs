namespace SpeakerBuddy.App.Tests;

// Plain objects with the members PowerPointSource reads through dynamic calls. They are no COM
// objects, so ComScope leaves them untracked. Public, because the runtime binder only sees members
// that are accessible from SpeakerBuddy.App.

public sealed class FakeApplication
{
    public FakeShowWindows Windows { get; } = new();

    /// <summary>Thrown by the first call, as PowerPoint does while it is busy.</summary>
    public Exception? Busy { get; set; }

    public FakeShowWindows SlideShowWindows => Busy is null ? Windows : throw Busy;

    /// <summary>The decks open in PowerPoint, in or out of a show; none by default.</summary>
    public FakePresentations Open { get; } = new();

    /// <summary>The deck in front; null throws as PowerPoint does with no deck open.</summary>
    public FakePresentation? Front { get; set; }

    /// <summary>Thrown by ActivePresentation, as PowerPoint does while busy or in Protected View.</summary>
    public Exception? FrontBusy { get; set; }

    /// <summary>Counts the reads of Presentations and ActivePresentation; a followed show makes none.</summary>
    public int OpenDeckCalls { get; private set; }

    public FakePresentations Presentations
    {
        get
        {
            OpenDeckCalls++;
            return Open;
        }
    }

    public FakePresentation ActivePresentation
    {
        get
        {
            OpenDeckCalls++;
            return FrontBusy is not null ? throw FrontBusy
                : Front ?? throw new System.Runtime.InteropServices.COMException("No active presentation.");
        }
    }

    /// <summary>Opens a deck in PowerPoint and brings it to the front.</summary>
    public FakePresentation OpenDeck(FakePresentation presentation)
    {
        Open.All.Add(presentation);
        Front = presentation;
        return presentation;
    }

    public FakeShowWindow Run(FakePresentation presentation, int slideIndex = 1)
    {
        var window = new FakeShowWindow(presentation) { View = { Slide = presentation.Slides.Item(slideIndex) } };
        Windows.All.Add(window);
        return window;
    }
}

public sealed class FakeShowWindows
{
    public List<FakeShowWindow> All { get; } = [];

    public int Count => All.Count;

    public FakeShowWindow Item(int index) => All[index - 1];
}

public sealed class FakePresentations
{
    public List<FakePresentation> All { get; } = [];

    public int Count => All.Count;
}

public sealed class FakeShowWindow(FakePresentation presentation)
{
    public FakePresentation Presentation { get; } = presentation;

    public FakeView View { get; } = new();
}

public sealed class FakeView
{
    public const int Running = 1;
    public const int Done = 5;

    private FakeSlide? _slide;

    public int State { get; set; } = Running;

    // PowerPoint has no current slide at the black end-of-show screen
    public FakeSlide Slide
    {
        get => State == Done ? throw new InvalidOperationException("no current slide at the end of the show") : _slide!;
        set => _slide = value;
    }
}

public sealed class FakePresentation(string fullName, params FakeSlide[] slides)
{
    private string _fullName = fullName;

    /// <summary>Thrown by FullName, as PowerPoint does while it is busy.</summary>
    public Exception? NameBusy { get; set; }

    public string FullName
    {
        get => NameBusy is null ? _fullName : throw NameBusy;
        set => _fullName = value;
    }

    private readonly FakeSlides _slides = new(slides);

    /// <summary>Thrown by Slides, as PowerPoint does while it is busy.</summary>
    public Exception? SlidesBusy { get; set; }

    public FakeSlides Slides => SlidesBusy is null ? _slides : throw SlidesBusy;

    /// <summary>msoTrue (-1) when the file holds every change; unsaved (0) by default, so notes come over COM.</summary>
    public int Saved { get; set; }
}

public sealed class FakeSlides(FakeSlide[] slides)
{
    public int Count => slides.Length;

    public FakeSlide Item(int index) => slides[index - 1];
}

public sealed class FakeSlide(int index, bool hidden = false, params FakeShape[] notesPlaceholders)
{
    public int SlideIndex { get; } = index;

    public FakeTransition SlideShowTransition { get; } = new(hidden ? -1 : 0);

    public FakeNotesPage NotesPage { get; } = new(notesPlaceholders);

    public static FakeSlide WithNotes(int index, string text, bool hidden = false) =>
        new(index, hidden, FakeShape.Title(), FakeShape.Body(text));
}

public sealed class FakeTransition(int hidden)
{
    public int Hidden { get; } = hidden;
}

public sealed class FakeNotesPage(FakeShape[] placeholders)
{
    public FakeShapes Shapes { get; } = new(placeholders);
}

public sealed class FakeShapes(FakeShape[] placeholders)
{
    public FakePlaceholders Placeholders { get; } = new(placeholders);
}

public sealed class FakePlaceholders(FakeShape[] placeholders)
{
    public int Count => placeholders.Length;

    public FakeShape Item(int index) => placeholders[index - 1];
}

public sealed class FakeShape(int type, bool hasTextFrame, string text)
{
    private const int PpPlaceholderTitle = 1;
    private const int PpPlaceholderBody = 2;

    public FakePlaceholderFormat PlaceholderFormat { get; } = new(type);

    public int HasTextFrame { get; } = hasTextFrame ? -1 : 0;

    public FakeTextFrame TextFrame { get; } = new(text);

    public static FakeShape Title() => new(PpPlaceholderTitle, true, "slide image");

    public static FakeShape Body(string text) => new(PpPlaceholderBody, true, text);

    public static FakeShape BodyWithoutTextFrame() => new(PpPlaceholderBody, false, "not read");
}

public sealed class FakePlaceholderFormat(int type)
{
    public int Type { get; } = type;
}

public sealed class FakeTextFrame(string text)
{
    public FakeTextRange TextRange { get; } = new(text);
}

public sealed class FakeTextRange(string text)
{
    public string Text { get; } = text;
}
