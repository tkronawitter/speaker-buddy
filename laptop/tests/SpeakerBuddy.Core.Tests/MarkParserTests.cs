using SpeakerBuddy.Core;

namespace SpeakerBuddy.Core.Tests;

public class MarkParserTests
{
    [Theory]
    [InlineData("## 10:00", 600)]
    [InlineData("## 0:30", 30)]
    [InlineData("## 99:59", 5999)]
    [InlineData("## 05:00", 300)]
    [InlineData("## 10:00 ", 600)]
    [InlineData("## 10:00   ", 600)]
    [InlineData("## 10:00\t", 600)]
    [InlineData("## 10:00 \t ", 600)]
    public void Valid_mark_lines_are_parsed(string line, int expectedSeconds)
    {
        Assert.True(MarkParser.TryParseLine(line, out var seconds));
        Assert.Equal(expectedSeconds, seconds);
    }

    [Theory]
    [InlineData("## 10:75")]
    [InlineData("## 10:00 Demo")]
    [InlineData("## 1:05:00")]
    [InlineData("##10:00")]
    [InlineData("## 100:00")]
    [InlineData("## 10:0")]
    [InlineData(" ## 10:00")]
    [InlineData("\t## 10:00")]
    [InlineData("## 10:00 x")]
    [InlineData("## 10:00\u00a0")]
    [InlineData("##  10:00")]
    [InlineData("# 10:00")]
    [InlineData("")]
    public void Lines_that_are_not_exactly_a_mark_are_rejected(string line)
    {
        Assert.False(MarkParser.TryParseLine(line, out _));
    }

    [Fact]
    public void Arabic_indic_digits_are_rejected()
    {
        Assert.False(MarkParser.TryParseLine("## \u0661\u0660:\u0660\u0660", out _));
    }

    [Theory]
    [InlineData("Intro\r## 5:00\rmore text", 300)]
    [InlineData("Intro\n## 5:00", 300)]
    [InlineData("Intro\v## 5:00", 300)]
    [InlineData("Intro\r\n## 5:00\r\n", 300)]
    public void Notes_are_split_on_cr_lf_and_vertical_tab(string notes, int expectedSeconds)
    {
        Assert.Equal(expectedSeconds, MarkParser.ParseNotes(notes));
    }

    [Fact]
    public void First_mark_in_the_notes_wins()
    {
        Assert.Equal(300, MarkParser.ParseNotes("## 5:00\r## 6:00"));
    }

    [Fact]
    public void Near_misses_before_a_valid_mark_are_skipped()
    {
        Assert.Equal(360, MarkParser.ParseNotes("## 5:75\r## 6:00"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("No mark here\r## 10:00 Demo")]
    public void Notes_without_a_mark_return_null(string? notes)
    {
        Assert.Null(MarkParser.ParseNotes(notes));
    }

    [Theory]
    [InlineData("## 10:75")]
    [InlineData("## 10:00 Demo")]
    [InlineData("## 1:05:00")]
    [InlineData("##10:00")]
    [InlineData(" ## 10:00")]
    [InlineData("# 10:00")]
    [InlineData("### 10:00")]
    [InlineData("## 100:00")]
    [InlineData("## 10 : 00")]
    [InlineData("## 10.00")]
    [InlineData("## 10,00")]
    [InlineData("## 0.30 ")]
    [InlineData("##10.00")]
    public void Lines_that_look_like_marks_are_near_misses(string line)
    {
        Assert.True(MarkParser.IsNearMiss(line));
    }

    // A dot or comma counts only for a line that holds nothing but the time: with a word after it,
    // the number is more likely a section number or a clock time in a heading
    [Theory]
    [InlineData("## 10:00")]
    [InlineData("## 10:00 ")]
    [InlineData("## Agenda")]
    [InlineData("Start at 10:00")]
    [InlineData("#hashtag")]
    [InlineData("")]
    [InlineData("## 3.5 Results")]
    [InlineData("## 3.5")]
    [InlineData("## 2.10 Release notes")]
    [InlineData("## 10.00 Uhr")]
    [InlineData("## 10,00 Uhr Kaffeepause")]
    public void Valid_marks_and_ordinary_text_are_not_near_misses(string line)
    {
        Assert.False(MarkParser.IsNearMiss(line));
    }

    [Fact]
    public void Near_misses_are_collected_from_all_lines_of_the_notes()
    {
        Assert.Equal(new[] { "## 10:75", "##12:00" }, MarkParser.NearMisses("## 10:75\r## 11:00\v##12:00"));
        Assert.Empty(MarkParser.NearMisses(null));
    }

    [Theory]
    [InlineData("## session length 60:00", 3600)]
    [InlineData("## Session Length 60:00", 3600)]
    [InlineData("## SESSION LENGTH 45:30", 2730)]
    [InlineData("## session length 0:45", 45)]
    [InlineData("## session length 120:00", 7200)]
    [InlineData("## session length 60:00 \t", 3600)]
    public void Valid_session_length_lines_are_parsed(string line, int expectedSeconds)
    {
        Assert.True(MarkParser.TryParseSessionLengthLine(line, out var seconds));
        Assert.Equal(expectedSeconds, seconds);
    }

    [Theory]
    [InlineData("## session length 0:00")]
    [InlineData("## session length 60:60")]
    [InlineData("## session length 60")]
    [InlineData("## session length 60:00 min")]
    [InlineData("## session length 1000:00")]
    [InlineData("##session length 60:00")]
    [InlineData("## session  length 60:00")]
    [InlineData("## sessionlength 60:00")]
    [InlineData(" ## session length 60:00")]
    [InlineData("## session lenght 60:00")]
    [InlineData("## length 60:00")]
    [InlineData("## session length 60 min")]
    [InlineData("## length 60")]
    [InlineData("## session length 60.00")]
    [InlineData("## session length 60m")]
    [InlineData("## session length 1h")]
    [InlineData("## Length: 1h")]
    [InlineData("## Session Länge 60")]
    [InlineData("## Session-Länge 60")]
    [InlineData("## Session Dauer 60")]
    // Pinned on purpose: a number with a dot after "Session" reads as a typed length
    [InlineData("## Session 1.5")]
    public void Lines_that_are_not_exactly_a_session_length_are_rejected_and_are_near_misses(string line)
    {
        Assert.False(MarkParser.TryParseSessionLengthLine(line, out _));
        Assert.True(MarkParser.IsNearMiss(line));
    }

    [Theory]
    [InlineData("## session length 60:00")]
    [InlineData("# Challenges 2")]
    [InlineData("## Lessons learned")]
    [InlineData("Session length is 60 minutes")]
    [InlineData("## Session 2: Demo")]
    [InlineData("## Session 2")]
    [InlineData("## Session 3 - Q&A")]
    [InlineData("## Lessons 1 to 3")]
    [InlineData("## Lens 50mm")]
    public void Valid_session_lengths_and_ordinary_text_are_not_near_misses(string line)
    {
        Assert.False(MarkParser.IsNearMiss(line));
    }

    [Fact]
    public void A_session_length_is_no_mark()
    {
        Assert.Null(MarkParser.ParseNotes("## session length 60:00"));
        Assert.False(MarkParser.TryParseLine("## session length 60:00", out _));
    }

    [Fact]
    public void All_session_lengths_of_the_notes_are_returned_in_order()
    {
        Assert.Equal(new[] { 3600, 2700 }, MarkParser.SessionLengths("## 52:00\r## session length 60:00\v## session length 45:00"));
        Assert.Empty(MarkParser.SessionLengths(null));
    }

    [Theory]
    [InlineData("## session start 14:30", 14, 30)]
    [InlineData("## session start 9:05", 9, 5)]
    [InlineData("## session start 09:05", 9, 5)]
    [InlineData("## session start 00:00", 0, 0)]
    [InlineData("## session start 0:00", 0, 0)]
    [InlineData("## session start 23:59", 23, 59)]
    [InlineData("## Session Start 14:30", 14, 30)]
    [InlineData("## SESSION START 14:30", 14, 30)]
    [InlineData("## session start 14:30 \t", 14, 30)]
    public void Valid_session_start_lines_are_parsed(string line, int hour, int minute)
    {
        Assert.True(MarkParser.TryParseSessionStartLine(line, out var start));
        Assert.Equal(new TimeOnly(hour, minute), start);
        Assert.False(MarkParser.IsNearMiss(line));
    }

    [Theory]
    [InlineData("## session start 25:00")]
    [InlineData("## session start 24:00")]
    [InlineData("## session start 14:60")]
    [InlineData("## session start 14.30")]
    [InlineData("## session start 9:5")]
    [InlineData("## session start 123:00")]
    [InlineData("## session start 14:30 Uhr")]
    [InlineData("## session start 14")]
    [InlineData("## start 14:30")]
    [InlineData("## session begin 14:30")]
    [InlineData("##session start 14:30")]
    [InlineData("## session  start 14:30")]
    [InlineData("## sessionstart 14:30")]
    [InlineData(" ## session start 14:30")]
    [InlineData("## session strat 14:30")]
    [InlineData("## session start 14:305")]
    [InlineData("## session start １４:30")]
    [InlineData("## start 14.30")]
    [InlineData("## start 9h30")]
    [InlineData("## start 14,30")]
    [InlineData("## session start 14 Uhr")]
    [InlineData("## session start 2pm")]
    [InlineData("## Startzeit 14:30")]
    public void Lines_that_are_not_exactly_a_session_start_are_rejected_and_are_near_misses(string line)
    {
        Assert.False(MarkParser.TryParseSessionStartLine(line, out _));
        Assert.True(MarkParser.IsNearMiss(line));
    }

    [Theory]
    [InlineData("Start at 14:30")]
    [InlineData("## Start here")]
    [InlineData("## Status 2")]
    [InlineData("## Stage 3")]
    [InlineData("## Stand 2024")]
    [InlineData("## Standort 3")]
    [InlineData("## Stage 2: Demo")]
    public void Ordinary_text_about_a_start_is_not_a_near_miss(string line)
    {
        Assert.False(MarkParser.IsNearMiss(line));
    }

    [Fact]
    public void A_session_start_is_neither_a_mark_nor_a_session_length()
    {
        Assert.Null(MarkParser.ParseNotes("## session start 14:30"));
        Assert.False(MarkParser.TryParseLine("## session start 14:30", out _));
        Assert.False(MarkParser.TryParseSessionLengthLine("## session start 14:30", out _));
        Assert.Empty(MarkParser.SessionLengths("## session start 14:30"));
        Assert.False(MarkParser.TryParseSessionStartLine("## session length 60:00", out _));
    }

    [Fact]
    public void All_session_starts_of_the_notes_are_returned_in_order()
    {
        Assert.Equal(
            new[] { new TimeOnly(14, 30), new TimeOnly(9, 0) },
            MarkParser.SessionStarts("## 52:00\r## session start 14:30\v## session length 60:00\n## session start 9:00"));
        Assert.Empty(MarkParser.SessionStarts(null));
    }
}
