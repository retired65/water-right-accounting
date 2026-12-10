using Idwr.WaterAccounting.Core;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class CombinedGroupAndRtsTests
{
    [Fact]
    public void ParseRts_Extracts_Svl_Kbg_Ken_Instream_And_Iv()
    {
        // FORMAT(I6,I2,I2,5X,F10.3,I10,2I5,F6.0,2I5)
        string line1 = "  19100401         10.000  13037505    2    0  1500  105  288";
        string line2 = "  19850101         50.000  13037999    0   -1     0  305   90";
        var rights = LegacyFortranParser.ParseRts(line1 + "\n" + line2);

        Assert.Equal(2, rights.Count);
        Assert.Equal(2, rights[0].SpecialRuleCode);
        Assert.Equal(1500.0, rights[0].SeasonalVolumeLimitAf);
        Assert.Equal(105, rights[0].SeasonStartDoy);
        Assert.Equal(288, rights[0].SeasonEndDoy);
        Assert.True(rights[0].IsActiveOnDate(new DateOnly(2024, 5, 1)));
        Assert.False(rights[0].IsActiveOnDate(new DateOnly(2024, 2, 1)));

        Assert.True(rights[1].IsInstreamFlowRight);
        Assert.True(rights[1].IsActiveOnDate(new DateOnly(2024, 12, 15)));
        Assert.True(rights[1].IsActiveOnDate(new DateOnly(2024, 2, 15)));
        Assert.False(rights[1].IsActiveOnDate(new DateOnly(2024, 6, 15)));
    }

    [Fact]
    public void CombinedGroup_Pools_PrimaryRight_And_Storage_Across_Members()
    {
        var basin = new BasinConfiguration
        {
            BasinId = "test_snake",
            Reaches = new() { new ReachDefinition(1, "Reach 1", 100, 200, new(), null) },
            StationToReach = new() { { 13037505, 1 }, { 13037975, 1 } },
            Spaceholders = new() { new SpaceholderDefinition(13037505, "ANDERSON", 1, new() { { 1, 1000.0 } }) }
        };
        basin.ApplyCombinedGroups(new[]
        {
            new CombinedGroupMember(1, "A", "1A", 13037505, 1, "ANDERSON", true, 1),
            new CombinedGroupMember(1, "B", "1B", 13037975, 1, "EAGLE ROCK", true, 0)
        });

        var rights = new[] { new WaterRight("R1", "STN_13037505", new DateOnly(1900, 1, 1), 1, 20.0, double.PositiveInfinity, false, false, "01-01", "12-31", SeasonalVolumeLimitAf: 25.0) };
        var obs = new[] { new DailyReachObservation(new DateOnly(2024, 6, 1), 1, 100.0, 70.0, new() { { "STN_13037505", 10.0 }, { "STN_13037975", 20.0 } }, 0.0, 0.0, 0.0) };
        var cum = new Dictionary<string, double>();

        var nf = WaterRightAllocator.AllocateDailyNaturalFlow(rights, obs, new() { { 1, 100.0 } }, 1, null, new DateOnly(2024, 6, 1), cum, basin);
        Assert.Equal(10.0, nf.AllocatedByStationAf[13037505], 3);
        Assert.Equal(15.0, nf.AllocatedByStationAf[13037975], 3); // capped by SVL = 25 AF total (10 + 15)

        var accts = StorageAllocator.InitializeAccounts(basin, 1000.0);
        var stnToSub = new Dictionary<int, List<string>> { { 13037505, new() { "ANDERSON__T1" } } };
        StorageAllocator.StepDailyStorage(basin, accts, stnToSub, obs, nf, new DateOnly(2024, 6, 1), 995.0, -5.0, new(), ReconciliationMode.StaticShrinkage);
        Assert.Equal(995.0, accts.Single().Balance, 2); // 5 AF storage draw from 1B rolled into 1A
    }

    [Fact]
    public void SecondaryMember_DirectRight_StaysOnSecondaryStation_WhileStorageRollsToPrimary()
    {
        var basin = new BasinConfiguration
        {
            BasinId = "test_snake_secondary_direct",
            Reaches = new() { new ReachDefinition(1, "Reach 1", 100, 200, new(), null) },
            StationToReach = new() { { 13047475, 1 }, { 13047616, 1 } },
            Spaceholders = new() { new SpaceholderDefinition(13047475, "DEWEY", 1, new() { { 1, 1000.0 } }) }
        };
        basin.ApplyCombinedGroups(new[]
        {
            new CombinedGroupMember(9, "A", "9A", 13047475, 1, "DEWEY", true, 3),
            new CombinedGroupMember(9, "H", "9H", 13047616, 1, "R STURM #1", true, 1)
        });

        var rights = new[] { new WaterRight("R_9H", "STN_13047616", new DateOnly(1978, 12, 18), 1, 8.0 * (1.0 / LegacyFortranParser.CfsToAf), double.PositiveInfinity, false, false, "01-01", "12-31") };
        var obs = new[] { new DailyReachObservation(new DateOnly(2014, 7, 1), 1, 100.0, 75.0, new() { { "STN_13047475", 15.0 }, { "STN_13047616", 10.0 } }, 0.0, 0.0, 0.0) };

        var nf = WaterRightAllocator.AllocateDailyNaturalFlow(rights, obs, new() { { 1, 100.0 } }, 1, null, new DateOnly(2014, 7, 1), null, basin);
        Assert.False(nf.AllocatedByStationAf.ContainsKey(13047475));
        Assert.Equal(8.0, nf.AllocatedByStationAf[13047616], 3);

        var accts = StorageAllocator.InitializeAccounts(basin, 1000.0);
        var stnToSub = new Dictionary<int, List<string>> { { 13047475, new() { "DEWEY__T1" } } };
        StorageAllocator.StepDailyStorage(basin, accts, stnToSub, obs, nf, new DateOnly(2014, 7, 1), 983.0, -17.0, new(), ReconciliationMode.StaticShrinkage);
        Assert.Equal(983.0, accts.Single().Balance, 2);
    }

    [Fact]
    public void CombinedDiversionManager_BuildsRollupMap_And_AggregatesDailyStorageDraws()
    {
        var members = new[]
        {
            new CombinedGroupMember(4, "A", "4A", 13038110, 4, "IDAHO DIVERSION DAM", true, 5),
            new CombinedGroupMember(4, "B", "4B", 13057115, 5, "L CARLSON N", true, 0),
            new CombinedGroupMember(4, "C", "4C", 13057117, 5, "L CARLSON S", true, 0)
        };

        var rollupMap = Idwr.WaterAccounting.Core.Accounting.CombinedDiversionManager.BuildStorageRollupMap(members);
        Assert.False(rollupMap.ContainsKey(13038110));
        Assert.Equal(13038110, rollupMap[13057115]);
        Assert.Equal(13038110, rollupMap[13057117]);

        var obs = new[]
        {
            new DailyReachObservation(new DateOnly(2014, 7, 15), 4, 500.0, 400.0,
                new Dictionary<string, double> { ["STN_13038110"] = 100.0, ["STN_13057115"] = 40.0, ["STN_13057117"] = 25.0 },
                0.0, 0.0, 0.0)
        };
        var nfAlloc = new Dictionary<int, double>
        {
            [13038110] = 80.0, // 20 AF storage draw
            [13057115] = 10.0, // 30 AF storage draw
            [13057117] = 25.0  //  0 AF storage draw
        };

        var storageDraws = Idwr.WaterAccounting.Core.Accounting.CombinedDiversionManager.RollupDailyStorageDraws(obs, nfAlloc, rollupMap);
        Assert.Single(storageDraws);
        Assert.Equal(50.0, storageDraws[13038110], 3);
    }

    [Fact]
    public void CombinedWaterRightResolver_PoolsPrimaryRights_And_IsolatesSecondaryDirectRights()
    {
        var members = new[]
        {
            new CombinedGroupMember(9, "A", "9A", 13047475, 16, "DEWEY", true, 3),
            new CombinedGroupMember(9, "C", "9C", 13045829, 13, "D PHELPS", true, 1),
            new CombinedGroupMember(9, "B", "9B", 13045805, 13, "Z EGBERT #1", true, 1)
        };

        Assert.True(Idwr.WaterAccounting.Core.Accounting.CombinedWaterRightResolver.IsGroupPooledRight(13047475, members));
        Assert.False(Idwr.WaterAccounting.Core.Accounting.CombinedWaterRightResolver.IsGroupPooledRight(13045805, members));

        var primaryStations = Idwr.WaterAccounting.Core.Accounting.CombinedWaterRightResolver.ResolveAuthorizedStations(13047475, members);
        Assert.Equal(new[] { 13047475, 13045805, 13045829 }, primaryStations);

        var secondaryStations = Idwr.WaterAccounting.Core.Accounting.CombinedWaterRightResolver.ResolveAuthorizedStations(13045805, members);
        Assert.Equal(new[] { 13045805 }, secondaryStations);
    }
}