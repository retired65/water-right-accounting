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
    [Fact]
    public void Derive_ForkWithGageOnEachBranch_SecondGageIsAnOutletOfTheReachAbove()
    {
        // St Anthony gage -> fork; the river branch passes the South Fork gage, the tributary branch (with a canal) the North Fork gage;
        // both forks rejoin above the Rexburg outlet gage (SNKWRAPC reach 19 ends at both fork gages)
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "SRC", Name = "Source", GageId = 0 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_UP", Name = "Up", GageId = 5000 });
        net.AddNode(new ConfluenceNode { NodeId = "FORK", Name = "Fork" });
        net.AddNode(new DiversionNode { NodeId = "DIV_NF", Name = "North fork canal", StationId = 5101 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_NF", Name = "North Fork", GageId = 5100 });
        net.AddNode(new DiversionNode { NodeId = "DIV_SF", Name = "South fork canal", StationId = 5201 });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_SF", Name = "South Fork", GageId = 5200 });
        net.AddNode(new ConfluenceNode { NodeId = "JOIN", Name = "Join" });
        net.AddNode(new StreamGageNode { NodeId = "GAGE_OUT", Name = "Outlet", GageId = 5300, IsOutlet = true });
        net.Connect("SRC", "GAGE_UP"); net.Connect("GAGE_UP", "FORK");
        net.Connect("FORK", "DIV_SF"); net.Connect("DIV_SF", "GAGE_SF"); net.Connect("GAGE_SF", "JOIN");
        net.Connect("FORK", "DIV_NF", reachSubtype: 2); net.Connect("DIV_NF", "GAGE_NF", reachSubtype: 2); net.Connect("GAGE_NF", "JOIN", reachSubtype: 2);
        net.Connect("JOIN", "GAGE_OUT");
        var basin = new BasinConfiguration { BasinId = "fork", ReachTopology = "graph" };
        var r = NetworkReachDeriver.Derive(basin, net, new HashSet<int> { 5000, 5100, 5200, 5300 }, new HashSet<int> { 5101, 5201 },
            new Dictionary<int, double> { [5000] = 900, [5100] = 300, [5200] = 500, [5300] = 800 }, new[] { 5101, 5201 });

        var reaches = r.Basin.Reaches;
        Assert.Equal(3, reaches.Count);                                    // up, the forked reach, the outlet: no reach without inflow
        var forked = reaches.Single(x => x.UpstreamGageStn == 5000);
        var second = Assert.Single(forked.CoOutflowStns!);
        Assert.Contains(forked.DownstreamGageStn, new[] { 5100, 5200 });
        Assert.Contains(second, new[] { 5100, 5200 });
        Assert.NotEqual(forked.DownstreamGageStn, second);
        Assert.Equal(forked.ReachIndex, r.Basin.StationToReach[5101]);   // both forks' diversions are in the forked reach
        Assert.Equal(forked.ReachIndex, r.Basin.StationToReach[5201]);
        var outlet = reaches.Single(x => x.DownstreamGageStn == 5300);
        Assert.Equal(new[] { 5100, 5200 }, new[] { outlet.UpstreamGageStn }.Concat(outlet.TributaryInflowStns).OrderBy(x => x));
    }
    [Fact]
    public void Derive_UnmeasuredCanalTurnouts_TakeTheDifferenceOfTheMeasurementsAroundThem()
    {
        // river gage -> junction -> outlet gage; a canal leaves at the junction: measured head -> turnout A -> canal gage -> turnout B -> end gage,
        // and turnout B also delivers into a second canal measured above and below the delivery (Crosscut 16B in network form)
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "SRC", Name = "Source", GageId = 0 });
        net.AddNode(new StreamGageNode { NodeId = "G_UP", Name = "Up", GageId = 7000 });
        net.AddNode(new DiversionNode { NodeId = "HEAD", Name = "Canal head", StationId = 7100 });
        net.AddNode(new StreamGageNode { NodeId = "G_OUT", Name = "Outlet", GageId = 7900, IsOutlet = true });
        net.AddNode(new DiversionNode { NodeId = "T_A", Name = "Turnout A", StationId = 7101 });
        net.AddNode(new StreamGageNode { NodeId = "G_MID", Name = "Canal middle", GageId = 7110 });
        net.AddNode(new DiversionNode { NodeId = "T_B", Name = "Turnout B", StationId = 7101 });
        net.AddNode(new StreamGageNode { NodeId = "G_END", Name = "Canal end", GageId = 7120 });
        net.AddNode(new StreamGageNode { NodeId = "G_SB_UP", Name = "Second canal above", GageId = 7200 });
        net.AddNode(new ConfluenceNode { NodeId = "J_SB", Name = "Second canal at delivery" });
        net.AddNode(new StreamGageNode { NodeId = "G_SB_DN", Name = "Second canal below", GageId = 7210 });
        net.AddNode(new StreamGageNode { NodeId = "SINK_SB", Name = "Sink second canal", GageId = 0 });
        net.AddNode(new StreamGageNode { NodeId = "SINK_END", Name = "Sink canal end", GageId = 0 });
        net.Connect("SRC", "G_UP"); net.Connect("G_UP", "HEAD"); net.Connect("HEAD", "G_OUT");
        net.Connect("HEAD", "T_A", reachSubtype: 3); net.Connect("T_A", "G_MID", reachSubtype: 3); net.Connect("G_MID", "T_B", reachSubtype: 3);
        net.Connect("T_B", "G_END", reachSubtype: 3); net.Connect("G_END", "SINK_END", reachSubtype: 3);
        net.Connect("G_SB_UP", "J_SB", reachSubtype: 3); net.Connect("T_B", "J_SB", reachSubtype: 3); net.Connect("J_SB", "G_SB_DN", reachSubtype: 3); net.Connect("G_SB_DN", "SINK_SB", reachSubtype: 3);
        var basin = new BasinConfiguration { BasinId = "turnouts", ReachTopology = "graph" };
        var r = NetworkReachDeriver.Derive(basin, net, new HashSet<int> { 7000, 7900, 7110, 7120, 7200, 7210 }, new HashSet<int> { 7100 },
            new Dictionary<int, double> { [7000] = 1000, [7900] = 800 }, new[] { 7100, 7101 });

        var t = r.Basin.ComputedTurnouts.ToDictionary(x => x.NodeId);
        Assert.Equal(2, t.Count);
        Assert.Equal(("between", 7100, true, 7110, (int?)7100), (t["T_A"].Kind, t["T_A"].PlusStn, t["T_A"].PlusIsDiversion, t["T_A"].MinusStn, t["T_A"].ParentStn));
        Assert.Equal(("into", 7210, 7200, (int?)7100), (t["T_B"].Kind, t["T_B"].PlusStn, t["T_B"].MinusStn, t["T_B"].ParentStn));
    }
    [Fact]
    public void Derive_CanalGageWithDiversionsBeforeItRejoins_IsAChannelHead_ASpillGageIsACanalEnd()
    {
        // G1 -> R1 -> G2 -> R2 -> G3 (outlet). A channel leaves at R1: head gage C1, two recorded diversions, rejoins at R2 (Dry Bed).
        // A spill leaves at G2's reach: canal node S (gage) with one edge straight back to the river at R3 and one to a canal (Great Western).
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "SRC", Name = "Source", GageId = 0 });
        foreach (var (id, st, outlet) in new[] { ("G1", 8000, false), ("G2", 8100, false), ("G3", 8200, true) })
            net.AddNode(new StreamGageNode { NodeId = id, Name = id, GageId = st, IsOutlet = outlet });
        foreach (var id in new[] { "R1", "R2", "R3", "J_S" }) net.AddNode(new ConfluenceNode { NodeId = id, Name = id });
        net.AddNode(new StreamGageNode { NodeId = "C1", Name = "Channel head gage", GageId = 8010 });
        net.AddNode(new DiversionNode { NodeId = "D1", Name = "Channel canal 1", StationId = 8011 });
        net.AddNode(new DiversionNode { NodeId = "D2", Name = "Channel canal 2", StationId = 8012 });
        net.AddNode(new StreamGageNode { NodeId = "S", Name = "Spill gage", GageId = 8110 });
        net.AddNode(new DiversionNode { NodeId = "D3", Name = "Canal below spill", StationId = 8111 });
        net.AddNode(new StreamGageNode { NodeId = "SINK", Name = "Sink canal", GageId = 0 });
        net.Connect("SRC", "G1"); net.Connect("G1", "R1"); net.Connect("R1", "G2"); net.Connect("G2", "R2"); net.Connect("R2", "J_S"); net.Connect("J_S", "R3"); net.Connect("R3", "G3");
        net.Connect("R1", "C1", reachSubtype: 3); net.Connect("C1", "D1", reachSubtype: 3); net.Connect("D1", "D2", reachSubtype: 3); net.Connect("D2", "R2", reachSubtype: 3);
        net.Connect("J_S", "S", reachSubtype: 3); net.Connect("S", "R3", reachSubtype: 3); net.Connect("S", "D3", reachSubtype: 3); net.Connect("D3", "SINK", reachSubtype: 3);
        var basin = new BasinConfiguration { BasinId = "channels", ReachTopology = "graph" };
        var r = NetworkReachDeriver.Derive(basin, net, new HashSet<int> { 8000, 8100, 8200, 8010, 8110 }, new HashSet<int> { 8011, 8012, 8111 },
            new Dictionary<int, double> { [8000] = 1000, [8100] = 900, [8200] = 800 }, new[] { 8011, 8012, 8111 });

        var reaches = r.Basin.Reaches.ToDictionary(x => x.DownstreamGageStn);
        var ch = Assert.Single(r.Basin.ComputedCanalReturns);
        Assert.Equal(8010, ch.HeadGage);
        Assert.Equal(new[] { 8011, 8012 }, ch.DiversionStations.OrderBy(x => x));
        Assert.Equal(reaches[8100].ReachIndex, ch.FromReach);   // leaves the reach ending at G2
        Assert.Equal(reaches[8200].ReachIndex, ch.ToReach);     // rejoins below G2
        Assert.Contains(8110, reaches[8200].CanalInflowStns ?? new List<int>());   // the spill gage is a canal end (inflow), not a channel head
    }
}
