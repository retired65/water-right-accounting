namespace Idwr.WaterAccounting.Core;

public sealed class UserStorageSubAccount
{
    public required string SubAccountId { get; init; }
    public required string UserName { get; init; }
    public int StationId { get; init; }
    public required int ReachIndex { get; init; }
    public required double ContractSpace { get; init; }
    public double Balance { get; set; }
    public double StaticShrinkageRate { get; init; }
    public bool IsStreamflowAcct { get; init; }
    public required ReservoirStoragePool ParentPool { get; init; }

    public double UnfilledSpace => Math.Max(0.0, ContractSpace - Balance);
}

public abstract class ReservoirStoragePool
{
    public required int FillOrderRank { get; init; }
    public required int Tier { get; init; }
    public required string PoolName { get; init; }
    public string PriorityDate { get; init; } = "";
    public List<UserStorageSubAccount> SubAccounts { get; } = new();

    public double TotalContractSpace => SubAccounts.Sum(s => s.ContractSpace);
    public double TotalBalance => SubAccounts.Sum(s => s.Balance);
    public double TotalUnfilledSpace => SubAccounts.Sum(s => s.UnfilledSpace);

    public abstract double AccrueFill(DateOnly date, double availableFillAf, double outletPassThroughAf);

    public virtual double DraftForStation(int stationId, double demandAf, IReadOnlyDictionary<int, int>? rollups = null)
    {
        if (demandAf <= 0) return 0.0;
        int targetStn = (rollups is not null && rollups.TryGetValue(stationId, out int parent)) ? parent : stationId;
        var matching = SubAccounts.Where(s => s.StationId == targetStn && s.Balance > 0).ToList();
        if (matching.Count == 0) return 0.0;

        double poolAvail = matching.Sum(s => s.Balance);
        double drafted = Math.Min(demandAf, poolAvail);
        foreach (var sub in matching)
        {
            double share = drafted * (sub.Balance / poolAvail);
            sub.Balance = Math.Max(0.0, sub.Balance - share);
        }
        return drafted;
    }
}

public sealed class ContractReservoirPool : ReservoirStoragePool
{
    public override double AccrueFill(DateOnly date, double availableFillAf, double outletPassThroughAf)
    {
        if (availableFillAf <= 0) return 0.0;
        double space = TotalUnfilledSpace;
        if (space <= 0.01) return 0.0;

        double fill = Math.Min(availableFillAf, space);
        foreach (var sub in SubAccounts.Where(s => s.UnfilledSpace > 0))
        {
            sub.Balance += fill * (sub.UnfilledSpace / space);
        }
        return fill;
    }
}

public sealed class WinterWaterSavingsPool : ReservoirStoragePool
{
    public override double AccrueFill(DateOnly date, double availableFillAf, double outletPassThroughAf)
    {
        bool isWinter = date.Month >= 11 || date.Month <= 3;
        if (!isWinter || outletPassThroughAf <= 0) return 0.0;

        double space = TotalUnfilledSpace;
        if (space <= 0.01) return 0.0;

        double dailyTarget = TotalContractSpace / 151.0;
        double wwsCapture = Math.Min(Math.Min(dailyTarget, outletPassThroughAf), space);
        foreach (var sub in SubAccounts.Where(s => s.UnfilledSpace > 0))
        {
            sub.Balance += wwsCapture * (sub.UnfilledSpace / space);
        }
        return wwsCapture;
    }
}

public sealed class RentalPoolStorageAccount : ReservoirStoragePool
{
    public override double AccrueFill(DateOnly date, double availableFillAf, double outletPassThroughAf) => 0.0;

    public UserStorageSubAccount AddLeaseSubAccount(
        string subAccountId,
        string userName,
        int lesseeStationId,
        int lesseeReachIndex,
        double leasedVolumeAf,
        bool isStreamflowAcct)
    {
        var sub = new UserStorageSubAccount
        {
            SubAccountId = subAccountId,
            UserName = userName,
            StationId = lesseeStationId,
            ReachIndex = lesseeReachIndex,
            ContractSpace = 0.0,
            Balance = Math.Round(leasedVolumeAf, 2),
            IsStreamflowAcct = isStreamflowAcct,
            ParentPool = this
        };
        SubAccounts.Add(sub);
        return sub;
    }
}
