using SpeakerBuddy.Core;

namespace SpeakerBuddy.Core.Tests;

public class TalkLengthTests
{
    [Theory]
    [InlineData(45 * 60, 60)]
    [InlineData(30 * 60, 45)]
    [InlineData(15 * 60, 45)]
    [InlineData(90 * 60, 120)]
    public void Tolerance_is_a_45th_of_the_length_with_a_45_second_floor(int lengthSeconds, int expected)
    {
        Assert.Equal(expected, TalkLength.Tolerance(lengthSeconds));
    }

    [Fact]
    public void Tolerance_without_a_length_is_the_floor()
    {
        Assert.Equal(45, TalkLength.Tolerance(null));
    }

    [Fact]
    public void Argument_wins_over_the_highest_mark()
    {
        var marks = MarkSet.Build([new SlideNotes(1, false, "## 29:00")]);

        Assert.Equal(2700, TalkLength.ResolveWithSource(2700, marks).Seconds);
    }

    [Fact]
    public void Highest_mark_of_at_least_five_minutes_is_used_without_argument()
    {
        var marks = MarkSet.Build([new SlideNotes(1, false, "## 2:00"), new SlideNotes(5, false, "## 5:00")]);

        Assert.Equal(300, TalkLength.ResolveWithSource(null, marks).Seconds);
    }

    [Fact]
    public void Highest_mark_below_five_minutes_gives_no_length_without_argument()
    {
        var marks = MarkSet.Build([new SlideNotes(1, false, "## 4:00")]);

        Assert.Null(TalkLength.ResolveWithSource(null, marks).Seconds);
    }

    [Fact]
    public void Precedence_is_argument_then_session_length_then_highest_mark()
    {
        var marks = MarkSet.Build(
        [
            new SlideNotes(10, false, "## 50:00"),
            new SlideNotes(30, false, "## session length 60:00"),
        ]);

        Assert.Equal(new ResolvedLength(2700, LengthSource.Argument, null), TalkLength.ResolveWithSource(2700, marks));
        Assert.Equal(new ResolvedLength(3600, LengthSource.SessionLength, 30), TalkLength.ResolveWithSource(null, marks));
    }

    [Fact]
    public void A_session_length_below_five_minutes_still_counts()
    {
        var marks = MarkSet.Build([new SlideNotes(1, false, "## session length 3:00")]);

        Assert.Equal(180, TalkLength.ResolveWithSource(null, marks).Seconds);
    }

    [Fact]
    public void The_highest_mark_names_its_slide()
    {
        var marks = MarkSet.Build([new SlideNotes(1, false, "## 2:00"), new SlideNotes(7, false, "## 29:30")]);

        Assert.Equal(new ResolvedLength(1770, LengthSource.HighestMark, 7), TalkLength.ResolveWithSource(null, marks));
    }

    [Fact]
    public void No_marks_and_no_argument_gives_no_length()
    {
        Assert.Null(TalkLength.ResolveWithSource(null, MarkSet.Build([])).Seconds);
    }

    [Theory]
    [InlineData("45", 2700)]
    [InlineData("30", 1800)]
    [InlineData(" 45 ", 2700)]
    [InlineData("44:30", 2670)]
    [InlineData("0:45", 45)]
    [InlineData("120:00", 7200)]
    public void Length_argument_accepts_minutes_or_m_ss(string text, int expected)
    {
        Assert.True(TalkLength.TryParseArgument(text, out var seconds));
        Assert.Equal(expected, seconds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("0:00")]
    [InlineData("-5")]
    [InlineData("45min")]
    [InlineData("44:5")]
    [InlineData("44:60")]
    [InlineData("1:00:00")]
    [InlineData("4,5")]
    [InlineData("1000")]
    public void Invalid_length_arguments_are_rejected(string? text)
    {
        Assert.False(TalkLength.TryParseArgument(text, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_argument_is_rejected(int argument)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TalkLength.ResolveWithSource(argument, MarkSet.Build([])).Seconds);
    }

    // Settings file (#11): the default is the last of the four sources
    [Fact]
    public void The_default_of_the_settings_file_counts_only_when_nothing_else_gives_a_length()
    {
        var short_ = MarkSet.Build([new SlideNotes(1, false, "## 4:59")]);
        var highest = MarkSet.Build([new SlideNotes(3, false, "## 5:00")]);
        var session = MarkSet.Build([new SlideNotes(2, false, "## session length 3:00"), new SlideNotes(3, false, "## 50:00")]);

        Assert.Equal(new ResolvedLength(2700, LengthSource.SettingsFile, null), TalkLength.ResolveWithSource(null, short_, 2700));
        Assert.Equal(new ResolvedLength(300, LengthSource.HighestMark, 3), TalkLength.ResolveWithSource(null, highest, 2700));
        Assert.Equal(new ResolvedLength(180, LengthSource.SessionLength, 2), TalkLength.ResolveWithSource(null, session, 2700));
        Assert.Equal(new ResolvedLength(600, LengthSource.Argument, null), TalkLength.ResolveWithSource(600, session, 2700));
    }

    [Theory]
    [InlineData(null, 2700, 60)]
    [InlineData(null, null, 45)]
    [InlineData(90, 2700, 90)]
    [InlineData(10, null, 10)]
    public void A_fixed_tolerance_replaces_the_rule(int? fixedTolerance, int? length, int expected)
    {
        Assert.Equal(expected, new TalkSettings(fixedTolerance, null, ColorScheme.Default).ToleranceFor(length));
    }
}
