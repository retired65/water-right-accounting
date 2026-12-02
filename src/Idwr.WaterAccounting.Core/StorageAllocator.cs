namespace Idwr.WaterAccounting.Core;

public static class StorageAllocator
{
    public static List<SpaceholderAccount> InitializeAccounts(BasinConfiguration basin, double initialPhysStorageAf)
    {
        double totCap = Math.Max(1.0, basin.Spaceholders.Sum(s => s.TierCapacitiesAf.Values.Sum()) + basin.WinterWaterSavingsCapAf);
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

        foreach (var sh in basin.Spaceholders)
        {
            foreach (var (tier, cap) in sh.TierCapacitiesAf)
            {
                if (cap <= 0) continue;
                accounts.Add(new SpaceholderAccount
                {
                    Name = $"{sh.Name}__T{tier}",
                    Tier = tier,
                    ContractSpace = cap,
                    Balance = cap * fillRatio,
                    ReachIndex = sh.ReachIndex,
                    StaticShrinkageRate = sh.StaticShrinkageRate,
                    IsStreamflowAcct = sh.IsStreamflowAcct
                });
            }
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
        // Deduct proportional summer evaporation (~1.4% seasonal rate across May-Sep) from WWS pool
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
            foreach (var acct in accounts.Where(a => subs.Contains(a.Name)).OrderByDescending(a => a.Tier))
            {
                double draw = Math.Min(acct.Balance, rem);
                acct.Balance -= draw;
                rem -= draw;
            }
        }

        if (deltaPhysStorageAf > 0)
        {
            double totalShortfall = accounts.Sum(a => Math.Max(0.0, a.ContractSpace - a.Balance));
            if (totalShortfall > 0)
            {
                foreach (var a in accounts)
                {
                    double share = Math.Max(0.0, a.ContractSpace - a.Balance) / totalShortfall;
                    a.Balance = Math.Min(a.ContractSpace, a.Balance + deltaPhysStorageAf * share);
                }
            }
        }

        if (mode == ReconciliationMode.StaticShrinkage)
        {
            foreach (var a in accounts.Where(a => a.StaticShrinkageRate > 0 && a.Balance > 0))
                a.Balance = Math.Max(0.0, a.Balance * (1.0 - a.StaticShrinkageRate / 365.0));
        }
        else if (mode == ReconciliationMode.NestedDownstream)
        {
            foreach (var rDef in basin.Reaches.Where(r => r.ReservoirStn is null))
            {
                double avgLoss = lossHistory.Average(h => h.GetValueOrDefault(rDef.ReachIndex));
                var active = accounts.Where(a => a.ReachIndex >= rDef.ReachIndex && !a.IsStreamflowAcct && a.Balance > 0).ToList();
                double pool = active.Sum(a => a.Balance);
                if (pool > 0 && avgLoss > 0)
                {
                    foreach (var a in active)
                        a.Balance = Math.Max(0.0, a.Balance - avgLoss * (a.Balance / pool));
                }
            }
        }

        double paperSum = accounts.Sum(a => a.Balance);
        if (paperSum > 0 && Math.Abs(paperSum - curPhysStorageAf) > 0.01)
        {
            double scale = curPhysStorageAf / paperSum;
            foreach (var a in accounts) a.Balance = a.ContractSpace > 0 ? Math.Min(a.ContractSpace, a.Balance * scale) : a.Balance * scale;
        }

        return extraWwsAccrual;
    }
}



