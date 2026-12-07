namespace Idwr.WaterAccounting.Core;

public record DailyFloodAndSpillResult(
    double OutletSpillAf,
    double FloodReleaseAf,
    double UncontractedEvacuatedAf,
    double ContractedEvacuatedAf,
    double RemainingExcessFillAf);

/// <summary>
/// Centralizes IDWR flood-control evacuation, uncontracted overflow accrual, and outlet spill attribution.
/// </summary>
public static class FloodControlAndSpillEngine
{
    /// <summary>
    /// Routes any leftover physical fill after contracted tiers (Tier < 98) are satisfied into UNCONTRACTED_SYSTEM__T99.
    /// </summary>
    public static double AccrueUncontractedOverflow(List<SpaceholderAccount> accounts, double remainingFillAf)
    {
        if (remainingFillAf <= 0) return 0.0;
        var uncontracted = accounts.FirstOrDefault(a => a.Tier == 99);
        if (uncontracted is null)
        {
            uncontracted = new SpaceholderAccount
            {
                Name = "UNCONTRACTED_SYSTEM__T99",
                Tier = 99,
                ContractSpace = double.PositiveInfinity,
                Balance = 0.0,
                ReachIndex = 1
            };
            accounts.Add(uncontracted);
        }
        uncontracted.Balance += remainingFillAf;
        return remainingFillAf;
    }

    /// <summary>
    /// Reconciles paper storage accounts against observed physical storage, evacuating flood-control releases
    /// in strict reverse priority order (Tier 99 Uncontracted -> Tier 98 -> Tier 3 -> Tier 2 -> Tier 1, pro-rata within each tier)
    /// and separating pre-runoff storage flood releases (FloodReleaseAf) from uncaptured outlet spill (PassThroughAf)
    /// and normal post-peak summer/autumn physical drawdown.
    /// </summary>
    public static DailyFloodAndSpillResult ReconcileFloodAndSpill(
        List<SpaceholderAccount> accounts,
        double curPhysStorageAf,
        double deltaPhysStorageAf,
        double outletPassThroughAf,
        bool inFloodControlWindow = true,
        double totalContractCapAf = 0.0,
        double storageThresholdRatio = 0.65)
    {
        double outletSpillAf = Math.Max(0.0, outletPassThroughAf);
        double floodReleaseAf = 0.0;
        double uncontractedEvacAf = 0.0;
        double contractedEvacAf = 0.0;

        // IDWR Flood Release = pre-runoff / flood-control evacuation (Dec 1 - Jun 30),
        // not post-peak irrigation/hydropower/evaporation drawdown (Jul 1 - Nov 30).
        bool meetsStorageThreshold = totalContractCapAf <= 0 || curPhysStorageAf >= totalContractCapAf * storageThresholdRatio || outletSpillAf > 0;
        bool allowFloodAttribution = inFloodControlWindow && meetsStorageThreshold;

        double paperSum = accounts.Sum(a => a.Balance);
        if (paperSum > curPhysStorageAf + 0.01)
        {
            double remEvac = paperSum - curPhysStorageAf;
            bool isEvacDrop = deltaPhysStorageAf < 0;

            foreach (var tierGrp in accounts.Where(a => a.Balance > 0).GroupBy(a => a.Tier).OrderByDescending(g => g.Key))
            {
                if (remEvac <= 1e-6) break;
                double grpBal = tierGrp.Sum(a => a.Balance);
                if (grpBal <= 0) continue;

                double take = Math.Min(grpBal, remEvac);
                foreach (var a in tierGrp)
                    a.Balance = Math.Max(0.0, a.Balance - take * (a.Balance / grpBal));

                if (allowFloodAttribution)
                {
                    if (tierGrp.Key == 99)
                    {
                        uncontractedEvacAf += take;
                        floodReleaseAf += take;
                    }
                    else if (tierGrp.Key == 98 || isEvacDrop)
                    {
                        contractedEvacAf += take;
                        floodReleaseAf += take;
                    }
                }

                remEvac -= take;
            }

            paperSum = accounts.Sum(a => a.Balance);
        }

        if (paperSum > 0 && Math.Abs(paperSum - curPhysStorageAf) > 0.01)
        {
            double scale = curPhysStorageAf / paperSum;
            foreach (var a in accounts)
                a.Balance = (a.ContractSpace > 0 && a.Tier < 99)
                    ? Math.Min(a.ContractSpace, a.Balance * scale)
                    : a.Balance * scale;
        }

        return new DailyFloodAndSpillResult(
            Math.Round(outletSpillAf, 2),
            Math.Round(floodReleaseAf, 2),
            Math.Round(uncontractedEvacAf, 2),
            Math.Round(contractedEvacAf, 2),
            0.0);
    }
}
