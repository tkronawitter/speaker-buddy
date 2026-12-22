namespace SpeakerBuddy.App.Tests;

public class ProgramTests
{
    // In a fake, so no test ever opens the dialog
    [Fact]
    public void A_second_start_logs_and_says_once_where_the_running_program_is()
    {
        var log = new MemoryLog();
        var shown = new List<string>();

        Assert.True(Program.EndsAsSecondStart(SingleInstanceState.AlreadyRunning, log.Write, shown.Add));

        Assert.Equal(["already running, exit"], log.Lines);
        Assert.Equal(
            [
                "Speaker Buddy is already running. Look for its icon at the right end of the taskbar, or behind the arrow (^) there."
                + "\n\nTo start it without auto-start: right-click the icon, choose \"Quit\", then start \"Speaker Buddy (no auto-start)\".",
            ],
            shown);
    }

    // The installer finds the message by its title; both sides must name the same one
    [Fact]
    public void The_installer_looks_for_the_title_of_the_message()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "installer")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        Assert.Contains($"FindWindowByWindowName('{Program.AlreadyRunningTitle}')",
            File.ReadAllText(Path.Combine(folder.FullName, "installer", "speaker-buddy.iss")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("First")]
    [InlineData("GuardFailed")]
    public void A_start_that_runs_shows_nothing(string state)
    {
        var log = new MemoryLog();

        Assert.False(Program.EndsAsSecondStart(Enum.Parse<SingleInstanceState>(state), log.Write,
            _ => Assert.Fail("a dialog over the slides")));
        Assert.Empty(log.Lines);
    }
}
