namespace Idwr.WaterAccounting.Core;

public record AreaCapacityPoint(double StorageAf, double SurfaceAreaAcres);
public enum ReconciliationMode { StaticShrinkage, ClosedLoop, NestedDownstream, StorageReport }
public record CombinedGroupMember(int GroupNum, string Member, string Tag, int StationId, int DplReach, string CanalName, bool HasSpaceholder = false, int DirectRightsCnt = 0);

public record WaterRight(
    string RightId, string OwnerName, DateOnly PriorityDate, int ReachIndex, double MaxRateCfs, double MaxVolumeAf,
    bool IsStorageRight, bool IsRefillRight, string SeasonStart, string SeasonEnd, bool IsSlidingScale = false,
    string OfficialWaterRightNumbers = "", string OfficialDiversionName = "", string DecreeBasis = "",
    double SeasonalVolumeLimitAf = double.PositiveInfinity, int SeasonStartDoy = 1, int SeasonEndDoy = 366,
    int RightTypeCode = 0, int SpecialRuleCode = 0)
{
    public bool IsInstreamFlowRight => !IsStorageRight && RightTypeCode < 0;
    public bool IsActiveOnDate(DateOnly? date)
    {
        if (date is null) return true;
        int doy = date.Value.DayOfYear, s = Math.Clamp(SeasonStartDoy, 1, 366), e = Math.Clamp(SeasonEndDoy, 1, 366);
        return s <= e ? (doy >= s && doy <= e) : (doy >= s || doy <= e);
    }
}

public record DailyReachObservation(DateOnly Date, int ReachIndex, double UpstreamGageAf, double DownstreamGageAf, Dictionary<string, double> MeasuredDiversionsAf, double ReturnFlowsAf, double DeltaReservoirStorageAf, double ReservoirEvapAf);

public class SpaceholderAccount
{
    public required string Name { get; init; }
    public required int Tier { get; init; }
    public required double ContractSpace { get; set; }
    public double Balance { get; set; }
    public required int ReachIndex { get; init; }
    public double StaticShrinkageRate { get; init; }
    public bool IsStreamflowAcct { get; init; }
    /// <summary>Paper fill taken from this account by flood-control releases this year, not yet restored by refill (option F).</summary>
    public double FloodDebitAf { get; set; }
}

public record DailyBasinInputs(DateOnly Date, double PhysStorageAf, Dictionary<string, double> NatFlowAllocAf, double EvapAf, Dictionary<string, double> IrrigDeliveriesAf, double WinterMinFlowReqAf, double ExitGageStorageOutflowAf, Dictionary<int, double> ReachStorageLossesAf);
public record DailyLedgerEntry(DateOnly Date, double PhysStorageAf, double PassThroughAf, double FloodReleaseAf, Dictionary<string, double> Balances, Dictionary<int, double>? StationDiversionsAf = null, Dictionary<int, double>? StationNaturalFlowAf = null, Dictionary<int, double>? ReachStreamflowAf = null, Dictionary<string, double>? EdgeNaturalFlowAf = null, Dictionary<string, double>? EdgeNaturalFlowLossAf = null, Dictionary<string, double>? EdgeStoredFlowLossAf = null, BasinDailyMassBalance? MassBalance = null, Dictionary<int, double>? ReachNaturalFlowAf = null, Dictionary<string, double>? NodeFlowAf = null, Dictionary<int, double>? ReservoirContentsAf = null, Dictionary<int, double>? ReservoirAccrualByTierAf = null, Dictionary<string, double>? EdgeBranchRightConveyedAf = null);
public record BasinDailyMassBalance(double HeadwaterInflowAf, double NaturalGainAf, double ReturnFlowAf, double MeasuredDiversionAf, double AllocatedDiversionAf, double OutletPassThroughAf, double FloodReleaseAf, double ConveyanceLossAf, double DeltaStorageAf, double ObservedResidualAf, double AccountingResidualAf, double ReachGainNetAf = 0.0, double PaperMinusPhysicalAf = 0.0);
public record YearlyRunSummary(int Year, int DaysSimulated, DateOnly StartDate, DateOnly EndDate, DateOnly DayOfAllocationPeak, double PeakPhysStorageAf, double TotalResNfAccrualAf, double TotalPassThroughAf, double EndingPhysStorageAf, Dictionary<string, double> EndingUserBalances, List<DailyLedgerEntry> Ledger);
public enum SolverMode { DirectPass, Iterative }



