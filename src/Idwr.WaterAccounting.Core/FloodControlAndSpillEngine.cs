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
    /// Routes any leftover physical fill after contracted tiers (Tier &lt; 98) are satisfied into UNCONTRACTED_SYSTEM__T99.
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

    /// <summary>Refill (physical gain not credited to any storage right) first restores flood debits, senior tier first, pro rata within a
    /// tier, never beyond what flood releases took (no free refill of used storage). Returns what is left for the uncontracted pool.</summary>
    public static double RestoreFloodDebits(List<SpaceholderAccount> accounts, double refillAf)
    {
        foreach (var tierGrp in accounts.Where(a => a.FloodDebitAf > 1e-6).GroupBy(a => a.Tier).OrderBy(g => g.Key))
        {
            if (refillAf <= 1e-6) break;
            double owed = tierGrp.Sum(a => a.FloodDebitAf);
            double give = Math.Min(owed, refillAf);
            foreach (var a in tierGrp)
            {
                double r = give * a.FloodDebitAf / owed;
                a.Balance += r; a.FloodDebitAf -= r;
            }
            refillAf -= give;
        }
        return refillAf;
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
        double storageThresholdRatio = 0.65,
        bool reverseTierWithRefill = true)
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

            // option F: on a flood-control day the release is today's physical drop; it is taken junior to senior through every tier and
            // recorded as each account's flood debit. Any other excess of paper over physical (a standing offset settled at the day of
            // allocation, or non-flood drawdown) takes only the uncontracted pools, as option A.
            bool floodEvac = reverseTierWithRefill && allowFloodAttribution && isEvacDrop;
            double floodPart = floodEvac ? Math.Min(remEvac, Math.Max(0.0, -deltaPhysStorageAf)) : 0.0;
            foreach (var (amount, allTiers) in new[] { (floodPart, true), (remEvac - floodPart, false) })
            {
                double left = amount;
                foreach (var tierGrp in accounts.Where(a => a.Balance > 0 && (allTiers || a.Tier >= 98)).GroupBy(a => a.Tier).OrderByDescending(g => g.Key))
                {
                    if (left <= 1e-6) break;
                    double grpBal = tierGrp.Sum(a => a.Balance);
                    if (grpBal <= 0) continue;
                    double take = Math.Min(grpBal, left);
                    foreach (var a in tierGrp)
                    {
                        double cut = Math.Min(a.Balance, take * (a.Balance / grpBal));
                        a.Balance -= cut;
                        if (allTiers && a.Tier < 98) a.FloodDebitAf += cut;
                    }
                    if (allowFloodAttribution)
                    {
                        if (tierGrp.Key == 99) { uncontractedEvacAf += take; floodReleaseAf += take; }
                        else if (tierGrp.Key == 98 || isEvacDrop) { contractedEvacAf += take; floodReleaseAf += take; }
                    }
                    left -= take;
                }
            }

            paperSum = accounts.Sum(a => a.Balance);
        }

        if (curPhysStorageAf > paperSum + 0.01)
        {
            // refill (physical gain not credited to any storage right): first restores flood debits, senior tier first, pro rata within
            // a tier, never beyond what flood releases took; the rest goes to the uncontracted pool
            double refill = curPhysStorageAf - paperSum;
            if (reverseTierWithRefill) refill = RestoreFloodDebits(accounts, refill);
            if (refill > 0.01) AccrueUncontractedOverflow(accounts, refill);
        }

        return new DailyFloodAndSpillResult(
            Math.Round(outletSpillAf, 2),
            Math.Round(floodReleaseAf, 2),
            Math.Round(uncontractedEvacAf, 2),
            Math.Round(contractedEvacAf, 2),
            0.0);
    }
}




