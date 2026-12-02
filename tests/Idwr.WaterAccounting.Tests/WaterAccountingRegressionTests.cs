using Idwr.WaterAccounting.Core;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class WaterAccountingRegressionTests
{
    [Fact]
    public void JulianToDate_ConvertsStandardAndLeapDatesAccurately()
    {
        Assert.Equal(new DateOnly(1998, 10, 1), LegacyFortranParser.JulianToDate(1998274));
        Assert.Equal(new DateOnly(1999, 10, 31), LegacyFortranParser.JulianToDate(1999304));
        Assert.Equal(new DateOnly(2000, 10, 31), LegacyFortranParser.JulianToDate(2000305));
    }

    [Fact]
    public void ParseRts_ReadsFixedWidthDecreesAndReservoirRights()
    {
        string sampleRts = string.Join("\n",
            "  18640601        22.790  13205640                                      1",
            "  19031214       809.748  13203000                                     70",
            "  19110113      4800.000  13194000         1         91  288152    51  76"
        );
        var rights = LegacyFortranParser.ParseRts(sampleRts);
        Assert.Equal(3, rights.Count);
        Assert.Equal(new DateOnly(1864, 6, 1), rights.First().PriorityDate);
        Assert.True(rights.Last().IsStorageRight);
    }

    [Fact]
    public void ChannelRouter_DelaysWaveByConfiguredLagDaysWhenEnabled()
    {
        var reaches = new[] { new ReachDefinition(1, "TestReach", 100, 200, new(), null, LagDays: 2) };
        var router = new ChannelRouter(reaches, useLags: true);
        Assert.Equal(100.0, router.RouteUpstreamInflow(1, 100.0));
        Assert.Equal(100.0, router.RouteUpstreamInflow(1, 200.0));
        Assert.Equal(100.0, router.RouteUpstreamInflow(1, 500.0));
        Assert.Equal(200.0, router.RouteUpstreamInflow(1, 500.0));
    }

    [Fact]
    public void ReturnFlowCalculator_RoutesLaggedFractionToTargetReach()
    {
        var rules = new[] { new ReturnFlowRule(SourceDiversionStn: 100, TargetReachIndex: 2, Fraction: 0.25, LagDays: 1) };
        var calc = new ReturnFlowCalculator(rules);
        var obsDay1 = new[]
        {
            new DailyReachObservation(new DateOnly(2000, 7, 1), 1, 0, 0, new() { { "STN_100", 400.0 } }, 0, 0, 0),
            new DailyReachObservation(new DateOnly(2000, 7, 1), 2, 0, 0, new(), 10.0, 0, 0)
        };
        var obsDay2 = new[]
        {
            new DailyReachObservation(new DateOnly(2000, 7, 2), 1, 0, 0, new() { { "STN_100", 200.0 } }, 0, 0, 0),
            new DailyReachObservation(new DateOnly(2000, 7, 2), 2, 0, 0, new(), 10.0, 0, 0)
        };

        var ret1 = calc.ComputeDailyReturnFlows(obsDay1);
        var ret2 = calc.ComputeDailyReturnFlows(obsDay2);
        Assert.Equal(10.0, ret1.GetValueOrDefault(2), 1);  // Day 1 lagged return = 0 + 10 gaged
        Assert.Equal(110.0, ret2.GetValueOrDefault(2), 1); // Day 2 receives 25% of Day 1's 400 AF (100 AF) + 10 gaged
    }

    [Fact]
    public void ReachGainCalculator_SeparatesPositiveGainFromCappedConveyanceLoss()
    {
        var reach = new ReachDefinition(1, "LosingReach", 100, 200, new(), null, LagDays: 0, MaxReconcilableLossAf: 50.0);
        var router = new ChannelRouter(new[] { reach }, useLags: false);
        var obs = new DailyReachObservation(new DateOnly(2000, 7, 1), 1, 1000.0, 800.0,
            new() { { "CANAL_A", 120.0 } }, 0.0, 0.0, 0.0);
        var res = ReachGainCalculator.ComputeDailyReachBalance(reach, obs, router);
        Assert.Equal(0.0, res.NaturalGainAf);
        Assert.Equal(50.0, res.ConveyanceLossAf);
    }

    [Fact]
    public void WaterRightAllocator_SatisfiesSeniorPriorityBeforeJunior()
    {
        var rights = new[]
        {
            new WaterRight("JUNIOR", "STN_200", new DateOnly(1920, 5, 1), 1, 50.0, double.PositiveInfinity, false, false, "01-01", "12-31"),
            new WaterRight("SENIOR", "STN_100", new DateOnly(1880, 5, 1), 1, 50.0, double.PositiveInfinity, false, false, "01-01", "12-31")
        };
        var obs = new[]
        {
            new DailyReachObservation(new DateOnly(2000, 7, 15), 1, 0, 0,
                new() { { "STN_100", 80.0 }, { "STN_200", 80.0 } }, 0, 0, 0)
        };
        var res = WaterRightAllocator.AllocateDailyNaturalFlow(rights, obs, new() { { 1, 100.0 } }, 1);
        Assert.Equal(80.0, res.AllocatedByStationAf.GetValueOrDefault(100), 1);
        Assert.Equal(20.0, res.AllocatedByStationAf.GetValueOrDefault(200), 1);
    }

    [Fact]
    public void StorageAllocator_DraftsJuniorTierBeforeSeniorTier()
    {
        var basin = new BasinConfiguration
        {
            Reaches = new() { new ReachDefinition(1, "R1", 1, 2, new(), null) },
            Spaceholders = new() { new SpaceholderDefinition(100, "TEST_CANAL", 1, new() { { 1, 500.0 }, { 3, 500.0 } }) }
        };
        var accounts = StorageAllocator.InitializeAccounts(basin, 1000.0);
        var stnMap = new Dictionary<int, List<string>> { { 100, new() { "TEST_CANAL__T1", "TEST_CANAL__T3" } } };
        var obs = new[] { new DailyReachObservation(new DateOnly(2000, 7, 15), 1, 0, 0, new() { { "STN_100", 300.0 } }, 0, -300.0, 0) };
        var nf = new NaturalFlowAllocationResult(new(), 0.0, 0.0);
        var lossHist = new Queue<Dictionary<int, double>>();
        lossHist.Enqueue(new() { { 1, 0.0 } });

        StorageAllocator.StepDailyStorage(basin, accounts, stnMap, obs, nf, new DateOnly(2000, 7, 15), 700.0, -300.0, lossHist, ReconciliationMode.ClosedLoop);
        Assert.Equal(500.0, accounts.First(a => a.Tier == 1).Balance, 1);
        Assert.Equal(200.0, accounts.First(a => a.Tier == 3).Balance, 1);
    }



    [Fact]
    public void OopReservoirPools_And_PolymorphicRentalLeases_EnforceFillDraftAndCloseoutRules()
    {
        var seniorPool = new ContractReservoirPool { FillOrderRank = 1, Tier = 1, PoolName = "Arrowrock", PriorityDate = "1911-01-13" };
        var midPool = new ContractReservoirPool { FillOrderRank = 2, Tier = 2, PoolName = "Anderson Ranch", PriorityDate = "1940-12-09" };
        var rentalPool = new RentalPoolStorageAccount { FillOrderRank = 4, Tier = 4, PoolName = "WD 01 Rental Pool" };

        seniorPool.SubAccounts.Add(new UserStorageSubAccount
        {
            SubAccountId = "LESSOR_A__T1", UserName = "LESSOR_A", StationId = 13010000, ReachIndex = 1,
            ContractSpace = 10000.0, Balance = 9000.0, ParentPool = seniorPool
        });
        midPool.SubAccounts.Add(new UserStorageSubAccount
        {
            SubAccountId = "LESSEE_B__T2", UserName = "LESSEE_B", StationId = 13060000, ReachIndex = 3,
            ContractSpace = 5000.0, Balance = 4000.0, ParentPool = midPool
        });

        var pools = new List<ReservoirStoragePool> { seniorPool, midPool, rentalPool };

        // 1. Test IrrigationLease (forfeits unused on Oct 31) and PrivateBilateralLease (reverts unused to lessor)
        var irrLease = new IrrigationLease("L01", new DateOnly(2025, 6, 1), new DateOnly(2025, 10, 31), "LESSOR_A", 1, "LESSEE_B_IRR", 13060000, 3, 2000.0);
        var pvtLease = new PrivateBilateralLease("L02", new DateOnly(2025, 6, 1), new DateOnly(2025, 10, 31), "LESSOR_A", 1, "LESSEE_B_PVT", 13060000, 3, 1000.0);

        var mgr = new RentalPoolManager(new RentalLease[] { irrLease, pvtLease });
        mgr.ApplyDailyLeases(new DateOnly(2025, 6, 1), pools);

        Assert.Equal(6000.0, seniorPool.TotalBalance, 1);
        Assert.Equal(3000.0, rentalPool.TotalBalance, 1);

        // 2. Draft 1,500 AF from Rental Pool first before touching permanent Tier 2 storage
        double drafted = rentalPool.DraftForStation(13060000, 1500.0);
        Assert.Equal(1500.0, drafted, 1);
        Assert.Equal(1500.0, rentalPool.TotalBalance, 1);
        Assert.Equal(4000.0, midPool.TotalBalance, 1);

        // 3. Close leases on Oct 31: IrrigationLease remaining 1,000 AF forfeits; PrivateBilateralLease remaining 500 AF reverts to LESSOR_A__T1
        double forfeited = mgr.CloseExpiredLeases(new DateOnly(2025, 10, 31), pools);
        Assert.Equal(1000.0, forfeited, 1);
        Assert.Equal(6500.0, seniorPool.TotalBalance, 1);
        Assert.Equal(0.0, rentalPool.TotalBalance, 1);
    }

    [Fact]
    public void AdjudicatedWaterRight_PolymorphicHierarchy_ExpandsAndPreservesLegalRules()
    {
        var rights = new AdjudicatedWaterRight[]
        {
            new SlidingScaleDecreeRight("R01", "STN_13203000", new DateOnly(1903, 12, 14), 6, 1000.0),
            new NaturalFlowDiversionRight("R02", "STN_13205640", new DateOnly(1930, 5, 1), 8, 50.0),
            new ReservoirStorageFillRight("R03", "RES_RIGHT_1", new DateOnly(1911, 1, 13), 6, 4800.0, 275000.0),
            new InstreamFlowRight("R04", "IDFG_MIN_FLOW", new DateOnly(1985, 4, 1), 6, 250.0)
        };

        var expandedOn = rights.SelectMany(r => r.ExpandEffectiveTranches(SlidingScaleConfig.BoiseDefault(true))).ToList();
        Assert.Equal(6, expandedOn.Count); // 3 sliding-scale tranches + 3 single-tranche rights
        var tranches = expandedOn.Where(r => r.RightId.StartsWith("R01")).OrderByDescending(r => r.MaxRateCfs).ToList(); Assert.Equal(600.0, tranches[0].MaxRateCfs, 2);
        Assert.Equal(250.0, tranches[1].MaxRateCfs, 2);
        Assert.Equal(150.0, tranches[2].MaxRateCfs, 2);
        Assert.True(expandedOn.First(r => r.RightId == "R03").IsStorageRight);
        Assert.Equal("R04", expandedOn.First(r => r.RightId == "R04").RightId);

        var expandedOff = rights.SelectMany(r => r.ExpandEffectiveTranches(SlidingScaleConfig.BoiseDefault(false))).ToList();
        Assert.Equal(4, expandedOff.Count);
        Assert.Equal(1000.0, expandedOff.First(r => r.RightId == "R01").MaxRateCfs, 2);
    }

    [Fact]
    public void RiverNetwork_RoutesBranchedConfluence_AndTracesDownstreamCallPaths()
    {
        var net = new RiverNetwork();
        var hwMain = new HeadwaterInflowNode { NodeId = "HW_MAIN", Name = "Mainstem Heise", ReachIndex = 1, GageId = 13037500 };
        var hwHenrys = new HeadwaterInflowNode { NodeId = "HW_HENRYS", Name = "Henrys Fork Rexburg", ReachIndex = 2, GageId = 13056500 };
        var divHenrys = new DiversionNode { NodeId = "DIV_HENRYS", Name = "Egin Canal", ReachIndex = 2, StationId = 13055000 };
        var confluence = new ConfluenceNode { NodeId = "CONF_MENAN", Name = "Menan Confluence", ReachIndex = 3 };
        var outlet = new StreamGageNode { NodeId = "GAGE_MILNER", Name = "Milner Outlet", ReachIndex = 4, GageId = 13088000, IsOutlet = true };

        net.AddNode(hwMain);
        net.AddNode(hwHenrys);
        net.AddNode(divHenrys);
        net.AddNode(confluence);
        net.AddNode(outlet);

        net.Connect("HW_MAIN", "CONF_MENAN", lagDays: 0);
        net.Connect("HW_HENRYS", "DIV_HENRYS", lagDays: 0);
        net.Connect("DIV_HENRYS", "CONF_MENAN", lagDays: 0);
        net.Connect("CONF_MENAN", "GAGE_MILNER", lagDays: 0);

        // Verify topological order puts both headwaters and Henrys diversion ahead of the confluence
        var topo = net.GetTopologicalOrder().Select(n => n.NodeId).ToList();
        Assert.True(topo.IndexOf("DIV_HENRYS") < topo.IndexOf("CONF_MENAN"));
        Assert.True(topo.IndexOf("HW_MAIN") < topo.IndexOf("CONF_MENAN"));

        // Verify downstream call path from Henrys Fork diversion skips parallel Mainstem headwater
        var henrysPath = net.GetDownstreamPathToOutlet("DIV_HENRYS").Select(n => n.NodeId).ToList();
        Assert.Equal(new[] { "DIV_HENRYS", "CONF_MENAN", "GAGE_MILNER" }, henrysPath);

        // Evaluate daily flows across the branched DAG
        hwMain.EvaluateDailyStep(5000.0);
        hwHenrys.EvaluateDailyStep(2000.0);
        divHenrys.EvaluateDailyStep(0.0, measuredDiversionAf: 400.0);
        double combined = confluence.EvaluateDailyStep();
        Assert.Equal(6600.0, combined, 1);
    }

    [Fact]
    public void RiverNetwork_BuildsFromBoiseBasinConfiguration()
    {
        string boiseJson = Path.Combine("basins", "boise_wd63", "basin.json");
        if (!File.Exists(boiseJson)) return;
        var cfg = BasinConfiguration.LoadFromFile(boiseJson);
        var net = RiverNetwork.FromBasinConfiguration(cfg);

        Assert.True(net.Nodes.Count > 20);
        Assert.Contains(net.Nodes.OfType<StreamGageNode>(), g => g.IsOutlet);
        Assert.Contains(net.Nodes.OfType<ReservoirNode>(), r => r.ReservoirTier == 1);
    }
}
