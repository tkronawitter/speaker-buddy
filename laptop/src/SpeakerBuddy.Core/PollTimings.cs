using System.Globalization;

namespace SpeakerBuddy.Core;

/// <summary>
/// The PowerPoint poll durations of one show, for one summary line when it ends (#76): count,
/// median, p95 and slowest, plus how many polls failed. A failed poll counts in the timings too: a
/// busy PowerPoint rejects calls within milliseconds, and leaving them out would hide it. "Failed"
/// also covers the polls while a show is missing from PowerPoint's list (a cloud save, or the grace
/// after a closed deck). Not thread-safe; the poll thread owns it.
/// </summary>
public sealed class PollTimings
{
    /// <summary>A poll this long or longer is slow and logged with its <see cref="SlowBucket"/>.</summary>
    public static readonly TimeSpan Slow = TimeSpan.FromSeconds(1);

    // Whole milliseconds; a one-hour show at four polls a second keeps about 14,400 of them
    private readonly List<int> _milliseconds = [];
    private int _failed;

    /// <summary>
    /// The coarse range of a slow poll, or null below <see cref="Slow"/>. Ranges instead of the
    /// exact duration, so a run of slow polls gives the same line and the log's repeat filter
    /// folds it into a count.
    /// </summary>
    public static string? SlowBucket(TimeSpan took) => took < Slow ? null : took.TotalSeconds switch
    {
        < 2 => "1-2 s",
        < 5 => "2-5 s",
        _ => "5 s or more",
    };

    public void Add(TimeSpan took, bool ok)
    {
        _milliseconds.Add((int)Math.Min(took.TotalMilliseconds, int.MaxValue));
        if (!ok)
        {
            _failed++;
        }
    }

    public void Clear()
    {
        _milliseconds.Clear();
        _failed = 0;
    }

    /// <summary>The summary line, or null without polls. Median and p95 by nearest rank.</summary>
    public string? Summary()
    {
        if (_milliseconds.Count == 0)
        {
            return null;
        }

        var sorted = _milliseconds.ToArray();
        Array.Sort(sorted);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"show polls: {sorted.Length}, median {Rank(sorted, 0.50)} ms, p95 {Rank(sorted, 0.95)} ms, "
                + $"slowest {sorted[^1]} ms, failed {_failed}");
    }

    private static int Rank(int[] sorted, double quantile) =>
        sorted[Math.Max(0, (int)Math.Ceiling(quantile * sorted.Length) - 1)];
}
