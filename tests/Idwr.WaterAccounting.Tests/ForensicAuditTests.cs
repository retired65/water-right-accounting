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
}
