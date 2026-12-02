namespace Idwr.WaterAccounting.Core;

public record AreaCapacityPoint(double StorageAf, double SurfaceAreaAcres);

public enum ReconciliationMode
{
    StaticShrinkage,
    ClosedLoop,
    NestedDownstream
}

public record WaterRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf,
    bool IsStorageRight,
    bool IsRefillRight,
    string SeasonStart,
    string SeasonEnd,
    bool IsSlidingScale = false,
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
);

public record DailyReachObservation(
    DateOnly Date,
    int ReachIndex,
    double UpstreamGageAf,
    double DownstreamGageAf,
    Dictionary<string, double> MeasuredDiversionsAf,
    double ReturnFlowsAf,
    double DeltaReservoirStorageAf,
    double ReservoirEvapAf
);

public class SpaceholderAccount
{
    public required string Name { get; init; }
    public required int Tier { get; init; }
    public required double ContractSpace { get; init; }
    public double Balance { get; set; }
    public required int ReachIndex { get; init; }
    public double StaticShrinkageRate { get; init; }
    public bool IsStreamflowAcct { get; init; }
}

public record DailyBasinInputs(
    DateOnly Date,
    double PhysStorageAf,
    Dictionary<string, double> NatFlowAllocAf,
    double EvapAf,
    Dictionary<string, double> IrrigDeliveriesAf,
    double WinterMinFlowReqAf,
    double ExitGageStorageOutflowAf,
    Dictionary<int, double> ReachStorageLossesAf
);

public record DailyLedgerEntry(
    DateOnly Date,
    double PhysStorageAf,
    double PassThroughAf,
    double FloodReleaseAf,
    Dictionary<string, double> Balances,
    Dictionary<int, double>? StationDiversionsAf = null,
    Dictionary<int, double>? StationNaturalFlowAf = null,
    Dictionary<int, double>? ReachStreamflowAf = null, Dictionary<string, double>? EdgeNaturalFlowAf = null
);

public record YearlyRunSummary(
    int Year,
    int DaysSimulated,
    DateOnly StartDate,
    DateOnly EndDate,
    DateOnly DayOfAllocationPeak,
    double PeakPhysStorageAf,
    double TotalResNfAccrualAf,
    double TotalPassThroughAf,
    double EndingPhysStorageAf,
    Dictionary<string, double> EndingUserBalances,
    List<DailyLedgerEntry> Ledger
);



public enum SolverMode { DirectPass, Iterative }





