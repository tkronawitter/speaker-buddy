namespace SpeakerBuddy.Core;

/// <summary>
/// What the settings file (#11) can change about a talk; one immutable object, so a show start takes
/// all of it at once.
/// </summary>
/// <param name="ToleranceSeconds">A fixed tolerance, or null for the rule of <see cref="TalkLength.Tolerance"/>.</param>
/// <param name="DefaultLengthSeconds">Talk length for a deck that gives none, or null.</param>
/// <param name="Colors">The colours sent to the timer.</param>
public sealed record TalkSettings(int? ToleranceSeconds, int? DefaultLengthSeconds, ColorScheme Colors)
{
    /// <summary>The settings without a file.</summary>
    public static TalkSettings Default { get; } = new(null, null, ColorScheme.Default);

    /// <summary>The fixed tolerance, else the one that follows from the talk length.</summary>
    public int ToleranceFor(int? lengthSeconds) => ToleranceSeconds ?? TalkLength.Tolerance(lengthSeconds);
}

/// <summary>A line of the settings file that is not used.</summary>
/// <param name="Line">Line number, from 1.</param>
/// <param name="Reason">Why, as shown in the log and by <c>--check</c>.</param>
/// <param name="ResetsColors">True for a refused colour: it takes the other two colours with it.</param>
public sealed record SettingsProblem(int Line, string Reason, bool ResetsColors = false);

/// <summary>The settings a file gives, and its lines that are not used, in file order.</summary>
public sealed record ParsedSettings(TalkSettings Settings, IReadOnlyList<SettingsProblem> Problems);
