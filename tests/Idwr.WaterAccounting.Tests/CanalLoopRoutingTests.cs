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
}