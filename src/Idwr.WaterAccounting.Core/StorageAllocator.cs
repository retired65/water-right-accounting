namespace Idwr.WaterAccounting.Core;

public static class StorageAllocator
{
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
        ReconciliationMode mode)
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

        var storByParent = new Dictionary<int, double>();
        foreach (var (cname, divAf) in obsList.SelectMany(o => o.MeasuredDiversionsAf))
        {
            if (!cname.StartsWith("STN_")) continue;
            int stn = int.Parse(cname.Substring(4));
            int parent = basin.CanalRollups.GetValueOrDefault(stn, stn);
            storByParent[parent] = storByParent.GetValueOrDefault(parent) + Math.Max(0.0, divAf - nfResult.AllocatedByStationAf.GetValueOrDefault(stn));
        }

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

        // Fill storage in priority tier order (Tier 1 -> Tier 2 -> ... -> Tier 99 Uncontracted)
        if (deltaPhysStorageAf > 0)
        {
            double remFill = deltaPhysStorageAf;
            foreach (var tierGroup in accounts.GroupBy(a => a.Tier).OrderBy(g => g.Key))
            {
                if (remFill <= 0) break;
                double tierShortfall = tierGroup.Sum(a => Math.Max(0.0, a.ContractSpace - a.Balance));
                if (tierShortfall <= 0) continue;

                double fillThisTier = Math.Min(remFill, tierShortfall);
                foreach (var a in tierGroup)
                {
                    double shortfall = Math.Max(0.0, a.ContractSpace - a.Balance);
                    if (shortfall > 0)
                        a.Balance = Math.Min(a.ContractSpace, a.Balance + fillThisTier * (shortfall / tierShortfall));
                }
                remFill -= fillThisTier;
            }
        }

        if (mode == ReconciliationMode.StaticShrinkage)
        {
            foreach (var a in accounts.Where(a => a.StaticShrinkageRate > 0 && a.Balance > 0))
                a.Balance = Math.Max(0.0, a.Balance * (1.0 - a.StaticShrinkageRate / 365.0));
        }

        double paperSum = accounts.Sum(a => a.Balance);
        if (paperSum > 0 && Math.Abs(paperSum - curPhysStorageAf) > 0.01)
        {
            double scale = curPhysStorageAf / paperSum;
            foreach (var a in accounts)
                a.Balance = (a.ContractSpace > 0 && a.Tier < 99) ? Math.Min(a.ContractSpace, a.Balance * scale) : a.Balance * scale;
        }

        return extraWwsAccrual;
    }
}

