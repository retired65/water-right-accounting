using System.Collections.Generic;
using Idwr.WaterAccounting.Core.Accounting;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public sealed class ProportionalReachLossAllocatorTests
{
    [Fact]
    public void HundredPercentLoss_AllowsFullUpstreamAllocation_ShiftsLossToStorage()
    {
        var reaches = new List<ReachLossNode>
        {
            new() { ReachId = "UP", Index = 0, DownstreamReachIndex = 1, TotalInflowCfs = 100, TotalOutflowCfs = 100, NetGainLossCfs = 0, InitialNaturalInflowCfs = 100 },
            new() { ReachId = "SINK", Index = 1, DownstreamReachIndex = -1, TotalInflowCfs = 150, TotalOutflowCfs = 0, NetGainLossCfs = -150, InitialNaturalInflowCfs = 100 }
        };
        var alloc = new ProportionalReachLossAllocator();
        alloc.InitializeNetwork(reaches);

        Assert.Equal(100.0, alloc.GetMaxAllocatableNaturalFlow(reaches, 0), 6);
        Assert.Equal(100.0, alloc.AllocatePriorityDiversion(reaches, 0, 100.0), 6);
        Assert.Equal(0.0, reaches[1].NaturalFlowLossCfs, 6);
        Assert.Equal(150.0, reaches[1].StoredFlowLossCfs, 6);
    }

    [Fact]
    public void PartialLoss_FeedbackConservesTotalPhysicalLoss()
    {
        var reaches = new List<ReachLossNode>
        {
            new() { ReachId = "R0", Index = 0, DownstreamReachIndex = -1, TotalInflowCfs = 200, TotalOutflowCfs = 120, NetGainLossCfs = -80, InitialNaturalInflowCfs = 100 }
        };
        var alloc = new ProportionalReachLossAllocator();
        alloc.InitializeNetwork(reaches);

        Assert.Equal(60.0, alloc.AllocatePriorityDiversion(reaches, 0, 60.0), 6);
        Assert.Equal(16.0, reaches[0].NaturalFlowLossCfs, 6);
        Assert.Equal(64.0, reaches[0].StoredFlowLossCfs, 6);
        Assert.Equal(24.0, reaches[0].RemainingNaturalOutflowCfs, 6);
        Assert.Equal(96.0, reaches[0].RemainingStoredOutflowCfs, 6);
    }

    [Fact]
    public void MultiReachChain_AppliesCumulativeSurvivalFactor()
    {
        var reaches = new List<ReachLossNode>
        {
            new() { ReachId = "R0", Index = 0, DownstreamReachIndex = 1, TotalInflowCfs = 200, TotalOutflowCfs = 160, NetGainLossCfs = -40, InitialNaturalInflowCfs = 100 },
            new() { ReachId = "R1", Index = 1, DownstreamReachIndex = -1, TotalInflowCfs = 160, TotalOutflowCfs = 120, NetGainLossCfs = -40, InitialNaturalInflowCfs = 80 }
        };
        var alloc = new ProportionalReachLossAllocator();
        alloc.InitializeNetwork(reaches);

        Assert.Equal(40.0, alloc.AllocatePriorityDiversion(reaches, 1, 40.0), 6);
        Assert.Equal(50.0, alloc.GetMaxAllocatableNaturalFlow(reaches, 0), 6);
    }
}
