using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.CSharp.RuntimeBinder;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.App;

/// <summary>Result of one poll: whether it worked, and the running show if there is one.</summary>
/// <param name="Ok">
/// False when a COM call failed, or while the followed show is missing within its grace (#87); the
/// caller skips this tick and keeps the last show (A-03).
/// </param>
/// <param name="Show">The show of the locked presentation, or null when none runs.</param>
/// <param name="OpenDeckStart">
/// While no show is followed: the <c>## session start</c> of the deck open in front, or null. Only
/// the tray shows it; the talk and the auto-start trigger go by the show alone (#136).
/// </param>
public readonly record struct PollResult(bool Ok, ShowState? Show, SessionStart? OpenDeckStart = null);

/// <summary>
/// Reads the running slide show from PowerPoint, read-only and late-bound (plan step 35, A-03).
/// Attaches to an already running PowerPoint through <c>GetActiveObject</c> and never starts it.
/// When a show starts, the source locks onto that show window, reads the notes once, and from then
/// on follows only that window, so a second deck in slide show never takes over. When the followed
/// show ends, every show still running at that moment is ignored until it ends; only a show started
/// after that is followed (issue #1). While no show is followed it also reports the session start
/// of the deck open in front, for the tray (#136).
/// <para>
/// The lock is the show window's COM object, held across polls, not the presentation's full name:
/// Save As and the first AutoSave of an unsaved deck change the name while the same window and
/// presentation objects go on (probe 2026-12-09, #87). The runtime hands out the same wrapper for
/// the same COM object on the poll thread, so a held wrapper is compared by reference.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PowerPointSource
{
    private const string ProgId = "PowerPoint.Application";
    private const int MkEUnavailable = unchecked((int)0x800401E3);
    private const int RegdbEClassNotRegistered = unchecked((int)0x80040154);
    private const int CoEClassStringInvalid = unchecked((int)0x800401F3);
    private const int PpPlaceholderBody = 2;
    private const int PpSlideShowDone = 5;
    private const int MsoTrue = -1;

    /// <summary>
    /// How long a followed show may be missing from the show windows while its presentation reads
    /// no name. A cloud Save As took the show out of the list for about 6 s, with the presentation
    /// reading "" meanwhile; a show ended with Esc keeps its presentation's name, so it ends at once.
    /// </summary>
    internal static readonly TimeSpan MissingGrace = TimeSpan.FromSeconds(20);

    /// <summary>How often the deck open in front is looked at while no show is followed (#136).</summary>
    internal static readonly TimeSpan OpenDeckInterval = TimeSpan.FromSeconds(1);

    /// <summary>Failed looks in a row after which the open deck's value is dropped (#136).</summary>
    internal const int MaxFailedLooks = 10;

    private readonly Action<string> _log;
    private readonly Func<object> _application;
    private readonly Func<TimeSpan> _now;

    // Every held show holds one count on its window and presentation wrappers, released when it is dropped
    private readonly List<HeldShow> _ignored = [];
    private readonly List<HeldShow> _others = [];
    private HeldShow? _locked;
    private IReadOnlyList<SlideNotes>? _slides;
    private int _lastSlideIndex = 1;
    private int _showNumber;

    // The deck open in front while no show is followed (#136): when it was last looked at, what it
    // was then, and its session start. Read again only when the deck or its file changes
    private TimeSpan? _openDeckSeenAt;
    private OpenDeck? _openDeck;
    private SessionStart? _openDeckStart;
    private int _openDeckFailures;
    private OpenDeck? _openDeckFailedLogged;

    public PowerPointSource(Action<string> log)
        : this(log, () => GetActiveObject(ProgId), null)
    {
        // The first file read in a process is slow; done now in the background, the first show
        // start reads its notes warm (#76). A failure here only costs that time later
        Task.Run(() =>
        {
            try
            {
                DeckReader.WarmUp();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log($"reading decks from files not prepared: {e.GetType().Name} {e.Message}");
            }
        });
    }

    /// <param name="application">Returns the running PowerPoint; the tests pass plain objects.</param>
    /// <param name="clock">Monotonic time for the grace of a missing show; null uses a stopwatch.</param>
    internal PowerPointSource(Action<string> log, Func<object> application, Func<TimeSpan>? clock = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _application = application ?? throw new ArgumentNullException(nameof(application));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        _now = clock ?? (() => stopwatch.Elapsed);
    }

    public PollResult Poll()
    {
        object? application;
        try
        {
            application = _application();
        }
        catch (COMException e) when (e.HResult is MkEUnavailable or RegdbEClassNotRegistered or CoEClassStringInvalid)
        {
            // PowerPoint is not running (or not installed): no show, and none left to ignore.
            Unlock();
            ReleaseAll(_ignored);
            ForgetOpenDeck();
            return new PollResult(true, null);
        }
        catch (COMException e)
        {
            _log($"PowerPoint not reachable, tick skipped: {e.Message}");
            return new PollResult(false, null);
        }

        var com = new ComScope();
        try
        {
            return ReadShow(com.Track(application), com);
        }
        // A busy PowerPoint (RPC_E_CALL_REJECTED, for example while a show starts or during a
        // transition) makes the late-bound call fail with MissingMemberException, not COMException
        catch (Exception e) when (e is COMException or InvalidCastException or RuntimeBinderException
                                      or InvalidComObjectException or ArgumentException or MissingMemberException)
        {
            _log($"PowerPoint call failed, tick skipped: {e.GetType().Name} {e.Message}");
            return new PollResult(false, null);
        }
        finally
        {
            com.Dispose();
        }
    }

    // Every object a late-bound call returns is tracked and released at the end of the poll, so
    // four polls a second leave no proxies for the finalizer and PowerPoint can close cleanly. Only
    // the held shows keep one count on their wrappers until they are dropped (see HeldShow)
    private PollResult ReadShow(dynamic application, ComScope com)
    {
        dynamic windows = com.Track(application.SlideShowWindows);
        int count = windows.Count;
        var running = new List<RunningShow>(count);
        for (var i = 1; i <= count; i++)
        {
            dynamic candidate = com.Track(windows.Item(i));
            dynamic presentation = com.Track(candidate.Presentation);
            running.Add(new RunningShow(candidate, presentation, (string?)presentation.FullName ?? string.Empty));
        }

        return _locked is null ? Lock((object)application, running, com) : Follow(_locked, running, com);
    }

    private PollResult Lock(object application, List<RunningShow> running, ComScope com)
    {
        Prune(_ignored, running);
        var candidates = running.FindAll(show => !Holds(_ignored, show.Window));
        if (candidates.Count == 0)
        {
            return new PollResult(true, null, ReadOpenDeck(application, com));
        }

        var chosen = candidates[0];
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var fromFile = ReadSlidesFromFile(chosen.Presentation, chosen.Name, com);
        var slides = fromFile ?? ReadSlides(chosen.Presentation, com);
        var took = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _locked = Keep(chosen, com);
        _slides = slides;
        _lastSlideIndex = 1;
        _showNumber++;
        HoldOthers(running, chosen, com);
        _log($"slide show of {chosen.Name} started, {slides.Count} slides"
             + (candidates.Count > 1 ? $", {candidates.Count} shows running, took the first" : "")
             + (fromFile is not null ? $", notes read from the file in {took} ms" : ""));
        return new PollResult(true, ReadSlide(chosen.Window, com));
    }

    // A saved local deck is read from its file: one read of the .pptx instead of about 17 calls into
    // PowerPoint per slide while PowerPoint renders the first slide, which took 3.7 s for 60 slides
    // (#76). An unsaved edit, a cloud deck (https name) or any failure reads over COM as before.
    // While PowerPoint has the deck open, no other process can overwrite or replace the file
    // (checked 2026-12-09), so a saved deck's file is the deck PowerPoint shows.
    private List<SlideNotes>? ReadSlidesFromFile(dynamic presentation, string name, ComScope com)
    {
        int count;
        try
        {
            // Unsaved changes and cloud decks are normal cases, not faults: no log line
            if ((int)presentation.Saved != MsoTrue || !IsLocalFile(name))
            {
                return null;
            }

            dynamic all = com.Track(presentation.Slides);
            count = all.Count;
        }
        // A busy PowerPoint fails here before the file is touched; the COM read fails the same way
        // and the tick is skipped
        catch (Exception e) when (e is COMException or InvalidCastException or RuntimeBinderException
                                      or InvalidComObjectException or ArgumentException or MissingMemberException)
        {
            return null;
        }

        var slides = ReadFile(name, count, "the show", out var problem, out _);
        if (slides is null)
        {
            _log($"notes of {name} read over PowerPoint{problem}");
        }

        return slides;
    }

    // The slides of a deck from its file; null with the reason (", ..." or ": ...") when the file
    // cannot be read or is not the deck PowerPoint has open (count slides, called what)
    private static List<SlideNotes>? ReadFile(string name, int count, string what, out string? problem, out bool failed)
    {
        problem = null;
        failed = false;
        try
        {
            var slides = DeckReader.Read(name);

            // The file must be the deck PowerPoint shows: the same slides, numbered without a gap
            if (slides.Count != count || (count > 0 && slides[^1].SlideIndex != count))
            {
                problem = $": the file has {slides.Count} slides, {what} {count}";
                return null;
            }

            return [.. slides];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            problem = $", the file could not be read: {e.GetType().Name} {e.Message}";
            failed = true;
            return null;
        }
    }

    // While no show is followed: the session start of the deck open in front (#136), so the tray
    // shows it before F5. Looked at once per OpenDeckInterval with five calls into PowerPoint
    // (Presentations, Count, ActivePresentation, FullName, Saved), and read only when the deck, its
    // saved state or its file changed. Only a saved deck on a local drive is read, from its
    // file: reading the notes over COM takes seconds, and a file on a share can block for the SMB
    // timeout once the network is gone; a show started meanwhile would be locked late and could miss
    // the slide change that starts the clock. An unsaved, cloud or share deck therefore shows its
    // notes value once the show runs, as before. A busy PowerPoint keeps the last value for up to
    // MaxFailedLooks looks; nothing here makes the poll fail or writes a line per poll
    private SessionStart? ReadOpenDeck(object application, ComScope com)
    {
        var now = _now();
        if (_openDeckSeenAt is { } seen && now - seen < OpenDeckInterval)
        {
            return _openDeckStart;
        }

        _openDeckSeenAt = now;
        try
        {
            dynamic app = application;
            dynamic presentations = com.Track(app.Presentations);
            if ((int)presentations.Count == 0)
            {
                ForgetOpenDeck();
                return null;
            }

            object presentation = com.Track(app.ActivePresentation);
            var deck = OpenDeck.Of(presentation);
            _openDeckFailures = 0;
            if (deck == _openDeck)
            {
                return _openDeckStart;
            }

            // A file that could not be read (held by a scanner or a sync client) is tried again with
            // the next look, logged once; a deck that was read keeps its value until it changes
            var start = ReadOpenDeckStart(presentation, deck, com, out var retry);
            _openDeckStart = start;
            _openDeck = retry ? null : deck;
            return start;
        }
        // Protected View and a busy PowerPoint fail here alike, a file gone between two looks too:
        // the last value stays, but not for a deck that may no longer be in front
        catch (Exception e) when (e is COMException or InvalidCastException or RuntimeBinderException
                                      or InvalidComObjectException or ArgumentException or MissingMemberException
                                      or IOException or UnauthorizedAccessException)
        {
            if (++_openDeckFailures >= MaxFailedLooks)
            {
                ForgetOpenDeck();
            }

            return _openDeckStart;
        }
    }

    private SessionStart? ReadOpenDeckStart(object presentation, OpenDeck deck, ComScope com, out bool retry)
    {
        retry = false;
        if (deck.LastWrite is null)
        {
            _log($"open deck {deck.Name}: session start shown once the slide show runs ("
                 + (deck.Saved ? "not saved on a local drive" : "unsaved changes") + ")");
            return null;
        }

        dynamic all = com.Track(((dynamic)presentation).Slides);
        int count = all.Count;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var slides = ReadFile(deck.Name, count, "PowerPoint", out var problem, out var failed);
        if (slides is null)
        {
            retry = failed;
            if (!failed || deck != _openDeckFailedLogged)
            {
                _openDeckFailedLogged = failed ? deck : null;
                _log($"open deck {deck.Name}: session start shown once the slide show runs{problem}");
            }

            return null;
        }

        _openDeckFailedLogged = null;
        var took = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var start = MarkSet.Build(slides).SessionStart;
        _log(start is { } s
            ? $"open deck {deck.Name}: session start {s.Time.ToString("H:mm", System.Globalization.CultureInfo.InvariantCulture)} from the notes on slide {s.SlideIndex}, read from the file in {took} ms"
            : $"open deck {deck.Name}: no session start, read from the file in {took} ms");
        return start;
    }

    private void ForgetOpenDeck()
    {
        _openDeck = null;
        _openDeckStart = null;
        _openDeckFailures = 0;
    }

    // What the deck open in front was when last looked at. A saved deck on a local drive
    // carries its file's time and size, so a save that changes the notes reads it again; any other
    // deck carries only its name, so AutoSave turning Saved on and off writes no line each time. A
    // local deck writes a line each time it turns unsaved and saved again, and shows none meanwhile
    private sealed record OpenDeck(string Name, bool Saved, DateTime? LastWrite, long? Length)
    {
        public static OpenDeck Of(object presentation)
        {
            dynamic deck = presentation;
            var name = (string?)deck.FullName ?? string.Empty;

            // The drive type comes first: it never touches a share, File.Exists can block on one
            if (!OnLocalDrive(name) || !File.Exists(name))
            {
                return new OpenDeck(name, true, null, null);
            }

            if ((int)deck.Saved != MsoTrue)
            {
                return new OpenDeck(name, false, null, null);
            }

            var file = new FileInfo(name);
            return new OpenDeck(name, true, file.LastWriteTimeUtc, file.Length);
        }

        // A full path on a local drive, fixed or removable (a USB stick); no UNC path or mapped network drive
        private static bool OnLocalDrive(string name)
        {
            if (!Path.IsPathFullyQualified(name) || name.StartsWith(@"\\", StringComparison.Ordinal)
                || Path.GetPathRoot(name) is not { Length: > 0 } root)
            {
                return false;
            }

            return new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable;
        }
    }

    // A full local or network path of an existing file; a cloud deck's https name is no file here
    private static bool IsLocalFile(string name) =>
        Path.IsPathFullyQualified(name) && File.Exists(name);

    private PollResult Follow(HeldShow locked, List<RunningShow> running, ComScope com)
    {
        var index = running.FindIndex(show => ReferenceEquals(show.Window, locked.Window));
        if (index < 0)
        {
            // The same presentation under another show window (restarted between two polls, or a
            // window PowerPoint made anew) goes on as the same show, as the lock by name did before
            index = running.FindIndex(show => ReferenceEquals(show.Presentation, locked.Presentation));
            if (index < 0)
            {
                return Missing(locked, running, com);
            }

            locked.ReplaceWindow(running[index].Window, com);
        }

        var show = running[index];
        if (locked.MissingSince is { } since)
        {
            _log($"slide show of {locked.Name} back after {(int)(_now() - since).TotalSeconds} s");
            locked.MissingSince = null;
            locked.NameUnread = false;
        }

        // Save As or the first AutoSave renamed the deck: same show, same slides and evaluation (#87)
        if (show.Name.Length > 0 && !string.Equals(show.Name, locked.Name, StringComparison.OrdinalIgnoreCase))
        {
            _log($"slide show of {locked.Name} is now {show.Name}");
            locked.Name = show.Name;
        }

        HoldOthers(running, show, com);
        return new PollResult(true, ReadSlide(show.Window, com));
    }

    // The followed show is not among the show windows. Esc ends the show and leaves the presentation
    // open under its name: ended at once. A cloud save takes the show out of the list for seconds
    // while the presentation reads no name (probe 2026-12-09, #87): the tick is skipped, so the
    // runner keeps the show and goes neutral when its data is stale, until the show is back or the
    // grace is over. Closing the deck mid-show looks the same and ends after the grace.
    private PollResult Missing(HeldShow locked, List<RunningShow> running, ComScope com)
    {
        // A show that was not running beside the followed one at its last sighting is a new start:
        // the followed one is over, and the new one is followed with the next poll. The others are
        // compared with their last sighting, not with this poll: during a cloud save every show may
        // drop out and come back in any order
        var started = running.FindAll(show => !Holds(_others, show.Window) && !Holds(_ignored, show.Window));
        if (started.Count > 0)
        {
            return End(locked, running, started, com);
        }

        // A presentation that cannot be asked (PowerPoint busy right after Esc, or a deck closed
        // mid-show) is asked again with every poll of the grace: a name that turns up ends the show
        if (locked.MissingSince is null || locked.NameUnread)
        {
            var name = NameOf(locked.Presentation);
            if (name is { Length: > 0 })
            {
                return End(locked, running, started, com);
            }

            locked.NameUnread = name is null;
        }

        if (locked.MissingSince is not { } since)
        {
            locked.MissingSince = _now();
            _log($"slide show of {locked.Name} not listed, waiting up to {(int)MissingGrace.TotalSeconds} s");
            return new PollResult(false, null);
        }

        return _now() - since >= MissingGrace ? End(locked, running, started, com) : new PollResult(false, null);
    }

    // Shows still running when the followed one ends belong to another deck: following them would
    // swap marks and length mid-talk, so they wait until started again. A show that started while
    // the followed one was missing is no such show and is followed next
    private PollResult End(HeldShow locked, List<RunningShow> running, List<RunningShow> started, ComScope com)
    {
        _log($"slide show of {locked.Name} ended");
        Unlock();
        ReleaseAll(_ignored);
        foreach (var show in running)
        {
            if (!started.Contains(show))
            {
                _ignored.Add(Keep(show, com));
                _log($"ignoring the running show of {show.Name} until it is started again");
            }
        }

        // The open deck as last seen keeps the tray value until the next look (#136)
        return new PollResult(true, null, _openDeckStart);
    }

    // The shows running beside the followed one, as last seen with it; held, so a wrapper keeps its
    // identity. One that drops out is kept as long as an ignored show would be (see Prune)
    private void HoldOthers(List<RunningShow> running, RunningShow followed, ComScope com)
    {
        Prune(_others, running);
        foreach (var show in running)
        {
            if (!ReferenceEquals(show.Window, followed.Window) && !Holds(_others, show.Window))
            {
                _others.Add(Keep(show, com));
            }
        }
    }

    // A held show stays held while it runs, also under a new name. Once it is gone it is dropped:
    // at once when its presentation still reads a name (ended with Esc), after the grace when it
    // reads none (a cloud save), and not while PowerPoint is too busy to say
    private void Prune(List<HeldShow> held, List<RunningShow> running)
    {
        var now = _now();
        for (var i = held.Count - 1; i >= 0; i--)
        {
            var show = held[i];
            if (running.Exists(current => ReferenceEquals(current.Window, show.Window)))
            {
                show.MissingSince = null;
                continue;
            }

            show.MissingSince ??= now;
            var name = NameOf(show.Presentation);
            if (name is { Length: > 0 } || now - show.MissingSince >= MissingGrace)
            {
                show.Release();
                held.RemoveAt(i);
            }
        }
    }

    private ShowState ReadSlide(dynamic window, ComScope com)
    {
        dynamic view = com.Track(window.View);
        // At the black end-of-show screen there is no current slide; keep the last one.
        if ((int)view.State != PpSlideShowDone)
        {
            dynamic slide = com.Track(view.Slide);
            _lastSlideIndex = (int)slide.SlideIndex;
        }

        return new ShowState(_locked!.Name, _lastSlideIndex, _slides!, _showNumber);
    }

    // The full name a held presentation reports now: "" when it reports none, null when PowerPoint
    // cannot be asked (busy, or the object is gone)
    private static string? NameOf(object presentation)
    {
        try
        {
            return (string?)((dynamic)presentation).FullName ?? string.Empty;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or RuntimeBinderException
                                      or InvalidComObjectException or ArgumentException or MissingMemberException)
        {
            return null;
        }
    }

    private static bool Holds(List<HeldShow> held, object window) =>
        held.Exists(show => ReferenceEquals(show.Window, window));

    private static HeldShow Keep(RunningShow show, ComScope com)
    {
        com.Keep(show.Window);
        com.Keep(show.Presentation);
        return new HeldShow(show.Window, show.Presentation, show.Name);
    }

    private static void ReleaseAll(List<HeldShow> held)
    {
        foreach (var show in held)
        {
            show.Release();
        }

        held.Clear();
    }

    private static List<SlideNotes> ReadSlides(dynamic presentation, ComScope com)
    {
        var result = new List<SlideNotes>();
        dynamic slides = com.Track(presentation.Slides);
        int count = slides.Count;
        for (var i = 1; i <= count; i++)
        {
            dynamic slide = com.Track(slides.Item(i));
            dynamic transition = com.Track(slide.SlideShowTransition);
            var hidden = (int)transition.Hidden == MsoTrue;
            result.Add(new SlideNotes((int)slide.SlideIndex, hidden, NotesText(slide, com)));
        }

        return result;
    }

    private static string? NotesText(dynamic slide, ComScope com)
    {
        dynamic notesPage = com.Track(slide.NotesPage);
        dynamic shapes = com.Track(notesPage.Shapes);
        dynamic placeholders = com.Track(shapes.Placeholders);
        int count = placeholders.Count;
        for (var i = 1; i <= count; i++)
        {
            dynamic shape = com.Track(placeholders.Item(i));
            dynamic format = com.Track(shape.PlaceholderFormat);
            if ((int)format.Type == PpPlaceholderBody && (int)shape.HasTextFrame == MsoTrue)
            {
                dynamic textFrame = com.Track(shape.TextFrame);
                dynamic textRange = com.Track(textFrame.TextRange);
                return (string)textRange.Text;
            }
        }

        return null;
    }

    private void Unlock()
    {
        _locked?.Release();
        _locked = null;
        _slides = null;
        ReleaseAll(_others);
    }

    // One show window in this poll, with its presentation; the wrappers belong to the poll's scope
    private readonly record struct RunningShow(object Window, object Presentation, string Name);

    // A show window and its presentation held across polls. It owns one count on each wrapper, so
    // the runtime hands out the same wrapper again and a reference compare finds the show (#87)
    private sealed class HeldShow(object window, object presentation, string name)
    {
        public object Window { get; private set; } = window;

        public object Presentation { get; } = presentation;

        public string Name { get; set; } = name;

        /// <summary>When the show was first missing from the show windows; null while it is listed.</summary>
        public TimeSpan? MissingSince { get; set; }

        /// <summary>While missing: the presentation could not be asked for its name yet.</summary>
        public bool NameUnread { get; set; }

        /// <summary>Holds <paramref name="window"/>, tracked in this poll, instead of the window held so far.</summary>
        public void ReplaceWindow(object window, ComScope com)
        {
            com.Keep(window);
            ComScope.Release(Window);
            Window = window;
        }

        public void Release()
        {
            ComScope.Release(Window);
            ComScope.Release(Presentation);
        }
    }

    private static object GetActiveObject(string progId)
    {
        CLSIDFromProgID(progId, out var clsid);
        GetActiveObject(ref clsid, IntPtr.Zero, out var instance);
        return instance;
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll", PreserveSig = false)]
    private static extern void GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
}

/// <summary>
/// The COM objects of one poll, released newest first when the poll ends. Values that are not COM
/// objects (strings, numbers, null) pass through untracked.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ComScope : IDisposable
{
    private readonly List<object> _objects = [];

    public int Count => _objects.Count;

    public T Track<T>(T value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            _objects.Add(value);
        }

        return value;
    }

    /// <summary>
    /// Takes one tracked count of <paramref name="value"/> out of the scope: the caller owns it now
    /// and gives it back with <see cref="Release"/>. A value that is no COM object is left alone.
    /// </summary>
    public void Keep(object value)
    {
        var index = _objects.FindLastIndex(tracked => ReferenceEquals(tracked, value));
        if (index >= 0)
        {
            _objects.RemoveAt(index);
        }
    }

    public void Dispose()
    {
        for (var i = _objects.Count - 1; i >= 0; i--)
        {
            Release(_objects[i]);
        }

        _objects.Clear();
    }

    /// <summary>Gives back one count of a COM object; values that are no COM object are ignored.</summary>
    public static void Release(object value)
    {
        if (!Marshal.IsComObject(value))
        {
            return;
        }

        try
        {
            Marshal.ReleaseComObject(value);
        }
        catch (Exception e) when (e is InvalidComObjectException or ArgumentException)
        {
            // Already released or no longer attached; nothing left to free.
        }
    }
}
