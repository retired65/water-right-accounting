using Idwr.WaterAccounting.Core;
using Idwr.WaterAccounting.Core.Accounting;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class CanalLoopRoutingTests
{
    [Fact]
    public void DirectedNetwork_OffSpineCanalLoopAndReachPropagation_RestoresDownstreamNaturalFlow()
    {
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "GAGE_100", GageId = 100, Name = "Upper Gage", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "JCT_DIV1", GageId = 0, Name = "Canal Headgate Turnout", ReachIndex = 1 });
        net.AddNode(new DiversionNode { NodeId = "DIV_101", StationId = 101, Name = "BranchDiversion Upper Spillback Canal", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "JCT_MID", GageId = 0, Name = "Mid-Canal Junction", ReachIndex = 1 });
        net.AddNode(new DiversionNode { NodeId = "DIV_102", StationId = 102, Name = "BranchDiversion Mid-Canal Lateral", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "JCT_RET", GageId = 0, Name = "Spillback Reconnection", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_200", GageId = 200, Name = "Lower Gage", ReachIndex = 1, IsOutlet = true });

        // Primary mainstem spine: GAGE_100 -> JCT_DIV1 -> JCT_RET -> GAGE_200
        net.Connect("GAGE_100", "JCT_DIV1", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_DIV1", "JCT_RET", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_RET", "GAGE_200", lagDays: 0, efficiency: 1.0);

        // Off-spine canal loop with intermediate junction (JCT_MID) reconnecting at JCT_RET (LagDays=0)
        net.Connect("JCT_DIV1", "DIV_101", lagDays: 0, efficiency: 1.0);
        net.Connect("DIV_101", "JCT_MID", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_MID", "DIV_102", lagDays: 0, efficiency: 1.0);
        net.Connect("DIV_101", "JCT_RET", lagDays: 0, efficiency: 1.0);

        var basin = new BasinConfiguration
        {
            BasinId = "test_loop_basin",
            Reaches = new List<ReachDefinition>
            {
                new(1, "Reach 1", 100, 200, new List<int>(), null, 0, double.PositiveInfinity),
                new(2, "Reach 2", 150, 200, new List<int>(), null, 0, double.PositiveInfinity)
            },
            StationToReach = new Dictionary<int, int>
            {
                [100] = 1,
                [101] = 1,
                [102] = 1,
                [103] = 2,
                [200] = 2
            }
        };

        double afToCfs = 1.0 / LegacyFortranParser.CfsToAf;
        var rights = new List<WaterRight>
        {
            new("R1", "STN_101", new DateOnly(1890, 1, 1), 1, 500.0 * afToCfs, double.PositiveInfinity, false, false, "01-01", "12-31"),
            new("R2", "STN_102", new DateOnly(1895, 1, 1), 1, 200.0 * afToCfs, double.PositiveInfinity, false, false, "01-01", "12-31"),
            new("R3", "STN_103", new DateOnly(1900, 1, 1), 2, 400.0 * afToCfs, double.PositiveInfinity, false, false, "01-01", "12-31")
        };

        var obs = new List<DailyReachObservation>
        {
            new(new DateOnly(2014, 7, 1), 1, 600.0, 600.0,
                new Dictionary<string, double> { ["STN_101"] = 500.0, ["STN_102"] = 200.0 }, 0.0, 0.0, 0.0),
            new(new DateOnly(2014, 7, 1), 2, 600.0, 600.0,
                new Dictionary<string, double> { ["STN_103"] = 400.0 }, 0.0, 0.0, 0.0)
        };

        var reachGains = new Dictionary<int, double> { [1] = 600.0, [2] = 0.0 };

        var res = WaterRightAllocator.AllocateDailyNaturalFlow(
            rights, obs, reachGains, maxReach: 2, network: net,
            currentDate: new DateOnly(2014, 7, 1), basin: basin);

        Assert.Equal(500.0, res.AllocatedByStationAf[101], 1);
        Assert.Equal(100.0, res.AllocatedByStationAf[102], 1);
        Assert.Equal(400.0, res.AllocatedByStationAf[103], 1);
        Assert.Equal(100.0, res.PassThroughAtOutletAf, 1);
    }

    [Theory]
    [InlineData(Idwr.WaterAccounting.Core.Accounting.ReachLossAllocationMode.NaturalFlowWriteOff)]
    [InlineData(Idwr.WaterAccounting.Core.Accounting.ReachLossAllocationMode.Proportional)]
    public void AllocateDailyNaturalFlow_UpstreamOfGageUngagedTributaryDiversion_AllocatesFullNaturalFlow(
        Idwr.WaterAccounting.Core.Accounting.ReachLossAllocationMode lossMode)
    {
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "SRC_0", GageId = 0, Name = "Ungaged Tributary Headwater", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "JCT_DIV_101", GageId = 0, Name = "Tributary Turnout", ReachIndex = 1 });
        net.AddNode(new DiversionNode { NodeId = "DIV_101", StationId = 101, Name = "Upper Tributary Canal", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_100", GageId = 100, Name = "Reach Upstream Gage", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_200", GageId = 200, Name = "Reach Outlet Gage", ReachIndex = 1, IsOutlet = true });

        net.Connect("SRC_0", "JCT_DIV_101", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_DIV_101", "DIV_101", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_DIV_101", "GAGE_100", lagDays: 0, efficiency: 1.0);
        net.Connect("GAGE_100", "GAGE_200", lagDays: 0, efficiency: 1.0);

        var basin = new BasinConfiguration
        {
            BasinId = "test_ungaged_trib",
            Reaches = new List<ReachDefinition>
            {
                new(1, "Reach 1", 100, 200, new List<int>(), null, 0, double.PositiveInfinity)
            },
            StationToReach = new Dictionary<int, int> { [100] = 1, [101] = 1, [200] = 1 }
        };

        double afToCfs = 1.0 / LegacyFortranParser.CfsToAf;
        var rights = new List<WaterRight>
        {
            new("R1", "STN_101", new DateOnly(1890, 1, 1), 1, 200.0 * afToCfs, double.PositiveInfinity, false, false, "01-01", "12-31")
        };

        var obs = new List<DailyReachObservation>
        {
            new(new DateOnly(2014, 7, 1), 1, 400.0, 250.0,
                new Dictionary<string, double> { ["STN_101"] = 150.0 }, 0.0, 0.0, 0.0)
        };

        var reachGains = new Dictionary<int, double> { [1] = 400.0 };

        var res = WaterRightAllocator.AllocateDailyNaturalFlow(
            rights, obs, reachGains, maxReach: 1, network: net,
            currentDate: new DateOnly(2014, 7, 1), basin: basin, reachLossMode: lossMode);

        Assert.Equal(150.0, res.AllocatedByStationAf[101], 1);
    }

    [Fact]
    public void AllocateProportionalGisNetwork_MultiSegmentReachLoss_ConservesPhysicalConveyanceLoss()
    {
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "GAGE_100", GageId = 100, Name = "Upper Gage", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "JCT_MID", GageId = 0, Name = "Interior Subdivision Node", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "JCT_DIV_101", GageId = 0, Name = "Canal Turnout", ReachIndex = 1 });
        net.AddNode(new DiversionNode { NodeId = "DIV_101", StationId = 101, Name = "Mainstem Canal", ReachIndex = 1 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_200", GageId = 200, Name = "Outlet Gage", ReachIndex = 1, IsOutlet = true });

        net.Connect("GAGE_100", "JCT_MID", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_MID", "JCT_DIV_101", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_DIV_101", "DIV_101", lagDays: 0, efficiency: 1.0);
        net.Connect("JCT_DIV_101", "GAGE_200", lagDays: 0, efficiency: 1.0);

        var basin = new BasinConfiguration
        {
            BasinId = "test_prop_loss_conservation",
            Reaches = new List<ReachDefinition>
            {
                new(1, "Reach 1", 100, 200, new List<int>(), null, 0, double.PositiveInfinity)
            },
            StationToReach = new Dictionary<int, int> { [100] = 1, [101] = 1, [200] = 1 }
        };

        double afToCfs = 1.0 / LegacyFortranParser.CfsToAf;
        var rights = new List<WaterRight>
        {
            new("R1", "STN_101", new DateOnly(1890, 1, 1), 1, 200.0 * afToCfs, double.PositiveInfinity, false, false, "01-01", "12-31")
        };

        // 500 AF inflow (300 AF natural + 200 AF stored), 200 AF diverted, 50 AF conveyance loss -> 250 AF outflow
        var obs = new List<DailyReachObservation>
        {
            new(new DateOnly(2014, 7, 1), 1, 500.0, 250.0,
                new Dictionary<string, double> { ["STN_101"] = 200.0 }, 0.0, 0.0, 0.0)
        };

        // Net reach residual = 250 - 500 + 200 = -50 AF conveyance loss
        var reachGains = new Dictionary<int, double> { [1] = -50.0 };

        var res = WaterRightAllocator.AllocateDailyNaturalFlow(
            rights, obs, reachGains, maxReach: 1, network: net,
            currentDate: new DateOnly(2014, 7, 1), basin: basin,
            reachLossMode: Idwr.WaterAccounting.Core.Accounting.ReachLossAllocationMode.Proportional);

        double totalNfLoss = res.EdgeNaturalFlowLossAf?.Values.Sum() ?? 0.0;
        double totalStorLoss = res.EdgeStoredFlowLossAf?.Values.Sum() ?? 0.0;

        Assert.Equal(50.0, totalNfLoss + totalStorLoss, 2);
        Assert.Equal(0.0, res.EdgeNaturalFlowLossAf!["JCT_MID->JCT_DIV_101"], 2);
        Assert.Equal(0.0, res.EdgeStoredFlowLossAf!["JCT_MID->JCT_DIV_101"], 2);
    }
}