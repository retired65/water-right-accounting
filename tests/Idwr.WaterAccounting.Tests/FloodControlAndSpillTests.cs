using Idwr.WaterAccounting.Core;
using Xunit;

namespace Idwr.WaterAccounting.Tests;

public class FloodControlAndSpillTests
{
    [Fact]
    public void FloodControlAndSpillEngine_EvacuatesInReversePriorityOrder_AndSeparatesSpill()
    {
        var accounts = new List<SpaceholderAccount>
        {
            new() { Name = "DEADWOOD__T1", Tier = 1, ContractSpace = 150000, ReachIndex = 1, Balance = 150000 },
            new() { Name = "CASCADE_SR_A__T2", Tier = 2, ContractSpace = 200000, ReachIndex = 1, Balance = 200000 },
            new() { Name = "CASCADE_SR_B__T2", Tier = 2, ContractSpace = 100000, ReachIndex = 1, Balance = 100000 },
            new() { Name = "CASCADE_JR__T3", Tier = 3, ContractSpace = 50000, ReachIndex = 1, Balance = 50000 },
            new() { Name = "UNCONTRACTED_SYSTEM__T99", Tier = 99, ContractSpace = 30000, ReachIndex = 1, Balance = 20000 }
        };

        // Route 10,000 AF overflow fill into T99 (bringing T99 to 30,000 AF and total paper to 530,000 AF)
        FloodControlAndSpillEngine.AccrueUncontractedOverflow(accounts, 10000);
        Assert.Equal(30000, accounts.First(a => a.Tier == 99).Balance);

        // Simulate a 100,000 AF flood-control evacuation (530,000 -> 430,000 AF) alongside 15,000 AF outlet spill
        var result = FloodControlAndSpillEngine.ReconcileFloodAndSpill(
            accounts,
            curPhysStorageAf: 430000,
            deltaPhysStorageAf: -100000,
            outletPassThroughAf: 15000);

        // 1. T99 (30k) and T3 (50k) are evacuated completely; remaining 20k splits 2:1 pro-rata across T2
        Assert.Equal(0, accounts.First(a => a.Name == "UNCONTRACTED_SYSTEM__T99").Balance, 2);
        Assert.Equal(0, accounts.First(a => a.Name == "CASCADE_JR__T3").Balance, 2);
        Assert.Equal(186666.67, accounts.First(a => a.Name == "CASCADE_SR_A__T2").Balance, 1);
        Assert.Equal(93333.33, accounts.First(a => a.Name == "CASCADE_SR_B__T2").Balance, 1);
        Assert.Equal(150000, accounts.First(a => a.Name == "DEADWOOD__T1").Balance, 2);

        // 2. FloodReleaseAf tracks the 100k evacuated storage separately from the 15k OutletSpillAf
        Assert.Equal(100000, result.FloodReleaseAf, 1);
        Assert.Equal(30000, result.UncontractedEvacuatedAf, 1);
        Assert.Equal(70000, result.ContractedEvacuatedAf, 1);
        Assert.Equal(15000, result.OutletSpillAf, 1);
    }
}
