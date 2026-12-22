using SpeakerBuddy.Core;

namespace SpeakerBuddy.Core.Tests;

public class ColorMathTests
{
    private const int White = 0xFFFFFF;
    private const int Black = 0x000000;

    // Worked out by hand from tc_contrast_color in view.c: (299 r + 587 g + 114 b) / 1000, whole
    // numbers, black digits from 128 on
    [Theory]
    [InlineData(0x7F7F7F, White)] // 127000 -> 127
    [InlineData(0x808080, Black)] // 128000 -> 128
    [InlineData(0x00DA00, White)] // 127966 -> 127, rounded it would be 128
    [InlineData(0x00DB00, Black)] // 128553 -> 128
    [InlineData(0xFF5700, White)] // 127314 -> 127
    [InlineData(0xFF5900, Black)] // 128488 -> 128
    [InlineData(0x0000FF, White)] // 29070 -> 29
    [InlineData(0x000000, White)]
    [InlineData(0xFFFFFF, Black)]
    public void The_digit_colour_follows_the_firmware_rule(int background, int expected)
    {
        Assert.Equal(expected, ColorMath.DigitColor(background));
    }

    // "Too bright, choose a darker colour" is the only advice for a low contrast, so black digits
    // must never be the unreadable ones
    [Fact]
    public void Only_white_digits_can_be_hard_to_read()
    {
        int[] steps = [.. Enumerable.Range(0, 52).Select(i => i * 5)];
        Assert.Equal(255, steps[^1]);

        var unreadable = (from r in steps
                          from g in steps
                          from b in steps
                          let color = (r << 16) | (g << 8) | b
                          let digits = ColorMath.DigitColor(color)
                          where ColorMath.Contrast(color, digits) < SettingsParser.MinimumContrast
                          select digits).ToList();

        Assert.NotEmpty(unreadable);
        Assert.All(unreadable, digits => Assert.Equal(White, digits));
    }

    [Fact]
    public void Contrast_and_distance_match_known_values()
    {
        Assert.Equal(21, ColorMath.Contrast(Black, White), 3);
        Assert.Equal(1, ColorMath.Contrast(0x123456, 0x123456), 3);
        Assert.Equal(100, ColorMath.Distance(Black, White), 1);

        // Red in Lab is 53.24, 80.09, 67.20: its length is the distance from black
        Assert.Equal(117.3, ColorMath.Distance(Black, 0xFF0000), 1);
    }

    [Theory]
    [InlineData("#00a0Ff", true)]
    [InlineData("00A0FF", false)]
    [InlineData("#00A0F", false)]
    [InlineData("#00A0FF0", false)]
    [InlineData("#00A0FG", false)]
    [InlineData("#-0A0FF", false)]
    [InlineData("# 0A0F ", false)]
    [InlineData("", false)]
    public void Only_a_hash_and_six_hex_digits_are_a_colour(string text, bool valid)
    {
        Assert.Equal(valid, ColorMath.TryParse(text, out var rgb));
        Assert.Equal(valid ? 0x00A0FF : 0, rgb);
    }
}
