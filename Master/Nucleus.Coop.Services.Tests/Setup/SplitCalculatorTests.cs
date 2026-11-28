using Nucleus.Bridge.Contracts;
using Nucleus.Coop.Services.Session;
using Xunit;

namespace Nucleus.Coop.Services.Tests;

public sealed class SplitCalculatorTests
{
    [Fact]
    public void ComputeCapacity_16GbWith6GbPerInstance_Allows2PhysicalAnd3Virtual()
    {
        // Idle PC: 16 GB total RAM, ~13.5 GB free physical RAM, ~20 GB free virtual/commit memory
        var baseline = new SplitCalculator.IdleBaseline(
            totalRamMb: 16384,
            availableRamMb: 13824,
            availableVirtualMb: 20480);

        SplitCapacity result = SplitCalculator.ComputeCapacity(baseline, instanceRamMb: 6144, plannedInstances: 3);

        Assert.Equal(2, result.MaxPhysicalInstances);
        Assert.Equal(3, result.MaxVirtualInstances);
        Assert.True(result.ExceedsPhysicalRam);
        Assert.Equal((long)System.Math.Ceiling(6144 * 1.7), result.ProjectedHeadroomMb);
    }

    [Fact]
    public void ComputeCapacity_WithinPhysicalRam_DoesNotFlagExceeds()
    {
        var baseline = new SplitCalculator.IdleBaseline(16384, 14000, 20000);

        SplitCapacity result = SplitCalculator.ComputeCapacity(baseline, instanceRamMb: 6000, plannedInstances: 2);

        Assert.Equal(2, result.MaxPhysicalInstances);
        Assert.False(result.ExceedsPhysicalRam);
    }
}
