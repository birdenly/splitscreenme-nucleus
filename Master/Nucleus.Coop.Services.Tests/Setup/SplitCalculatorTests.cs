using System.Collections.Generic;
using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Session;
using Xunit;

namespace Nucleus.Coop.Services.Tests;

public sealed class SplitCalculatorTests
{
    [Fact]
    public void ComputeSummary_StopsSafeCountBefore95PercentAndAveragesDeltas()
    {
        var baseline = new SplitTestSample { InstanceCount = 0, CpuPercent = 10, RamPercent = 30, GpuPercent = 5 };
        var samples = new List<SplitTestSample>
        {
            new SplitTestSample { InstanceCount = 1, CpuPercent = 30, RamPercent = 45, GpuPercent = 25 },
            new SplitTestSample { InstanceCount = 2, CpuPercent = 50, RamPercent = 60, GpuPercent = 45 },
            new SplitTestSample { InstanceCount = 3, CpuPercent = 70, RamPercent = 75, GpuPercent = 65 },
            new SplitTestSample { InstanceCount = 4, CpuPercent = 90, RamPercent = 90, GpuPercent = 85 },
            new SplitTestSample { InstanceCount = 5, CpuPercent = 96, RamPercent = 95, GpuPercent = 92 },
        };

        SplitTestSummary summary = SplitCalculatorCoordinator.ComputeSummary(samples, baseline);

        Assert.Equal(4, summary.SafeInstances);
        Assert.Equal(5, summary.TestedInstances);
        Assert.Equal(17.2, summary.AvgCpuDelta);
        Assert.Equal(13.0, summary.AvgRamDelta);
        Assert.Equal(17.4, summary.AvgGpuDelta);
    }

    [Fact]
    public void ComputeSummary_AllUnder95_ProjectsAdditionalSafeInstances()
    {
        var baseline = new SplitTestSample { InstanceCount = 0, CpuPercent = 10, RamPercent = 20, GpuPercent = null };
        var samples = new List<SplitTestSample>
        {
            new SplitTestSample { InstanceCount = 1, CpuPercent = 25, RamPercent = 35, GpuPercent = null },
            new SplitTestSample { InstanceCount = 2, CpuPercent = 40, RamPercent = 50, GpuPercent = null },
        };

        SplitTestSummary summary = SplitCalculatorCoordinator.ComputeSummary(samples, baseline);

        // From 2 instances (CPU 40%, RAM 50%) with +15%/inst: RAM headroom 45% / 15% = +3 -> 5 safe instances
        Assert.Equal(5, summary.SafeInstances);
        Assert.Equal(2, summary.TestedInstances);
        Assert.Equal(15.0, summary.AvgCpuDelta);
        Assert.Equal(15.0, summary.AvgRamDelta);
        Assert.Null(summary.AvgGpuDelta);
    }

    [Fact]
    public void SessionMetricsTracker_LogsOverallAverageAndLast30sAverage()
    {
        var tracker = new SessionMetricsTracker();
        var t0 = new System.DateTime(2026, 11, 29, 17, 0, 0, System.DateTimeKind.Utc);
        tracker.RecordSampleForTest(t0, 20.0, 40.0, 30.0);
        tracker.RecordSampleForTest(t0.AddSeconds(40), 80.0, 70.0, 90.0);
        tracker.RecordSampleForTest(t0.AddSeconds(50), 90.0, 80.0, 95.0);

        List<string> lines = tracker.StopAndFormatLines(t0.AddSeconds(55));

        Assert.Equal(2, lines.Count);
        Assert.Contains("Session average (3 samples)", lines[0]);
        Assert.Contains("Last 30s before end/crash (2 samples)", lines[1]);
        Assert.Contains("85", lines[1]); // avg CPU of last 30s = 85.0%
    }
}
