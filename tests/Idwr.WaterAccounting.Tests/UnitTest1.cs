using Idwr.WaterAccounting.Core;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class WaterAccountingSuiteTests
{
    [Fact]
    public void RecursiveBranchRouting_ConservesMassAcrossNestedBranches()
    {
        // Build trunk HW -> BIF1 -> BIF2 -> OUTLET, with Branch1 off BIF1 and SubBranch1A off Branch1
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "HW", Name = "Headwater", ReachIndex = 1, GageId = 100 });
        net.AddNode(new ConfluenceNode { NodeId = "BIF1", Name = "Main Bifurcation", ReachIndex = 1 });
        net.AddNode(new DiversionNode { NodeId = "DIV_MAIN", Name = "Junior Mainstem", ReachIndex = 2, StationId = 201 });
        net.AddNode(new StreamGageNode { NodeId = "OUTLET", Name = "Basin Outlet", ReachIndex = 2, GageId = 200, IsOutlet = true });

        // Branch 1 & nested Sub-Branch 1A
        net.AddNode(new DiversionNode { NodeId = "DIV_BR1", Name = "Branch 1 Senior", ReachIndex = 3, StationId = 301 });
        net.AddNode(new DiversionNode { NodeId = "DIV_SUB1A", Name = "SubBranch 1A Senior", ReachIndex = 4, StationId = 401 });

        net.Connect("HW", "BIF1");
        net.Connect("BIF1", "DIV_MAIN");
        net.Connect("DIV_MAIN", "OUTLET");
        net.Connect("BIF1", "DIV_BR1");
        net.Connect("DIV_BR1", "DIV_SUB1A");

        var gains = new Dictionary<int, double> { [1] = 100.0, [2] = 0.0, [3] = 0.0, [4] = 0.0 };
        var obs = new List<DailyReachObservation>
        {
            new(new DateOnly(2003, 7, 15), 2, 0, 0, new Dictionary<string, double> { ["STN_201"] = 60.0 }, 0, 0, 0),
            new(new DateOnly(2003, 7, 15), 3, 0, 0, new Dictionary<string, double> { ["STN_301"] = 30.0 }, 0, 0, 0),
            new(new DateOnly(2003, 7, 15), 4, 0, 0, new Dictionary<string, double> { ["STN_401"] = 25.0 }, 0, 0, 0),
        };

        var rights = new List<WaterRight>
        {
            new("WR_SUB1A", "STN_401", new DateOnly(1890, 5, 1), 4, 50.0, 0.0, false, false, "01/01", "12/31"), // Senior nested sub-branch
            new("WR_BR1",   "STN_301", new DateOnly(1900, 5, 1), 3, 50.0, 0.0, false, false, "01/01", "12/31"), // Senior branch
            new("WR_MAIN",  "STN_201", new DateOnly(1920, 5, 1), 2, 50.0, 0.0, false, false, "01/01", "12/31"), // Junior mainstem
        };

        var res = WaterRightAllocator.AllocateDailyNaturalFlow(rights, obs, gains, 4, net);

        Assert.Equal(25.0, res.AllocatedByStationAf[401], 2);
        Assert.Equal(30.0, res.AllocatedByStationAf[301], 2);
        Assert.Equal(45.0, res.AllocatedByStationAf[201], 2); // Remaining 100 - 25 - 30 = 45 AF
        Assert.Equal(55.0, res.BranchNaturalFlowRoutedAf!["BIF1->DIV_BR1"], 2); // 25 + 30 routed into Branch 1
        Assert.Equal(25.0, res.BranchNaturalFlowRoutedAf!["DIV_BR1->DIV_SUB1A"], 2); // 25 routed into SubBranch 1A
        Assert.Equal(0.0, res.PassThroughAtOutletAf, 2);
    }

    [Fact]
    public void LegacyFortranParser_ParsesConcatenatedReservoirContentsAndElevation()
    {
        string hst = """
            13010500F1997274   1200.0
            13010500R1997274 6646006761.67
            13032450R1997274 12500005615.40
            """;
        var basin = new BasinConfiguration
        {
            BasinId = "snake_test",
            BasinName = "Snake Test",
            Reaches = new List<ReachDefinition> { new(1, "Reach 1", 13010500, 13010500, new List<int>(), null) },
            Reservoirs = new List<ReservoirDefinition>
            {
                new(13010500, "Jackson Lake", 1, 1, 847000),
                new(13032450, "Palisades", 2, 1, 1400000)
            }
        };

        var (_, physByDate, _) = LegacyFortranParser.ParseHst(hst, 1998, basin);
        Assert.Equal(1914600.0, physByDate[new DateOnly(1997, 10, 1)], 1);
    }

    [Fact]
    public void RentalPoolManager_ActivatesTransfersAndReturnsPrivateBilateralRemainder()
    {
        var pool = new ContractReservoirPool { Tier = 1, FillOrderRank = 1, PoolName = "Tier 1" };
        var lessor = new UserStorageSubAccount
        {
            SubAccountId = "LESSOR__T1", UserName = "LESSOR", StationId = 10,
            ReachIndex = 1, ContractSpace = 10000, Balance = 5000, ParentPool = pool
        };
        pool.SubAccounts.Add(lessor);
        var pools = new List<ReservoirStoragePool> { pool };

        var lease = new PrivateBilateralLease(
            "L1", new DateOnly(2003, 6, 1), new DateOnly(2003, 9, 30),
            "LESSOR", 1, "LESSEE", 20, 2, 1000.0);

        var mgr = new RentalPoolManager(new[] { lease });
        mgr.ApplyDailyLeases(new DateOnly(2003, 6, 1), pools);
        Assert.Equal(4000.0, lessor.Balance, 1);

        var rentalSub = pools.OfType<RentalPoolStorageAccount>().Single().SubAccounts.Single();
        rentalSub.Balance = 350.0; // Lessee used 650 AF, 350 AF unused

        mgr.CloseExpiredLeases(new DateOnly(2003, 9, 30), pools);
        Assert.Equal(4350.0, lessor.Balance, 1);
    }

    [Fact]
    public void UnmeasuredDiversions_SupportFullDecreedRateAndIndexStationModes()
    {
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "HW", Name = "Headwater", ReachIndex = 1, GageId = 100 });
        net.AddNode(new DiversionNode { NodeId = "DIV_IDX", Name = "Measured Index Canal", ReachIndex = 1, StationId = 101 });
        net.AddNode(new DiversionNode { NodeId = "DIV_DEC", Name = "Unmeasured Decreed Lateral", ReachIndex = 1, StationId = 102, UnmeasuredMode = UnmeasuredDemandMode.FullDecreedRate });
        net.AddNode(new DiversionNode { NodeId = "DIV_PRP", Name = "Unmeasured Proportional Lateral", ReachIndex = 1, StationId = 103, UnmeasuredMode = UnmeasuredDemandMode.ProportionalToIndexStation, IndexStationId = 101, IndexMultiplier = 0.25 });
        net.AddNode(new StreamGageNode { NodeId = "OUT", Name = "Outlet", ReachIndex = 1, GageId = 200, IsOutlet = true });

        net.Connect("HW", "DIV_IDX");
        net.Connect("DIV_IDX", "DIV_DEC");
        net.Connect("DIV_DEC", "DIV_PRP");
        net.Connect("DIV_PRP", "OUT");

        var gains = new Dictionary<int, double> { [1] = 500.0 };
        // Only STN_101 (40 AF) is measured in .HST; STN_102 and STN_103 have no .HST records
        var obs = new List<DailyReachObservation>
        {
            new(new DateOnly(2003, 7, 15), 1, 0, 0, new Dictionary<string, double> { ["STN_101"] = 40.0 }, 0, 0, 0)
        };

        var rights = new List<WaterRight>
        {
            new("WR_101", "STN_101", new DateOnly(1900, 5, 1), 1, 50.0, 0.0, false, false, "01/01", "12/31"),
            new("WR_102", "STN_102", new DateOnly(1905, 5, 1), 1, 10.0, 0.0, false, false, "01/01", "12/31"), // 10 cfs * 1.98347 = 19.83 AF
            new("WR_103", "STN_103", new DateOnly(1910, 5, 1), 1, 20.0, 0.0, false, false, "01/01", "12/31"), // 25% of 40 AF = 10.0 AF
        };

        var res = WaterRightAllocator.AllocateDailyNaturalFlow(rights, obs, gains, 1, net);

        Assert.Equal(40.0, res.AllocatedByStationAf[101], 2);
        Assert.Equal(10.0 * LegacyFortranParser.CfsToAf, res.AllocatedByStationAf[102], 2);
        Assert.Equal(10.0, res.AllocatedByStationAf[103], 2);
    }

    [Fact]
    public void RiverNetwork_GisCsvRoundTrip_PreservesUnmeasuredNodeSettings()
    {
        var net = new RiverNetwork();
        net.AddNode(new HeadwaterInflowNode { NodeId = "HW", Name = "Headwater", ReachIndex = 1, GageId = 100 });
        net.AddNode(new DiversionNode { NodeId = "DIV_P", Name = "Proportional Div", ReachIndex = 1, StationId = 103, UnmeasuredMode = UnmeasuredDemandMode.ProportionalToIndexStation, IndexStationId = 101, IndexMultiplier = 0.35 });
        net.Connect("HW", "DIV_P");

        string tmpDir = Path.Combine(Path.GetTempPath(), "idwr_csv_rt_" + Guid.NewGuid().ToString("N"));
        try
        {
            net.ExportToGisCsvs(tmpDir, "test_basin");
            var loaded = RiverNetwork.LoadFromGisCsvs(tmpDir, "test_basin")!;

            var div = Assert.IsType<DiversionNode>(loaded.GetNode("DIV_P"));
            Assert.Equal(UnmeasuredDemandMode.ProportionalToIndexStation, div.UnmeasuredMode);
            Assert.Equal(101, div.IndexStationId);
            Assert.Equal(0.35, div.IndexMultiplier, 4);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void ReturnFlowPathEdge_OverridesAndFeedsReturnFlowCalculator()
    {
        var net = new RiverNetwork();
        net.AddNode(new DiversionNode { NodeId = "DIV_101", Name = "Canal 101", ReachIndex = 1, StationId = 101 });
        net.AddNode(new ReturnFlowInflowNode { NodeId = "RET_R4", Name = "Drain Reach 4", ReachIndex = 4 });
        net.Connect("DIV_101", "RET_R4", lagDays: 1, efficiency: 1.0, isReturnFlowPath: true, returnFraction: 0.45);

        var basin = new BasinConfiguration
        {
            BasinId = "test_rf",
            BasinName = "Test Return Flow",
            ReturnFlowRules = new List<ReturnFlowRule> { new(101, 4, 0.20, 0) }
        };

        var rules = UnifiedAccountingEngine.BuildEffectiveReturnFlowRules(basin, net);
        var rule = Assert.Single(rules);
        Assert.Equal(0.45, rule.Fraction, 4);
        Assert.Equal(1, rule.LagDays);

        var calc = new ReturnFlowCalculator(rules);
        var obsDay1 = new[] { new DailyReachObservation(new DateOnly(2003, 7, 10), 1, 0, 0, new Dictionary<string, double> { ["STN_101"] = 200.0 }, 0, 0, 0) };
        var obsDay2 = new[] { new DailyReachObservation(new DateOnly(2003, 7, 11), 4, 0, 0, new Dictionary<string, double>(), 0, 0, 0) };

        _ = calc.ComputeDailyReturnFlows(obsDay1);
        var retDay2 = calc.ComputeDailyReturnFlows(obsDay2);
        Assert.Equal(90.0, retDay2[4], 2); // 200 AF on Day 1 * 0.45 lagged 1 day = 90 AF on Day 2
    }

    [Fact]
    public void ReturnFlowInflowNode_GeneratesReturnRuleWithoutReturnPathEdge()
    {
        var net = new RiverNetwork();
        net.AddNode(new ReturnFlowInflowNode { NodeId = "RET_R5", Name = "Mason Creek Inflow", ReachIndex = 5, SourceStationId = 101, ReturnFraction = 0.40, ReturnLagDays = 2 });

        var basin = new BasinConfiguration { BasinId = "test_node_rf", BasinName = "Test Node RF" };
        var rules = UnifiedAccountingEngine.BuildEffectiveReturnFlowRules(basin, net);

        var rule = Assert.Single(rules);
        Assert.Equal(101, rule.SourceDiversionStn);
        Assert.Equal(5, rule.TargetReachIndex);
        Assert.Equal(0.40, rule.Fraction, 4);
        Assert.Equal(2, rule.LagDays);
    }

    [Fact]
    public void ClimateEvaporationCalculator_ComputesNetEvapFromPanAndTemperature()
    {
        // Case 1: Pan evaporation = 0.50 in, panCoeff = 0.70 -> 0.35 in gross; Precip = 0.11 in -> 0.24 in (0.02 ft) net * 10,000 ac = 200 AF
        var panObs = new DailyClimateObservation(new DateOnly(2003, 7, 15), 13190000, null, null, 0.11, 0.50, 10000.0);
        double netPanAf = ClimateEvaporationCalculator.ComputeDailyNetEvapAf(panObs, 300000.0, 413000.0);
        Assert.Equal(200.0, netPanAf, 2);

        // Case 2: Hargreaves temperature-only ET0 (Tmax = 95F, Tmin = 59F, Precip = 0.0 in, 10,000 ac) -> positive net evap AF
        var tempObs = new DailyClimateObservation(new DateOnly(2003, 7, 15), 13190000, 95.0, 59.0, 0.0, null, 10000.0);
        double netTempAf = ClimateEvaporationCalculator.ComputeDailyNetEvapAf(tempObs, 300000.0, 413000.0);
        Assert.InRange(netTempAf, 500.0, 650.0);
    }

    [Fact]
    public void ClimateEvaporationCalculator_InterpolatesPiecewiseAreaCapacityCurve()
    {
        var curve = new List<AreaCapacityPoint>
        {
            new(0.0, 0.0),
            new(100000.0, 2000.0),
            new(400000.0, 5000.0)
        };

        // Midpoint between 100,000 AF (2,000 ac) and 400,000 AF (5,000 ac) at 250,000 AF -> exactly 3,500 ac
        double interpAcres = ClimateEvaporationCalculator.InterpolateSurfaceAreaAcres(250000.0, 400000.0, curve);
        Assert.Equal(3500.0, interpAcres, 2);

        // With 0.50 in pan evap * 0.70 = 0.35 in gross, 0.11 in precip -> 0.24 in (0.02 ft) net * 3,500 ac = 70.0 AF
        var obs = new DailyClimateObservation(new DateOnly(2003, 7, 15), 13190000, null, null, 0.11, 0.50, null);
        double netAf = ClimateEvaporationCalculator.ComputeDailyNetEvapAf(obs, 250000.0, 400000.0, curve);
        Assert.Equal(70.0, netAf, 2);
    }
}
