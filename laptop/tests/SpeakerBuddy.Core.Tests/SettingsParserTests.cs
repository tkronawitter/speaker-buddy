using System.Text;
using SpeakerBuddy.Core;

namespace SpeakerBuddy.Core.Tests;

public class SettingsParserTests
{
    private static readonly ColorScheme Defaults = ColorScheme.Default;

    private static string[] Reasons(ParsedSettings parsed) => [.. SettingsText.Problems(parsed.Problems)];

    private static string Problem(string text) => Assert.Single(Reasons(SettingsParser.Parse(text)));

    [Fact]
    public void Every_setting_is_read()
    {
        var parsed = SettingsParser.Parse("""
            # my settings
            tolerance = 1:30
            default talk length = 44:30

            colour on plan = #006000
            colour ahead = #0000c0
            colour behind = #a00000
            """);

        Assert.Empty(parsed.Problems);
        Assert.Equal(new TalkSettings(90, 2670, new ColorScheme("#000000", "#006000", "#0000C0", "#A00000")), parsed.Settings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n# tolerance = 1:00\n  # tolerance = 2:00\n")]
    [InlineData("tolerance = auto")]
    [InlineData("tolerance = AUTO")]
    public void Nothing_set_gives_the_defaults(string text)
    {
        var parsed = SettingsParser.Parse(text);

        Assert.Empty(parsed.Problems);
        Assert.Equal(TalkSettings.Default, parsed.Settings);
    }

    [Theory]
    [InlineData("\n", false)]
    [InlineData("\n", true)]
    [InlineData("\r\n", false)]
    [InlineData("\r\n", true)]
    public void Line_ends_and_a_byte_order_mark_do_not_matter(string lineEnd, bool mark)
    {
        var text = string.Join(lineEnd, "tolerance = 1:00", "# comment", "nonsense", "default talk length = 30");
        var parsed = SettingsParser.Parse([.. mark ? Encoding.UTF8.GetPreamble() : [], .. Encoding.UTF8.GetBytes(text)]);

        Assert.Equal(new TalkSettings(60, 1800, Defaults), parsed.Settings);
        Assert.Equal(3, Assert.Single(parsed.Problems).Line);
    }

    [Theory]
    [InlineData("tolerance=1:00")]
    [InlineData("  \ttolerance \t =   1:00  \t")]
    [InlineData("TOLERANCE = 1:00")]
    public void Spaces_and_case_do_not_matter(string line)
    {
        Assert.Equal(60, SettingsParser.Parse(line).Settings.ToleranceSeconds);
    }

    [Theory]
    [InlineData("color ahead = #0000C0")]
    [InlineData("Color  Ahead=#0000c0")]
    public void Color_is_read_as_colour(string line)
    {
        Assert.Equal(Defaults with { Red = "#0000C0" }, SettingsParser.Parse(line).Settings.Colors);
    }

    [Theory]
    [InlineData("0:10", 10)]
    [InlineData("5:00", 300)]
    [InlineData("0:09", null)]
    [InlineData("5:01", null)]
    [InlineData("9", null)]
    [InlineData("1", null)]
    [InlineData("-1:00", null)]
    [InlineData("", null)]
    public void Tolerance_is_limited(string value, int? expected)
    {
        var parsed = SettingsParser.Parse($"tolerance = {value}");

        Assert.Equal(expected, parsed.Settings.ToleranceSeconds);
        Assert.Equal(
            expected is null
                ? [$"line 1 not used: tolerance must be auto or 0:10 to 5:00 (minutes:seconds), found \"{value}\""]
                : [],
            Reasons(parsed));
    }

    [Theory]
    [InlineData("5", 300)]
    [InlineData("5:00", 300)]
    [InlineData("999", 59940)]
    [InlineData("999:59", 59999)]
    [InlineData("4:59", null)]
    [InlineData("3", null)]
    [InlineData("1000", null)]
    [InlineData("1000:00", null)]
    [InlineData("45 min", null)]
    [InlineData("", null)]
    public void Default_talk_length_is_limited(string value, int? expected)
    {
        var parsed = SettingsParser.Parse($"default talk length = {value}");

        Assert.Equal(expected, parsed.Settings.DefaultLengthSeconds);
        Assert.Equal(
            expected is null
                ? [$"line 1 not used: default talk length must be 5 to 999 minutes, such as 45 or 44:30, found \"{value}\""]
                : [],
            Reasons(parsed));
    }

    [Fact]
    public void Every_line_stands_alone_and_problems_come_in_file_order()
    {
        var parsed = SettingsParser.Parse("""
            tolerence = 1:00

            colour ahead = red
            tolerance = 1:00
            tolerance = 2:00
            just words
            = 5
            default talk length = 3
            """);

        Assert.Equal(new TalkSettings(60, null, Defaults), parsed.Settings);
        Assert.Equal(
            [
                "line 1 not used: unknown name \"tolerence\", use one of these: tolerance, default talk length, colour on plan, colour ahead, colour behind",
                "line 3 not used, all three default colours apply: colour ahead must look like #C00000, found \"red\"",
                "line 5 not used: tolerance is already set in line 4; delete one of the two lines",
                "line 6 not used: expected \"name = value\", such as \"tolerance = 1:00\"",
                "line 7 not used: expected \"name = value\", such as \"tolerance = 1:00\"",
                "line 8 not used: default talk length must be 5 to 999 minutes, such as 45 or 44:30, found \"3\"",
            ],
            Reasons(parsed));
    }

    // The first line counts, also a wrong one, and "color" is no second name
    [Fact]
    public void A_second_line_for_the_same_setting_is_never_used()
    {
        var parsed = SettingsParser.Parse("tolerance = 9\ntolerance = 1:00\ncolour ahead = #0000C0\ncolor ahead = #00D900");

        Assert.Equal(new TalkSettings(null, null, Defaults with { Red = "#0000C0" }), parsed.Settings);
        Assert.Equal([1, 2, 4], parsed.Problems.Select(p => p.Line));
    }

    [Fact]
    public void A_file_that_is_no_text_never_throws()
    {
        var random = new Random(11);
        for (var i = 0; i < 200; i++)
        {
            var bytes = new byte[random.Next(4096)];
            random.NextBytes(bytes);
            var parsed = SettingsParser.Parse(bytes);

            Assert.Equal(TalkSettings.Default, parsed.Settings);
            Assert.All(Reasons(parsed), line => Assert.DoesNotContain(line, char.IsControl));
        }
    }

    [Fact]
    public void Many_problems_and_long_values_stay_short_in_the_log()
    {
        var lines = Reasons(SettingsParser.Parse(string.Join('\n', Enumerable.Repeat(new string('x', 500) + " = 1", 25))));

        Assert.Equal(21, lines.Length);
        Assert.Equal("5 more lines not used", lines[^1]);
        Assert.All(lines, line => Assert.True(line.Length < 250, line));
    }

    // Colours

    [Fact]
    public void The_default_colours_pass_when_set_by_hand()
    {
        var parsed = SettingsParser.Parse("colour on plan = #00A000\ncolour ahead = #C00000\ncolour behind = #8000A0");

        Assert.Empty(parsed.Problems);
        Assert.Equal(Defaults, parsed.Settings.Colors);
    }

    [Theory]
    [InlineData("#00B000")]
    [InlineData("#00D900")]
    public void A_colour_too_bright_for_white_digits_is_refused(string color)
    {
        Assert.Equal(
            $"line 1 not used, all three default colours apply: colour on plan {color} is too bright for the digits, choose a darker colour",
            Problem($"colour on plan = {color}"));
    }

    [Fact]
    public void A_colour_with_black_digits_can_pass()
    {
        Assert.Empty(SettingsParser.Parse("colour on plan = #00FF00").Problems);
    }

    [Fact]
    public void A_colour_near_black_is_refused()
    {
        Assert.Equal(
            "line 1 not used, all three default colours apply: colour behind #100010 is too close to black, choose a brighter colour",
            Problem("colour behind = #100010"));
    }

    // The default of the other colour has no line, so the own colour gets the problem
    [Fact]
    public void A_colour_close_to_a_default_is_refused_on_its_own_line()
    {
        Assert.Equal(
            "line 2 not used, all three default colours apply: colour behind #C01000 is too close to colour ahead #C00000, choose a colour that differs more",
            Problem("\ncolour behind = #C01000"));
    }

    [Fact]
    public void Of_two_close_own_colours_the_later_line_is_refused()
    {
        Assert.Equal(
            "line 2 not used, all three default colours apply: colour ahead #0000C0 is too close to colour behind #0000D0, choose a colour that differs more",
            Problem("colour behind = #0000D0\ncolour ahead = #0000C0"));
    }

    [Theory]
    [InlineData("#00D900")]
    [InlineData("green")]
    [InlineData("")]
    public void One_bad_colour_resets_all_three_and_only_its_line_is_named(string bad)
    {
        var parsed = SettingsParser.Parse($"tolerance = 1:00\ncolour ahead = #0000C0\ncolour on plan = {bad}\ncolour behind = #A00000");

        Assert.Equal(new TalkSettings(60, null, Defaults), parsed.Settings);
        Assert.Equal(3, Assert.Single(parsed.Problems).Line);
        Assert.Contains("all three default colours apply: colour on plan ", Assert.Single(Reasons(parsed)), StringComparison.Ordinal);
    }

    // int.TryParse takes trailing NULs for no characters at all; one in a colour made every state
    // line of the talk throw
    [Theory]
    [InlineData("colour on plan = #8000\0\0")]
    [InlineData("tolerance = 1:0\0")]
    [InlineData("tolerance = 1\0:00")]
    [InlineData("default talk length = 45\0")]
    [InlineData("default talk length = 44:3\0")]
    public void A_value_with_a_nul_is_refused(string line)
    {
        var parsed = SettingsParser.Parse(line);

        Assert.Single(parsed.Problems);
        Assert.Equal(TalkSettings.Default, parsed.Settings);
    }

    [Fact]
    public void Every_accepted_colour_can_be_sent_to_the_timer()
    {
        const string characters = "0123456789abcdefABCDEF\0\0\0 #+-xg\u0661\uFF11";
        var random = new Random(11);
        var accepted = 0;
        for (var i = 0; i < 20000; i++)
        {
            var value = string.Concat(Enumerable.Range(0, 6).Select(_ => characters[random.Next(characters.Length)]));
            var colors = SettingsParser.Parse($"colour ahead = #{value}").Settings.Colors;
            accepted += colors == Defaults ? 0 : 1;
            foreach (var color in Enum.GetValues<EvaluationColor>())
            {
                // Throws for a colour the protocol does not allow
                Protocol.Serialize(new StateLine(colors.For(color), null));
            }
        }

        Assert.NotEqual(0, accepted);
    }

    [Fact]
    public void Orange_like_overtime_is_allowed()
    {
        Assert.Empty(SettingsParser.Parse("colour on plan = #FF8000").Problems);
    }

    // The created file

    [Fact]
    public void The_untouched_template_changes_nothing()
    {
        var parsed = SettingsParser.Parse(SettingsText.Template);

        Assert.Empty(parsed.Problems);
        Assert.Equal(TalkSettings.Default, parsed.Settings);
    }

    // Only the five setting lines: the explanations hold examples with "=" too
    [Fact]
    public void The_uncommented_template_shows_the_defaults_and_a_talk_length()
    {
        string[] names = [SettingsText.Tolerance, SettingsText.DefaultLength, SettingsText.OnPlan, SettingsText.Ahead, SettingsText.Behind];
        var uncommented = 0;
        var lines = SettingsText.Template.ReplaceLineEndings("\n").Split('\n').Select(line =>
        {
            if (!names.Any(name => line.StartsWith($"#{name} = ", StringComparison.Ordinal)))
            {
                return line;
            }

            uncommented++;
            return line[1..];
        });

        var parsed = SettingsParser.Parse(string.Join('\n', lines));

        Assert.Equal(5, uncommented);
        Assert.Empty(parsed.Problems);
        Assert.Equal(TalkSettings.Default with { DefaultLengthSeconds = 2700 }, parsed.Settings);
    }

    [Fact]
    public void The_log_names_only_what_differs_from_the_defaults()
    {
        Assert.Equal("loaded: defaults", SettingsText.Loaded(TalkSettings.Default));
        Assert.Equal(
            "loaded: tolerance 1:00, default talk length 45:00, own colours",
            SettingsText.Loaded(new TalkSettings(60, 2700, Defaults with { Red = "#0000C0" })));
    }
}
