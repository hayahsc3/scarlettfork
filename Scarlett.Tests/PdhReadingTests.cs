using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

/// <summary>
/// PdhReading against Windows' own processor counters, which every Windows has: checks the PDH value layouts (a single
/// value and a wildcard's array). Where counters are switched off (Open gives null) there is nothing to check.
/// </summary>
public class PdhReadingTests
{
    [Fact]
    public void A_single_counter_reads_a_value()
    {
        using var q = PdhReading.Open(@"\Processor Information(_Total)\Processor Frequency");
        if (q == null) return;
        Assert.True(q.Collect());
        Assert.True(q.Value(0) > 0);
    }

    [Fact]
    public void A_wildcard_counter_reads_its_largest_instance()
    {
        using var q = PdhReading.Open(@"\Processor Information(*)\Processor Frequency");
        if (q == null) return;
        Assert.True(q.Collect());
        Assert.True(q.Largest(0) > 0);
    }

    [Fact]
    public void A_wildcard_counter_adds_its_instances_up()
    {
        // Every processor, their group's total and the PC's: more than the largest of them alone.
        using var q = PdhReading.Open(@"\Processor Information(*)\Processor Frequency");
        if (q == null) return;
        Assert.True(q.Collect());
        Assert.True(q.Sum(0) > q.Largest(0));
    }

    [Fact]
    public void A_sum_can_keep_to_instances_by_the_end_of_their_name()
    {
        // The totals ("0,_Total", "_Total") alone: less than every processor and total together, and still some.
        using var q = PdhReading.Open(@"\Processor Information(*)\Processor Frequency");
        if (q == null) return;
        Assert.True(q.Collect());
        double? totals = q.Sum(0, "_Total");
        Assert.True(totals > 0);
        Assert.True(totals < q.Sum(0));
        Assert.Null(q.Sum(0, "no such name"));
    }

    [Fact]
    public void A_wildcard_without_instances_has_no_sum()
    {
        using var q = PdhReading.Open(@"\Processor Information(no such processor*)\Processor Frequency");
        if (q == null) return;
        q.Collect();
        Assert.Null(q.Sum(0));
    }

    [Fact]
    public void A_path_that_does_not_exist_is_refused() =>
        Assert.Null(PdhReading.Open(@"\No Such Category(_Total)\Nothing"));
}
