using System.Text;

namespace SpeakerBuddy.Core;

/// <summary>
/// Reads the settings file (#11): <c>name = value</c> lines, <c>#</c> at the start of a line makes it a
/// comment. Every line stands alone: one that is not understood is reported and keeps its default.
/// Only the colours are judged together, because each must differ from the others. Never throws on
/// any content.
/// </summary>
public static class SettingsParser
{
    /// <summary>WCAG contrast the digits need on a colour; 3.0 is the WCAG limit for large text.</summary>
    public const double MinimumContrast = 3.0;

    /// <summary>CIE76 distance the colours need from each other and from black.</summary>
    public const double MinimumDistance = 30;

    private const int MinimumTolerance = 10;
    private const int MaximumTolerance = 5 * 60;
    private const int MinimumDefaultLength = 5 * 60;

    /// <summary>Reads the bytes of the file: UTF-8, with or without a byte order mark.</summary>
    public static ParsedSettings Parse(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    public static ParsedSettings Parse(string text)
    {
        var problems = new List<SettingsProblem>();
        var seen = new Dictionary<string, int>();
        int? tolerance = null;
        int? length = null;
        var colors = new Colors(problems);

        using var reader = new StringReader(text);
        for (var number = 1; reader.ReadLine() is { } raw; number++)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                problems.Add(new SettingsProblem(number, SettingsText.NoNameAndValue));
                continue;
            }

            var written = line[..equals].TrimEnd();
            var value = line[(equals + 1)..].TrimStart();
            var name = CanonicalName(written);
            if (name is not (SettingsText.Tolerance or SettingsText.DefaultLength) && !Colors.Knows(name))
            {
                problems.Add(new SettingsProblem(number, SettingsText.UnknownName(written)));
                continue;
            }

            // The first one counts, also when its value is wrong
            if (!seen.TryAdd(name, number))
            {
                problems.Add(new SettingsProblem(number, SettingsText.AlreadySet(name, seen[name])));
                continue;
            }

            if (name == SettingsText.Tolerance)
            {
                if (!TryParseTolerance(value, out tolerance))
                {
                    problems.Add(new SettingsProblem(number, SettingsText.BadTolerance(value)));
                }
            }
            else if (name == SettingsText.DefaultLength)
            {
                if (TryParseTime(value, out var seconds) && seconds >= MinimumDefaultLength)
                {
                    length = seconds;
                }
                else
                {
                    problems.Add(new SettingsProblem(number, SettingsText.BadDefaultLength(value)));
                }
            }
            else
            {
                colors.Set(number, name, value);
            }
        }

        var scheme = colors.Judge();
        return new ParsedSettings(new TalkSettings(tolerance, length, scheme), [.. problems.OrderBy(p => p.Line)]);
    }

    // Any case, any spaces between the words, and "color" for "colour"
    private static string CanonicalName(string written)
    {
        var words = written.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words is ["color", ..])
        {
            words[0] = "colour";
        }

        return string.Join(' ', words);
    }

    // Only m:ss: a bare number could mean minutes or seconds
    private static bool TryParseTolerance(string value, out int? tolerance)
    {
        tolerance = null;
        if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!value.Contains(':', StringComparison.Ordinal)
            || !TryParseTime(value, out var seconds)
            || seconds is < MinimumTolerance or > MaximumTolerance)
        {
            return false;
        }

        tolerance = seconds;
        return true;
    }

    // As for --length, but int.TryParse also takes NUL characters at the end, which a command line
    // never holds and a file can
    private static bool TryParseTime(string value, out int seconds)
    {
        seconds = 0;
        return !value.Contains('\0', StringComparison.Ordinal) && TalkLength.TryParseArgument(value, out seconds);
    }

    // The three colours: a missing one counts as its default, and one refused line refuses them all
    private sealed class Colors(List<SettingsProblem> problems)
    {
        private const int Black = 0x000000;

        private static readonly (string Name, string Default)[] Known =
        [
            (SettingsText.OnPlan, ColorScheme.Default.Green),
            (SettingsText.Ahead, ColorScheme.Default.Red),
            (SettingsText.Behind, ColorScheme.Default.Purple),
        ];

        private readonly List<(int Line, string Name, string Text)> _own = [];
        private bool _refused;

        public static bool Knows(string name) => Known.Any(known => known.Name == name);

        public void Set(int line, string name, string value)
        {
            if (ColorMath.TryParse(value, out _))
            {
                _own.Add((line, name, value.ToUpperInvariant()));
            }
            else
            {
                Refuse(line, SettingsText.BadColor(name, Known.First(known => known.Name == name).Default, value));
            }
        }

        public ColorScheme Judge()
        {
            // With a colour missing for its format, a comparison with that one's default would blame the wrong line
            var comparable = !_refused;
            for (var i = 0; i < _own.Count; i++)
            {
                var (line, name, text) = _own[i];
                var rgb = Rgb(text);
                if (ColorMath.Contrast(rgb, ColorMath.DigitColor(rgb)) < MinimumContrast)
                {
                    // Only white digits ever get here (tested), so darker is always the right advice
                    Refuse(line, SettingsText.TooBright(name, text));
                }
                else if (ColorMath.Distance(rgb, Black) < MinimumDistance)
                {
                    Refuse(line, SettingsText.TooDark(name, text));
                }
                else if (comparable)
                {
                    // Of two own colours the later line gets the problem; a default never does
                    var others = _own.Take(i).Select(own => (own.Name, own.Text))
                        .Concat(Known.Where(known => _own.All(own => own.Name != known.Name)));
                    foreach (var (otherName, otherText) in others)
                    {
                        if (ColorMath.Distance(rgb, Rgb(otherText)) < MinimumDistance)
                        {
                            Refuse(line, SettingsText.TooClose(name, text, otherName, otherText));
                            break;
                        }
                    }
                }
            }

            return _refused
                ? ColorScheme.Default
                : new ColorScheme(ColorScheme.Default.Neutral, Final(0), Final(1), Final(2));
        }

        private string Final(int index) =>
            _own.Where(own => own.Name == Known[index].Name).Select(own => own.Text).FirstOrDefault() ?? Known[index].Default;

        private void Refuse(int line, string reason)
        {
            _refused = true;
            problems.Add(new SettingsProblem(line, reason, ResetsColors: true));
        }

        private static int Rgb(string text) => ColorMath.TryParse(text, out var rgb) ? rgb : Black;
    }
}
