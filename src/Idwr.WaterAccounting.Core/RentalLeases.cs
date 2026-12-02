using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(IrrigationLease), typeDiscriminator: "IrrigationLease")]
[JsonDerivedType(typeof(FlowAugmentationLease), typeDiscriminator: "FlowAugmentationLease")]
[JsonDerivedType(typeof(AquiferRechargeLease), typeDiscriminator: "AquiferRechargeLease")]
[JsonDerivedType(typeof(PrivateBilateralLease), typeDiscriminator: "PrivateBilateralLease")]
public abstract record RentalLease(
    string LeaseId,
    DateOnly EffectiveDate,
    DateOnly ExpirationDate,
    string LessorSpaceholder,
    int LessorTier,
    string LesseeName,
    int LesseeStationId,
    int LesseeReachIndex,
    double LeasedVolumeAf
)
{
    public virtual bool IsStreamflowProtected => false;
    public virtual double ConveyanceShrinkageFactor => 1.0;
    public string SubAccountId => $"RENTAL_{LeaseId}_{LesseeName}__T4";

    public abstract double OnSeasonClose(UserStorageSubAccount rentalSub, IEnumerable<ReservoirStoragePool> allPools);
}

public sealed record IrrigationLease(
    string LeaseId,
    DateOnly EffectiveDate,
    DateOnly ExpirationDate,
    string LessorSpaceholder,
    int LessorTier,
    string LesseeName,
    int LesseeStationId,
    int LesseeReachIndex,
    double LeasedVolumeAf
) : RentalLease(LeaseId, EffectiveDate, ExpirationDate, LessorSpaceholder, LessorTier, LesseeName, LesseeStationId, LesseeReachIndex, LeasedVolumeAf)
{
    public override double OnSeasonClose(UserStorageSubAccount rentalSub, IEnumerable<ReservoirStoragePool> allPools)
    {
        double forfeited = rentalSub.Balance;
        rentalSub.Balance = 0.0;
        return forfeited;
    }
}

public sealed record FlowAugmentationLease(
    string LeaseId,
    DateOnly EffectiveDate,
    DateOnly ExpirationDate,
    string LessorSpaceholder,
    int LessorTier,
    string LesseeName,
    int LesseeStationId,
    int LesseeReachIndex,
    double LeasedVolumeAf,
    bool CarryoverProtected = false
) : RentalLease(LeaseId, EffectiveDate, ExpirationDate, LessorSpaceholder, LessorTier, LesseeName, LesseeStationId, LesseeReachIndex, LeasedVolumeAf)
{
    public override bool IsStreamflowProtected => true;

    public override double OnSeasonClose(UserStorageSubAccount rentalSub, IEnumerable<ReservoirStoragePool> allPools)
    {
        if (CarryoverProtected) return 0.0;
        double forfeited = rentalSub.Balance;
        rentalSub.Balance = 0.0;
        return forfeited;
    }
}

public sealed record AquiferRechargeLease(
    string LeaseId,
    DateOnly EffectiveDate,
    DateOnly ExpirationDate,
    string LessorSpaceholder,
    int LessorTier,
    string LesseeName,
    int LesseeStationId,
    int LesseeReachIndex,
    double LeasedVolumeAf
) : RentalLease(LeaseId, EffectiveDate, ExpirationDate, LessorSpaceholder, LessorTier, LesseeName, LesseeStationId, LesseeReachIndex, LeasedVolumeAf)
{
    public override double OnSeasonClose(UserStorageSubAccount rentalSub, IEnumerable<ReservoirStoragePool> allPools)
    {
        double forfeited = rentalSub.Balance;
        rentalSub.Balance = 0.0;
        return forfeited;
    }
}

public sealed record PrivateBilateralLease(
    string LeaseId,
    DateOnly EffectiveDate,
    DateOnly ExpirationDate,
    string LessorSpaceholder,
    int LessorTier,
    string LesseeName,
    int LesseeStationId,
    int LesseeReachIndex,
    double LeasedVolumeAf
) : RentalLease(LeaseId, EffectiveDate, ExpirationDate, LessorSpaceholder, LessorTier, LesseeName, LesseeStationId, LesseeReachIndex, LeasedVolumeAf)
{
    public override double OnSeasonClose(UserStorageSubAccount rentalSub, IEnumerable<ReservoirStoragePool> allPools)
    {
        double rem = rentalSub.Balance;
        rentalSub.Balance = 0.0;
        if (rem <= 0) return 0.0;

        var lessorSub = allPools
            .Where(p => p.Tier == LessorTier)
            .SelectMany(p => p.SubAccounts)
            .FirstOrDefault(s => s.UserName.Equals(LessorSpaceholder, StringComparison.OrdinalIgnoreCase));

        if (lessorSub is null) return rem;
        double restored = Math.Min(rem, lessorSub.UnfilledSpace);
        lessorSub.Balance += restored;
        return rem - restored;
    }
}
