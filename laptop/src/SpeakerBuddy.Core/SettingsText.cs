using System.Globalization;

namespace SpeakerBuddy.Core;

/// <summary>Every text about the settings file (#11): the file itself, the reasons, log, --check and tray.</summary>
public static class SettingsText
{
    // The names in the file, as the messages write them
    public const string Tolerance = "tolerance";
    public const string DefaultLength = "default talk length";
    public const string OnPlan = "colour on plan";
    public const string Ahead = "colour ahead";
    public const string Behind = "colour behind";

    /// <summary>What "Open settings" writes when there is no file yet: every setting is there, but commented out.</summary>
    public const string Template = """
        # Settings for Speaker Buddy
        #
        # To change a value, remove the # at the start of its line, change the value and save the file.
        # Example: "#tolerance = auto" becomes "tolerance = 1:00".
        # In a colour line keep the second #: "colour ahead = #C00000".
        #
        # To check it, right-click the tray icon after saving. "Open settings" with nothing after it: all
        # lines are used. "Open settings (line 7 not used)": the default applies, "Open log" says why.
        #
        # A change applies from the next start of a slide show, never during a running one.

        # How far you may be from a time mark and still see the "on plan" colour.
        # auto = talk length divided by 45, at least 0:45. Or a fixed time from 0:10 to 5:00 (minutes:seconds).
        #tolerance = auto

        # Talk length if the notes give none, that is: no "## session length" line and no time mark of 5:00
        # or later. Whole minutes (45) or minutes:seconds (44:30), from 5 to 999 minutes. Without this line
        # there is no default length.
        #default talk length = 45

        # Colours of the timer:
        #   on plan = keep your pace
        #   ahead   = you are too fast, talk slower
        #   behind  = you are too slow, talk faster
        # Colour codes such as #C00000. Search the web for "colour picker" to find one.
        # The white or black digits must stay readable, and the three colours must differ clearly from each
        # other and from black. If one of them does not, all three defaults apply.
        # A colour near orange (#FF8000) is hard to tell apart from the orange that blinks when the talk
        # length is over.
        #colour on plan = #00A000
        #colour ahead = #C00000
        #colour behind = #8000A0

        """;

    // Reasons why a line is not used

    public static string BadTolerance(string found) => $"tolerance must be auto or 0:10 to 5:00 (minutes:seconds), found \"{Short(found)}\"";

    public static string BadDefaultLength(string found) =>
        $"default talk length must be 5 to 999 minutes, such as 45 or 44:30, found \"{Short(found)}\"";

    public static string BadColor(string name, string example, string found) =>
        $"{name} must look like {example}, found \"{Short(found)}\"";

    public static string UnknownName(string found) =>
        $"unknown name \"{Short(found)}\", use one of these: {string.Join(", ", Tolerance, DefaultLength, OnPlan, Ahead, Behind)}";

    public static string AlreadySet(string name, int line) =>
        $"{name} is already set in line {line}; delete one of the two lines";

    public const string NoNameAndValue = "expected \"name = value\", such as \"tolerance = 1:00\"";

    public static string TooBright(string name, string color) =>
        $"{name} {color} is too bright for the digits, choose a darker colour";

    public static string TooClose(string name, string color, string otherName, string otherColor) =>
        $"{name} {color} is too close to {otherName} {otherColor}, choose a colour that differs more";

    public static string TooDark(string name, string color) => $"{name} {color} is too close to black, choose a brighter colour";

    // Log (with LogPrefix) and --check

    public const string LogPrefix = "settings: ";

    /// <summary>More problems than this are only counted, so a file that is no text does not flood the log.</summary>
    public const int MaxProblemLines = 20;

    public static IEnumerable<string> Problems(IReadOnlyList<SettingsProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var lines = problems.Take(MaxProblemLines).Select(problem =>
            $"line {problem.Line} not used{(problem.ResetsColors ? ", all three default colours apply" : string.Empty)}: {problem.Reason}");
        return problems.Count > MaxProblemLines ? lines.Append($"{problems.Count - MaxProblemLines} more lines not used") : lines;
    }

    public static string Unreadable(bool lastStay, string message) =>
        $"file cannot be read, the {(lastStay ? "last settings stay" : "defaults apply")}. "
        + $"Close other programs that use it and save it again: {message}";

    public static string TooLarge(bool lastStay, int kilobytes) =>
        $"file cannot be used, the {(lastStay ? "last settings stay" : "defaults apply")}: "
        + $"it is larger than {kilobytes} KB. Delete it and choose \"{Open}\" for a new one";

    public const string NoFile = "defaults apply (no settings file)";

    /// <summary>Names only what differs from the defaults.</summary>
    public static string Loaded(TalkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var own = new List<string>();
        if (settings.ToleranceSeconds is int tolerance)
        {
            own.Add($"tolerance {Time(tolerance)}");
        }

        if (settings.DefaultLengthSeconds is int length)
        {
            own.Add($"default talk length {Time(length)}");
        }

        if (settings.Colors != ColorScheme.Default)
        {
            own.Add("own colours");
        }

        return "loaded: " + (own.Count == 0 ? "defaults" : string.Join(", ", own));
    }

    public static string CheckHeading(string path) => $"Settings ({path}):";

    // Tray

    public const string Open = "Open settings";

    public static string OpenEntry(IReadOnlyList<SettingsProblem> problems, bool unreadable)
    {
        ArgumentNullException.ThrowIfNull(problems);
        return unreadable ? $"{Open} (file cannot be read)"
            : problems.Count switch
            {
                0 => Open,
                1 => $"{Open} (line {problems[0].Line} not used)",
                var count => $"{Open} ({count} lines not used)",
            };
    }

    public static string NotOpened(string folder) => $"Settings could not be opened: see {folder}";

    private static string Time(int seconds) => string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");

    // What the file says can be anything, also no text at all: it stays one short line
    private static string Short(string found)
    {
        const int max = 40;
        var text = string.Concat(found.Take(max).Select(c => char.IsControl(c) || char.IsSurrogate(c) ? '?' : c));
        return found.Length > max ? text + "..." : text;
    }
}
