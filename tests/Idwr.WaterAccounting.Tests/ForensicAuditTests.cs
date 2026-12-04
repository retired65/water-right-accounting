using Idwr.WaterAccounting.Core;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class ForensicAuditTests
{
    [Fact]
    public void AuditBasin_DetectsNegativeStartingCarryover_AndInterAnnualJump()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "idwr_forensic_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            string y2004 = Path.Combine(tmpDir, "2004");
            string y2005 = Path.Combine(tmpDir, "2005");
            Directory.CreateDirectory(y2004);
            Directory.CreateDirectory(y2005);

            // WY 2004 STORPT Table 5 ends at 12,500.0 AF for station 13203000
            File.WriteAllText(Path.Combine(y2004, "boia04.storpt"),
                "OCTOBER 31 STORAGE\n 13203000 NEW YORK               15000.0     2500.0    12500.0\n");

            // WY 2005 STOCRY starts with -450.0 AF on Tier 1 for station 13203000 (jump from +12,500 to -450)
            File.WriteAllText(Path.Combine(y2005, "boia05.stocry"),
                " 13203000 NEW YORK                -450.0        0.0        0.0        0.0        0.0\n");

            var basin = new BasinConfiguration { BasinId = "boise_wd63", BasinName = "Boise Test" };
            var anomalies = ForensicAuditEngine.AuditBasin(basin, tmpDir, 2004, 2005, 1.0);

            Assert.Contains(anomalies, a => a.CheckType == "NEGATIVE_STARTING_CARRYOVER" && a.StationId == 13203000 && Math.Abs(a.ActualAf - (-450.0)) < 0.01);
            Assert.Contains(anomalies, a => a.CheckType == "CARRYOVER_DISCONTINUITY" && a.StationId == 13203000 && Math.Abs(a.DeltaAf - (-12950.0)) < 0.01);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void ParseHst_CarriesForwardPreviousStorage_WhenDailyRRecordDropsOut()
    {
        // Day 2005-10-30 has R-record = 100,000 AF; Day 2005-10-31 omits R-record for station 13190000
        string hst = string.Join("\n", new[]
        {
            "13185000F2005303   500.0",
            "13190000R2005303  100000.0",
            "13185000F2005304   500.0"
        });

        var (_, phys, _) = LegacyFortranParser.ParseHst(hst, 2005);
        Assert.Equal(100000.0, phys[new DateOnly(2005, 10, 30)], 1);
        Assert.Equal(100000.0, phys[new DateOnly(2005, 10, 31)], 1);
    }

    [Fact]
    public void GeneratedAdjustmentJsonFiles_DeserializeCleanly()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string[] candidates =
        {
            Path.Combine(repoRoot, "basins", "boise_wd63", "boise_wd63_2005_adjustments.json"),
            Path.Combine(repoRoot, "basins", "boise_wd63", "boise_wd63_all_years_adjustments.json"),
            Path.Combine(repoRoot, "basins", "payette_wd65", "payette_wd65_2005_adjustments.json"),
            Path.Combine(repoRoot, "basins", "payette_wd65", "payette_wd65_all_years_adjustments.json"),
            Path.Combine(repoRoot, "basins", "snake_wd01", "snake_wd01_2005_adjustments.json"),
            Path.Combine(repoRoot, "basins", "snake_wd01", "snake_wd01_all_years_adjustments.json")
        };

        foreach (string path in candidates.Where(File.Exists))
        {
            var txns = WatermasterLedgerEngine.LoadTransactions(path);
            Assert.NotEmpty(txns);
            Assert.All(txns, t => Assert.True(t.VolumeAf > 0));
        }
    }

    [Fact]
    public void ParseHst_SeedsDay1ReservoirFromFirstActiveRRecord_WhenWinterOmitted()
    {
        string hst = string.Join("\n", new[]
        {
            "10046500F2007001   150.0",
            "10046500F2007060   200.0",
            "10055500R2007060  582664.0"
        });

        var bearBasin = new BasinConfiguration { BasinId = "bear_wd11", BasinName = "Bear", Reaches = new List<ReachDefinition> { new(1, "R1", 10046500, 10055500, new(), 10055500) }, Reservoirs = new List<ReservoirDefinition> { new(10055500, "BearLake", 1, 1, 1421000) } }; var (_, phys, _) = LegacyFortranParser.ParseHst(hst, 2007, bearBasin);
        Assert.Equal(582664.0, phys[new DateOnly(2007, 1, 1)], 1);
        Assert.Equal(582664.0, phys[new DateOnly(2007, 3, 1)], 1);
    }

    [Fact]
    public void ExtractCarryoverMap_CapturesPositiveUserBalancesForContinuousChaining()
    {
        var summary = new YearlyRunSummary(
            2005, 365, new DateOnly(2004, 11, 1), new DateOnly(2005, 10, 31),
            new DateOnly(2005, 6, 12), 810342.0, 500000.0, 120000.0, 295824.0,
            new Dictionary<string, double>
            {
                ["USER_13203000__T1"] = 116798.9,
                ["USER_13203760__T2"] = 0.0,
                ["UNCONTRACTED_SYSTEM__T99"] = 15000.0
            },
            new List<DailyLedgerEntry>()
        );

        var map = UnifiedAccountingEngine.ExtractCarryoverMap(summary);
        Assert.Single(map);
        Assert.Equal(116798.9, map[(13203000, 1)], 1);
    }

    [Fact]
    public void StorageReportMode_AllocatesProRataWithCapAndLateFillHoldback()
    {
        var basin = new BasinConfiguration { BasinId = "test", BasinName = "Test", Reservoirs = new List<ReservoirDefinition> { new(1, "Res", 1, 1, 200.0) }, Spaceholders = new List<SpaceholderDefinition> { new(101, "USER_101", 1, new Dictionary<int, double> { [1] = 100.0 }), new(102, "USER_102", 1, new Dictionary<int, double> { [1] = 100.0 }) } };
        var accounts = StorageAllocator.InitializeAccounts(basin, 100.0, new Dictionary<(int, int), double> { [(101, 1)] = 90.0, [(102, 1)] = 10.0 });
        var nf = new NaturalFlowAllocationResult(new(), 0.0, 0.0);
        StorageAllocator.StepDailyStorage(basin, accounts, new(), Array.Empty<DailyReachObservation>(), nf, new DateOnly(2005, 6, 15), 140.0, 40.0, new(), ReconciliationMode.StorageReport);
        Assert.Equal(100.0, accounts.First(a => a.Name == "USER_101__T1").Balance, 1);
        Assert.Equal(40.0, accounts.First(a => a.Name == "USER_102__T1").Balance, 1);
        StorageAllocator.StepDailyStorage(basin, accounts, new(), Array.Empty<DailyReachObservation>(), nf, new DateOnly(2005, 10, 1), 160.0, 20.0, new(), ReconciliationMode.StorageReport);
        Assert.Equal(20.0, accounts.First(a => a.Name == "LATE_SEASON_FILL__T98").Balance, 1);
        StorageAllocator.StepDailyStorage(basin, accounts, new(), Array.Empty<DailyReachObservation>(), nf, new DateOnly(2005, 12, 1), 160.0, 0.0, new(), ReconciliationMode.StorageReport);
        Assert.Equal(0.0, accounts.First(a => a.Name == "LATE_SEASON_FILL__T98").Balance, 1);
        Assert.Equal(60.0, accounts.First(a => a.Name == "USER_102__T1").Balance, 1);
    }

    [Fact]
    public void WaterRightChangeEngine_AppliesAddModifyTransferRemoveOnAnyDate()
    {
        var rights = new List<WaterRight>
        {
            new("WR_100", "CanalA", new DateOnly(1890, 5, 1), 2, 50.0, double.PositiveInfinity, false, false, "01-01", "12-31")
        };
        var events = new List<WaterRightChangeEvent>
        {
            new("E1", new DateOnly(2005, 6, 15), WaterRightChangeType.AddRight, "WR_200", OwnerName: "CanalB", PriorityDate: new DateOnly(1920, 4, 1), ReachIndex: 3, RateCfs: 25.0),
            new("E2", new DateOnly(2005, 7, 10), WaterRightChangeType.TransferRight, "WR_100", TargetRightId: "WR_100_DST", OwnerName: "CanalC", ReachIndex: 5, RateCfs: 20.0),
            new("E3", new DateOnly(2005, 8, 1), WaterRightChangeType.ModifyRight, "WR_200", RateCfs: 15.0),
            new("E4", new DateOnly(2005, 10, 31), WaterRightChangeType.RemoveRight, "WR_200")
        };

        WaterRightChangeEngine.ApplyEventsForDate(rights, events, new DateOnly(2005, 6, 15));
        Assert.Equal(2, rights.Count);

        WaterRightChangeEngine.ApplyEventsForDate(rights, events, new DateOnly(2005, 7, 10));
        Assert.Equal(30.0, rights.First(r => r.RightId == "WR_100").MaxRateCfs, 1);
        Assert.Equal(20.0, rights.First(r => r.RightId == "WR_100_DST").MaxRateCfs, 1);

        WaterRightChangeEngine.ApplyEventsForDate(rights, events, new DateOnly(2005, 8, 1));
        Assert.Equal(15.0, rights.First(r => r.RightId == "WR_200").MaxRateCfs, 1);

        WaterRightChangeEngine.ApplyEventsForDate(rights, events, new DateOnly(2005, 10, 31));
        Assert.DoesNotContain(rights, r => r.RightId == "WR_200");
    }
}
