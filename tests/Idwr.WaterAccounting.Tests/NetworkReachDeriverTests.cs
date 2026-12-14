using Idwr.WaterAccounting.Core;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class NetworkReachDeriverTests
{
    /// <summary>Two gaged branches (A, B) join above an outlet gage C. A diversion keeps its off-river headgate location and connects through
    /// a junction (dead-end branch); a reservoir sits on branch B; a canal gage that leaves the river must not end a reach; a "gage" node
    /// whose station only has diversion records is a diversion; the GIS outlet number is aliased to the history's.</summary>
    private static RiverNetwork BuildNetwork()
    {
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "SRC_A", Name = "A source", GageId = 0 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_A", Name = "Gage A", GageId = 1001 });
        net.AddNode(new HeadwaterInflowNode { NodeId = "SRC_B", Name = "B source", GageId = 0 });
        net.AddNode(new ReservoirNode { NodeId = "RES_77", Name = "Lake B", CapacityAf = 1000 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_B", Name = "Gage B", GageId = 1002 });
        net.AddNode(new ConfluenceNode { NodeId = "CONF", Name = "Confluence" });
        net.AddNode(new ConfluenceNode { NodeId = "JCT_DIV_2001", Name = "Turnout" });
        net.AddNode(new DiversionNode { NodeId = "DIV_2001", Name = "Canal X", StationId = 2001 });
        net.AddNode(new StreamGageNode { NodeId = "WRA_9", Name = "Pump Y (typed as gage)", GageId = 2002 });
        net.AddNode(new ConfluenceNode { NodeId = "JCT_CANAL", Name = "Canal Z turnout" });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_CANAL", Name = "Canal Z below drop", GageId = 1009 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_C", Name = "Gage C", GageId = 1099, IsOutlet = true });

        net.Connect("SRC_A", "GAGE_A");
        net.Connect("GAGE_A", "CONF");
        net.Connect("SRC_B", "RES_77");
        net.Connect("RES_77", "GAGE_B");
        net.Connect("GAGE_B", "CONF");
        net.Connect("CONF", "JCT_DIV_2001");
        net.Connect("JCT_DIV_2001", "DIV_2001", reachSubtype: 3);   // off-reach headgate: dead end
        net.Connect("JCT_DIV_2001", "WRA_9");
        net.Connect("WRA_9", "JCT_CANAL");
        net.Connect("JCT_CANAL", "GAGE_CANAL", reachSubtype: 3);    // canal gage that leaves the river
        net.Connect("JCT_CANAL", "GAGE_C");
        return net;
    }

    [Fact]
    public void Derive_BranchedGraph_ReachesEndAtMeasuredRiverNodes()
    {
        var basin = new BasinConfiguration { BasinId = "test", ReachTopology = "graph" };
        basin.GageAliases[1099] = 3000;
        basin.Reservoirs.Add(new ReservoirDefinition(77, "Lake B", 1, 1, 1000));
        var flow = new HashSet<int> { 1001, 1002, 1009, 3000 };
        var div = new HashSet<int> { 2001, 2002 };
        var mean = new Dictionary<int, double> { [1001] = 500, [1002] = 200, [3000] = 650 };

        var r = NetworkReachDeriver.Derive(basin, BuildNetwork(), flow, div, mean, new[] { 2001, 2002, 2999 },
            offGraphGages: s => s == 2999 ? new[] { 1001 } : Array.Empty<int>());

        var reaches = r.Basin.Reaches.ToDictionary(x => x.DownstreamGageStn);
        Assert.Equal(3, reaches.Count);                                   // A, B and the aliased outlet; the canal gage is not a reach end
        Assert.DoesNotContain(1009, reaches.Keys);
        var outlet = reaches[3000];
        Assert.Equal(1001, outlet.UpstreamGageStn);                       // larger inflow is the upstream gage
        Assert.Equal(new List<int> { 1002 }, outlet.TributaryInflowStns);
        Assert.Equal(outlet.ReachIndex, r.Basin.StationToReach[2001]);    // headgate diversion joins its junction's reach
        Assert.Equal(outlet.ReachIndex, r.Basin.StationToReach[2002]);    // gage-typed pump treated as a diversion
        Assert.Equal(reaches[1001].ReachIndex, r.Basin.StationToReach[2999]); // off-graph station placed by its gage chain
        Assert.Equal(reaches[1002].ReachIndex, r.Basin.Reservoirs.Single().ReachIndex);
        Assert.Equal(77, reaches[1002].ReservoirStn);
        Assert.Contains(r.Network.Nodes, n => n is DiversionNode { NodeId: "WRA_9", StationId: 2002 });
        Assert.True(reaches[1001].ReachIndex < outlet.ReachIndex && reaches[1002].ReachIndex < outlet.ReachIndex);
    }
}
