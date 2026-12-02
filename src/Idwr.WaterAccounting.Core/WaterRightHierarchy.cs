using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(NaturalFlowDiversionRight), typeDiscriminator: "NaturalFlowDiversionRight")]
[JsonDerivedType(typeof(SlidingScaleDecreeRight), typeDiscriminator: "SlidingScaleDecreeRight")]
[JsonDerivedType(typeof(ReservoirStorageFillRight), typeDiscriminator: "ReservoirStorageFillRight")]
[JsonDerivedType(typeof(InstreamFlowRight), typeDiscriminator: "InstreamFlowRight")]
[JsonDerivedType(typeof(ExchangeOrRechargeRight), typeDiscriminator: "ExchangeOrRechargeRight")]
public abstract record AdjudicatedWaterRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf = double.PositiveInfinity,
    string SeasonStart = "01-01",
    string SeasonEnd = "12-31",
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
)
{
    public virtual bool IsStorageRight => false;
    public virtual bool IsSlidingScale => false;
    public virtual bool IsJuniorInstream => false;

    public abstract IEnumerable<WaterRight> ExpandEffectiveTranches(SlidingScaleConfig? config = null);

    public WaterRight ToFlatWaterRight() => new(
        RightId, OwnerName, PriorityDate, ReachIndex, MaxRateCfs, MaxVolumeAf,
        IsStorageRight, IsJuniorInstream, SeasonStart, SeasonEnd, IsSlidingScale,
        OfficialWaterRightNumbers, OfficialDiversionName, DecreeBasis);

    public static AdjudicatedWaterRight FromFlatWaterRight(WaterRight wr)
    {
        if (wr.IsStorageRight)
            return new ReservoirStorageFillRight(wr.RightId, wr.OwnerName, wr.PriorityDate, wr.ReachIndex, wr.MaxRateCfs, wr.MaxVolumeAf, wr.SeasonStart, wr.SeasonEnd, wr.OfficialWaterRightNumbers, wr.OfficialDiversionName, wr.DecreeBasis);
        if (wr.OwnerName.Contains("FLOW", StringComparison.OrdinalIgnoreCase) || wr.OwnerName.Contains("IDFG", StringComparison.OrdinalIgnoreCase))
            return new InstreamFlowRight(wr.RightId, wr.OwnerName, wr.PriorityDate, wr.ReachIndex, wr.MaxRateCfs, wr.MaxVolumeAf, wr.SeasonStart, wr.SeasonEnd, wr.OfficialWaterRightNumbers, wr.OfficialDiversionName, wr.DecreeBasis);
        if (wr.IsSlidingScale)
            return new SlidingScaleDecreeRight(wr.RightId, wr.OwnerName, wr.PriorityDate, wr.ReachIndex, wr.MaxRateCfs, wr.MaxVolumeAf, wr.SeasonStart, wr.SeasonEnd, wr.OfficialWaterRightNumbers, wr.OfficialDiversionName, wr.DecreeBasis);
        return new NaturalFlowDiversionRight(wr.RightId, wr.OwnerName, wr.PriorityDate, wr.ReachIndex, wr.MaxRateCfs, wr.MaxVolumeAf, wr.SeasonStart, wr.SeasonEnd, wr.OfficialWaterRightNumbers, wr.OfficialDiversionName, wr.DecreeBasis);
    }
}

public sealed record NaturalFlowDiversionRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf = double.PositiveInfinity,
    string SeasonStart = "01-01",
    string SeasonEnd = "12-31",
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
) : AdjudicatedWaterRight(RightId, OwnerName, PriorityDate, ReachIndex, MaxRateCfs, MaxVolumeAf, SeasonStart, SeasonEnd, OfficialWaterRightNumbers, OfficialDiversionName, DecreeBasis)
{
    public override IEnumerable<WaterRight> ExpandEffectiveTranches(SlidingScaleConfig? config = null)
    {
        yield return ToFlatWaterRight();
    }
}

public sealed record SlidingScaleDecreeRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf = double.PositiveInfinity,
    string SeasonStart = "01-01",
    string SeasonEnd = "12-31",
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
) : AdjudicatedWaterRight(RightId, OwnerName, PriorityDate, ReachIndex, MaxRateCfs, MaxVolumeAf, SeasonStart, SeasonEnd, OfficialWaterRightNumbers, OfficialDiversionName, DecreeBasis)
{
    public override bool IsSlidingScale => true;

    public override IEnumerable<WaterRight> ExpandEffectiveTranches(SlidingScaleConfig? config = null)
    {
        return SlidingScaleWaterRightSplitter.ApplySlidingScale(new[] { ToFlatWaterRight() }, config ?? SlidingScaleConfig.BoiseDefault(true));
    }
}

public sealed record ReservoirStorageFillRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf = double.PositiveInfinity,
    string SeasonStart = "01-01",
    string SeasonEnd = "12-31",
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
) : AdjudicatedWaterRight(RightId, OwnerName, PriorityDate, ReachIndex, MaxRateCfs, MaxVolumeAf, SeasonStart, SeasonEnd, OfficialWaterRightNumbers, OfficialDiversionName, DecreeBasis)
{
    public override bool IsStorageRight => true;

    public override IEnumerable<WaterRight> ExpandEffectiveTranches(SlidingScaleConfig? config = null)
    {
        yield return ToFlatWaterRight();
    }
}

public sealed record InstreamFlowRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf = double.PositiveInfinity,
    string SeasonStart = "01-01",
    string SeasonEnd = "12-31",
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
) : AdjudicatedWaterRight(RightId, OwnerName, PriorityDate, ReachIndex, MaxRateCfs, MaxVolumeAf, SeasonStart, SeasonEnd, OfficialWaterRightNumbers, OfficialDiversionName, DecreeBasis)
{
    public override bool IsJuniorInstream => true;

    public override IEnumerable<WaterRight> ExpandEffectiveTranches(SlidingScaleConfig? config = null)
    {
        yield return ToFlatWaterRight();
    }
}

public sealed record ExchangeOrRechargeRight(
    string RightId,
    string OwnerName,
    DateOnly PriorityDate,
    int ReachIndex,
    double MaxRateCfs,
    double MaxVolumeAf = double.PositiveInfinity,
    string SeasonStart = "03-01",
    string SeasonEnd = "11-15",
    string OfficialWaterRightNumbers = "",
    string OfficialDiversionName = "",
    string DecreeBasis = ""
) : AdjudicatedWaterRight(RightId, OwnerName, PriorityDate, ReachIndex, MaxRateCfs, MaxVolumeAf, SeasonStart, SeasonEnd, OfficialWaterRightNumbers, OfficialDiversionName, DecreeBasis)
{
    public override IEnumerable<WaterRight> ExpandEffectiveTranches(SlidingScaleConfig? config = null)
    {
        yield return ToFlatWaterRight();
    }
}
