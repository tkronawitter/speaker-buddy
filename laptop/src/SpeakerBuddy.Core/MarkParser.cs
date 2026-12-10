using System.Text.RegularExpressions;

namespace SpeakerBuddy.Core;

/// <summary>
/// Reads time marks from speaker notes (requirement L-01). A mark is a line consisting of exactly
/// <c>## m:ss</c>: minutes 0 to 99 with one or two digits, seconds 00 to 59, nothing else on the line
/// except trailing spaces or tabs.
/// </summary>
public static partial class MarkParser
{
    // PowerPoint separates paragraphs with \r and line breaks within a paragraph with \v.
    private static readonly char[] LineSeparators = ['\r', '\n', '\v'];

    // Trailing whitespace is invisible in the notes pane, so it does not invalidate a mark.
    private static readonly char[] TrailingWhitespace = [' ', '\t'];

    [GeneratedRegex("^## ([0-9]{1,2}):([0-5][0-9])$", RegexOptions.CultureInvariant)]
    private static partial Regex MarkLine();

    // Looks like an attempted mark: hashes, then a time-like "digits:digit" somewhere after them.
    [GeneratedRegex(@"^\s*#{1,3}\s*[0-9]{1,3}\s*:\s*[0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex NearMissLine();

    // A mark typed with a dot or comma, such as "## 10.00" or "## 10,00": only when nothing but the
    // time is on the line, so "## 3.5 Results" or "## 10.00 Uhr" in a heading is no near miss.
    [GeneratedRegex(@"^\s*#{1,3}\s*[0-9]{1,3}\s*[.,]\s*[0-9]{2}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex DottedNearMissLine();

    // The planned talk length: "## session length m:ss", the words in any case, minutes as for --length.
    [GeneratedRegex("^## session length ([0-9]{1,3}):([0-5][0-9])$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SessionLengthLine();

    // The start time of the talk: "## session start H:MM" or "HH:MM", 24 h, 00:00 to 23:59, the words
    // in any case.
    [GeneratedRegex("^## session start ([01]?[0-9]|2[0-3]):([0-5][0-9])$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SessionStartLine();

    // Looks like an attempted session length or start: hashes, a word starting with "ses" or "len"
    // and then a time-like number ("60:00", "60.00", "14.30", "9h30"), or a bare number at the end
    // of the line, optionally with a unit (min, m, h, Uhr, am, pm), after "len..." or after "ses..."
    // and a second word for length, start or duration, English or German ("## session length 60",
    // "## session length 60m", "## session start 14 Uhr", "## Session-Länge 60",
    // "## Session Dauer 60"), or a word starting with "sta" and then a time of day
    // ("## start 14:30", "## start 14.30", "## start 14,30"). Headings with a plain number, such as
    // "## Session 2: Demo", "## Stand 2024" or "## Stage 3", are no near misses.
    [GeneratedRegex(
        @"^\s*#{1,3}[^0-9]*\b("
            + @"(ses|len)[^0-9]*[0-9]+\s*[:.,h]\s*[0-9]"
            + @"|(len|ses\w*[\s:-]+(len|län|lan|sta|dau|beg))[^0-9]*[0-9]+\s*(min\w*|m|h|uhr|[ap]m)?\s*$"
            + @"|sta[^0-9]*[0-9]{1,2}\s*[:.,h]\s*[0-9])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SessionNearMissLine();

    /// <summary>Parses one line. Returns false unless the whole line, without trailing whitespace, is a mark.</summary>
    public static bool TryParseLine(string line, out int seconds)
    {
        line = line.TrimEnd(TrailingWhitespace);
        var match = MarkLine().Match(line);
        if (!match.Success || match.Length != line.Length)
        {
            seconds = 0;
            return false;
        }

        seconds = (int.Parse(match.Groups[1].ValueSpan) * 60) + int.Parse(match.Groups[2].ValueSpan);
        return true;
    }

    /// <summary>
    /// Parses one line as the planned talk length, <c>## session length m:ss</c>. It is no mark: it
    /// only sets <c>L</c>. Returns false unless the whole line, without trailing whitespace, is one
    /// with a length above zero.
    /// </summary>
    public static bool TryParseSessionLengthLine(string line, out int seconds)
    {
        line = line.TrimEnd(TrailingWhitespace);
        var match = SessionLengthLine().Match(line);
        seconds = match.Success
            ? (int.Parse(match.Groups[1].ValueSpan) * 60) + int.Parse(match.Groups[2].ValueSpan)
            : 0;
        return seconds > 0;
    }

    /// <summary>
    /// Parses one line as the start time of the talk, <c>## session start H:MM</c> or <c>HH:MM</c>
    /// (24 h, 00:00 to 23:59). It is no mark. Returns false unless the whole line, without trailing
    /// whitespace, is one.
    /// </summary>
    public static bool TryParseSessionStartLine(string line, out TimeOnly start)
    {
        line = line.TrimEnd(TrailingWhitespace);
        var match = SessionStartLine().Match(line);
        start = match.Success
            ? new TimeOnly(int.Parse(match.Groups[1].ValueSpan), int.Parse(match.Groups[2].ValueSpan))
            : default;
        return match.Success;
    }

    /// <summary>
    /// True for a line that looks like a mark but is not one, such as <c>## 10:75</c>,
    /// <c>## 10:00 Demo</c>, <c>## 1:05:00</c>, <c>##10:00</c> or <c>## 10.00</c> (requirement
    /// L-09), or like a session length or start but is neither, such as
    /// <c>## session lenght 60:00</c>, <c>## length 60:00</c>, <c>## session start 25:00</c> or
    /// <c>## start 14:30</c>.
    /// </summary>
    public static bool IsNearMiss(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return (NearMissLine().IsMatch(line) && !TryParseLine(line, out _))
            || DottedNearMissLine().IsMatch(line)
            || (SessionNearMissLine().IsMatch(line)
                && !TryParseSessionLengthLine(line, out _)
                && !TryParseSessionStartLine(line, out _));
    }

    /// <summary>All lines of the notes that look like marks, session lengths or starts but are not (L-09).</summary>
    public static IReadOnlyList<string> NearMisses(string? notes) =>
        string.IsNullOrEmpty(notes) ? [] : notes.Split(LineSeparators).Where(IsNearMiss).ToList();

    /// <summary>The session lengths in the notes of one slide, in line order; usually none or one.</summary>
    public static IReadOnlyList<int> SessionLengths(string? notes)
    {
        if (string.IsNullOrEmpty(notes))
        {
            return [];
        }

        var lengths = new List<int>();
        foreach (var line in notes.Split(LineSeparators))
        {
            if (TryParseSessionLengthLine(line, out var seconds))
            {
                lengths.Add(seconds);
            }
        }

        return lengths;
    }

    /// <summary>The session starts in the notes of one slide, in line order; usually none or one.</summary>
    public static IReadOnlyList<TimeOnly> SessionStarts(string? notes)
    {
        if (string.IsNullOrEmpty(notes))
        {
            return [];
        }

        var starts = new List<TimeOnly>();
        foreach (var line in notes.Split(LineSeparators))
        {
            if (TryParseSessionStartLine(line, out var start))
            {
                starts.Add(start);
            }
        }

        return starts;
    }

    /// <summary>Returns the first mark in the notes of one slide, or null if there is none.</summary>
    public static int? ParseNotes(string? notes)
    {
        if (string.IsNullOrEmpty(notes))
        {
            return null;
        }

        foreach (var line in notes.Split(LineSeparators))
        {
            if (TryParseLine(line, out var seconds))
            {
                return seconds;
            }
        }

        return null;
    }
}
