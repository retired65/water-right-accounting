namespace Idwr.WaterAccounting.Core;

/// <summary>Initializes spaceholder reservoir accounts (including Palisades WWS Tier 2 and UNCONTRACTED_SYSTEM__T99) and executes daily storage draws, tiered reservoir fill, and flood/spill reconciliation.</summary>
public static class StorageAllocator
{
    /// <summary>Builds Day-1 spaceholder accounts from basin contract capacities or carryover balances and reconciles remaining physical contents into UNCONTRACTED_SYSTEM__T99.</summary>
    public static List<SpaceholderAccount> InitializeAccounts(
        BasinConfiguration basin,
        double initialPhysStorageAf,
        Dictionary<(int StationId, int Tier), double>? initialCarryoverByStnTier = null)
    {
        double contractedCap = basin.Spaceholders.Sum(s => s.TierCapacitiesAf.Values.Sum()) + basin.WinterWaterSavingsCapAf;
        double reservoirCap = basin.Reservoirs.Sum(r => r.ContractCapacityAf);
        double uncontractedCap = Math.Max(0.0, reservoirCap - contractedCap);
        double totCap = Math.Max(1.0, contractedCap + uncontractedCap);
        double fillRatio = Math.Clamp(initialPhysStorageAf / totCap, 0.0, 1.0);

        var accounts = new List<SpaceholderAccount>();
        if (basin.WinterWaterSavingsCapAf > 0)
        {
            accounts.Add(new SpaceholderAccount
            {
                Name = "PALISADES_WWS__T2",
                Tier = 2,
                ContractSpace = basin.WinterWaterSavingsCapAf,
                Balance = basin.WinterWaterSavingsCapAf * fillRatio,
                ReachIndex = 5,
                IsStreamflowAcct = false
            });
        }

        bool hasCarryover = initialCarryoverByStnTier is { Count: > 0 };

        foreach (var sh in basin.Spaceholders)
        {
            foreach (var (tier, cap) in sh.TierCapacitiesAf)
            {
                if (cap <= 0) continue;
                double initBal = hasCarryover
                    ? Math.Clamp(initialCarryoverByStnTier!.GetValueOrDefault((sh.StationId, tier), 0.0), 0.0, cap)
                    : cap * fillRatio;

                accounts.Add(new SpaceholderAccount
                {
                    Name = $"{sh.Name}__T{tier}",
                    Tier = tier,
                    ContractSpace = cap,
                    Balance = initBal,
                    ReachIndex = sh.ReachIndex,
                    StaticShrinkageRate = sh.StaticShrinkageRate,
                    IsStreamflowAcct = sh.IsStreamflowAcct
                });
            }
        }

        // Always resolve 100% of usable Day-1 physical contents via UNCONTRACTED_SYSTEM__T99
        double assignedSum = accounts.Sum(a => a.Balance);
        double uncontractedInit = Math.Max(0.0, initialPhysStorageAf - assignedSum);
        double effectiveUncontractedCap = Math.Max(uncontractedCap, uncontractedInit);
        if (effectiveUncontractedCap > 0 || uncontractedInit > 0)
        {
            accounts.Add(new SpaceholderAccount
            {
                Name = "UNCONTRACTED_SYSTEM__T99",
                Tier = 99,
                ContractSpace = effectiveUncontractedCap,
                Balance = uncontractedInit,
                ReachIndex = 1,
                IsStreamflowAcct = false
            });
        }

        return accounts;
    }

    /// <summary>Advances daily reservoir accounts by accruing winter water savings, deducting combined-station excess diversions, filling contracted tiers on positive delta-S, and reconciling flood releases.</summary>
    public static double StepDailyStorage(
        BasinConfiguration basin,
        List<SpaceholderAccount> accounts,
        Dictionary<int, List<string>> stationToSubAccounts,
        IEnumerable<DailyReachObservation> obsList,
        NaturalFlowAllocationResult nfResult,
        DateOnly date,
        double curPhysStorageAf,
        double deltaPhysStorageAf,
        Queue<Dictionary<int, double>> lossHistory,
        ReconciliationMode mode,
        DateOnly? allocationPeakDate = null)
    {
        double extraWwsAccrual = 0.0;

        bool isWinter = date.Month >= basin.WinterWaterStartMonth || date.Month <= basin.WinterWaterEndMonth;
        if (!isWinter && date.Month is >= 5 and <= 9 && accounts.FirstOrDefault(a => a.Name == "PALISADES_WWS__T2") is { Balance: > 0 } wwsEv)
            wwsEv.Balance = Math.Max(0.0, wwsEv.Balance * (1.0 - 0.0143 / 153.0));
        if (isWinter && basin.WinterWaterSavingsCapAf > 0 && nfResult.PassThroughAtOutletAf > 0)
        {
            var wwsAcct = accounts.FirstOrDefault(a => a.Name == "PALISADES_WWS__T2");
            if (wwsAcct is not null && wwsAcct.Balance < wwsAcct.ContractSpace)
            {
                double dailyTarget = basin.WinterWaterSavingsCapAf / 151.0;
                double accrue = Math.Min(Math.Min(dailyTarget, wwsAcct.ContractSpace - wwsAcct.Balance), nfResult.PassThroughAtOutletAf);
                if (accrue > 0)
                {
                    wwsAcct.Balance += accrue;
                    extraWwsAccrual = accrue;
                }
            }
        }

        var storByParent = Idwr.WaterAccounting.Core.Accounting.CombinedDiversionManager.RollupDailyStorageDraws(
            obsList, nfResult.AllocatedByStationAf, basin.CanalRollups);

        foreach (var (parent, usedAf) in storByParent)
        {
            if (!stationToSubAccounts.TryGetValue(parent, out var subs) || usedAf <= 0) continue;
            double rem = usedAf;
            foreach (var acct in (mode == ReconciliationMode.StorageReport ? accounts.Where(a => subs.Contains(a.Name)).OrderBy(a => a.Tier) : accounts.Where(a => subs.Contains(a.Name)).OrderByDescending(a => a.Tier)))
            {
                double draw = Math.Min(acct.Balance, rem);
                acct.Balance -= draw;
                rem -= draw;
            }
        }
        bool isLateSeasonHoldback = mode == ReconciliationMode.StorageReport && basin.IsLateSeasonHoldbackDate(date);
        double remFill = Math.Max(0.0, deltaPhysStorageAf);
        var lateAcct = accounts.FirstOrDefault(a => a.Name == "LATE_SEASON_FILL__T98");
        if (!isLateSeasonHoldback && lateAcct is { Balance: > 0 })
        {
            remFill += lateAcct.Balance;
            lateAcct.Balance = 0.0;
        }
        if (remFill > 0)
        {
            if (isLateSeasonHoldback)
            {
                var late = lateAcct ?? new SpaceholderAccount { Name = "LATE_SEASON_FILL__T98", Tier = 98, ContractSpace = double.PositiveInfinity, Balance = 0.0, ReachIndex = 1 };
                if (!accounts.Contains(late)) accounts.Add(late);
                late.Balance += remFill; remFill = 0.0;
            }
            foreach (var tierGroup in accounts.Where(a => a.Tier < 98).GroupBy(a => a.Tier).OrderBy(g => g.Key))
            {
                if (remFill <= 0) break;
                double tierShortfall = tierGroup.Sum(a => Math.Max(0.0, a.ContractSpace - a.Balance));
                if (tierShortfall <= 0) continue;
                double fillThisTier = Math.Min(remFill, tierShortfall);
                if (mode == ReconciliationMode.StorageReport)
                {
                    double pool = fillThisTier;
                    while (pool > 1e-6)
                    {
                        var unfilled = tierGroup.Where(a => a.ContractSpace - a.Balance > 1e-6).ToList();
                        double capSum = unfilled.Sum(a => a.ContractSpace);
                        if (unfilled.Count == 0 || capSum <= 0) break;
                        double dist = 0.0;
                        foreach (var a in unfilled) { double add = Math.Min(pool * (a.ContractSpace / capSum), a.ContractSpace - a.Balance); a.Balance += add; dist += add; }
                        if (dist <= 1e-6) break;
                        pool -= dist;
                    }
                }
                else
                {
                    foreach (var a in tierGroup) { double sf = Math.Max(0.0, a.ContractSpace - a.Balance); if (sf > 0) a.Balance = Math.Min(a.ContractSpace, a.Balance + fillThisTier * (sf / tierShortfall)); }
                }
                remFill -= fillThisTier;
            }

            if (remFill > 0)
            {
                FloodControlAndSpillEngine.AccrueUncontractedOverflow(accounts, remFill);
                remFill = 0.0;
            }
        }

        if (mode == ReconciliationMode.StaticShrinkage)
        {
            foreach (var a in accounts.Where(a => a.StaticShrinkageRate > 0 && a.Balance > 0))
                a.Balance = Math.Max(0.0, a.Balance * (1.0 - a.StaticShrinkageRate / 365.0));
        }

        double totalContractCap = basin.Reservoirs.Sum(r => r.ContractCapacityAf);
        lastFloodAndSpill = FloodControlAndSpillEngine.ReconcileFloodAndSpill(
            accounts, curPhysStorageAf, deltaPhysStorageAf, nfResult.PassThroughAtOutletAf, basin.IsFloodControlDate(date, allocationPeakDate), totalContractCap, basin.FloodControlStorageThresholdRatio);
        return extraWwsAccrual;
    }

    public static DailyFloodAndSpillResult LastFloodAndSpill => lastFloodAndSpill;
    public static double LastFloodReleaseAf => lastFloodAndSpill.FloodReleaseAf;
    [ThreadStatic] private static DailyFloodAndSpillResult lastFloodAndSpill = new(0, 0, 0, 0, 0);
}

