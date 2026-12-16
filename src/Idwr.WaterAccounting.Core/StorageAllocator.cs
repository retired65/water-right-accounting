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
        DateOnly? allocationPeakDate = null,
        IReadOnlyDictionary<int, double>? tierYieldFactors = null,
        double operationalLossFactor = 0.96433,
        Action? afterEvaporation = null,
        DateOnly? storageUseStartDate = null)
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
        // A mid-season canal-account reset (BOICAN{date}.IND) restarts BOIWRA's use count, so storage diverted before it is not charged
        // against BOISTO allotments (WY2010 NEW YORK: 6,267 AF of Apr-Jun storage dropped at the Jul 2 reset).
        if (mode == ReconciliationMode.StorageReport && storageUseStartDate.HasValue && date < storageUseStartDate.Value)
            storByParent.Clear();

        // BOIWRA.FOR JC=-2: measured instream use net of natural flow is charged to storage (SRM) only once storage accounts are allocated; pre-allocation winter releases are not charged.
        bool chargeInstream = mode != ReconciliationMode.StorageReport || !allocationPeakDate.HasValue || date >= allocationPeakDate.Value;
        if (chargeInstream) foreach (var (k, v) in obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("INSTREAM_"))) if (int.TryParse(k.AsSpan(9), out int iStn) && v > 0) { double unmetAf = Math.Max(0.0, v - (nfResult.InstreamFlowSatisfiedAf?.GetValueOrDefault(iStn) ?? 0.0)); if (unmetAf > 0) storByParent[iStn] = storByParent.GetValueOrDefault(iStn) + unmetAf; } foreach (var (parent, usedAf) in storByParent)
        {
            if (!stationToSubAccounts.TryGetValue(parent, out var subs) || usedAf <= 0) continue;
            double rem = usedAf;
            var userAccts = (mode == ReconciliationMode.StorageReport ? accounts.Where(a => subs.Contains(a.Name)).OrderBy(a => a.Tier) : accounts.Where(a => subs.Contains(a.Name)).OrderByDescending(a => a.Tier)).ToList();
            foreach (var acct in userAccts)
            {
                double draw = Math.Min(Math.Max(0.0, acct.Balance), rem);
                acct.Balance -= draw;
                rem -= draw;
                if (draw > 0 && allocationPeakDate.HasValue && date < allocationPeakDate.Value && preAllocationDrawsByTier is not null)
                    preAllocationDrawsByTier[acct.Tier] = preAllocationDrawsByTier.GetValueOrDefault(acct.Tier) + draw;
            }
            // BOISTO "EXCESS USED": after allocation a user may use more storage than its allotment and end the season negative
            // (WY2009 EAGLE IS CANALS 686.8 allotted, 1,390.4 used, -703.6 on Oct 31).
            if (rem > 1e-6 && basin.AllowStorageOverdraft && mode == ReconciliationMode.StorageReport && allocationPeakDate.HasValue && date >= allocationPeakDate.Value && userAccts.Count > 0)
                userAccts[0].Balance -= rem;
        }
        // BOISTO: contract space fills only up to the day of allocation; later accrual is "late fill" (STORPT Table 6) carried to next year.
        bool afterAllocation = mode == ReconciliationMode.StorageReport && basin.HoldFillAfterAllocation && allocationPeakDate.HasValue && date > allocationPeakDate.Value;
        bool isLateSeasonHoldback = mode == ReconciliationMode.StorageReport && (basin.IsLateSeasonHoldbackDate(date) || afterAllocation);
        double remFill = Math.Max(0.0, deltaPhysStorageAf);
        var lateAcct = accounts.FirstOrDefault(a => a.Name == "LATE_SEASON_FILL__T98");
        if (!isLateSeasonHoldback && lateAcct is { Balance: > 0 })
        {
            remFill += lateAcct.Balance;
            lateAcct.Balance = 0.0;
        }
        // StorageReport (BOIWRA/BOISTO): each tier fills from the natural flow accrued under its own reservoir rights (STOIND FILL), not from the
        // system's net physical change — e.g. Lucky Peak's last fill (jr6) fills while Anderson (jr3) does not. Only the physical gain left after
        // accrual falls through to the tier-order / uncontracted logic below.
        bool accrualDriven = mode == ReconciliationMode.StorageReport && !isLateSeasonHoldback && nfResult.ReservoirAccrualByRightCodeAf is { Count: > 0 };
        if (accrualDriven)
        {
            var byJrAcc = nfResult.ReservoirAccrualByRightCodeAf!;
            double accrualFilled = 0.0;
            foreach (var (tierNum, codes) in TierRightCodes)
            {
                double jrAvail = codes.Sum(c => byJrAcc.GetValueOrDefault(c));
                if (jrAvail <= 0) continue;
                accrualFilled += FillTierProRataBySpace(accounts.Where(a => a.Tier == tierNum).ToList(), jrAvail);
            }
            remFill = Math.Max(0.0, remFill - accrualFilled);
        }
        if (remFill > 0)
        {
            if (isLateSeasonHoldback)
            {
                var late = lateAcct ?? new SpaceholderAccount { Name = "LATE_SEASON_FILL__T98", Tier = 98, ContractSpace = double.PositiveInfinity, Balance = 0.0, ReachIndex = 1 };
                if (!accounts.Contains(late)) accounts.Add(late);
                late.Balance += remFill; remFill = 0.0;
            }
            if (!accrualDriven && !isLateSeasonHoldback && nfResult.ReservoirAccrualByRightCodeAf is { Count: > 0 } byJr)
            {
                foreach (var (tierNum, codes) in TierRightCodes)
                {
                    if (remFill <= 0) break;
                    double jrAvail = codes.Sum(c => byJr.GetValueOrDefault(c));
                    if (jrAvail <= 0) continue;
                    var tAccts = accounts.Where(a => a.Tier == tierNum && a.ContractSpace - a.Balance > 1e-6).ToList();
                    double tShortfall = tAccts.Sum(a => a.ContractSpace - a.Balance);
                    double fillT = Math.Min(Math.Min(remFill, jrAvail), tShortfall);
                    if (fillT <= 0) continue;

                    if (mode == ReconciliationMode.StorageReport)
                    {
                        double pool = fillT;
                        while (pool > 1e-6)
                        {
                            var unfilled = tAccts.Where(a => a.ContractSpace - a.Balance > 1e-6).ToList();
                            double capSum = unfilled.Sum(a => a.ContractSpace);
                            if (unfilled.Count == 0 || capSum <= 0) break;
                            double dist = 0.0;
                            foreach (var a in unfilled)
                            {
                                double add = Math.Min(pool * (a.ContractSpace / capSum), a.ContractSpace - a.Balance);
                                a.Balance += add;
                                dist += add;
                            }
                            if (dist <= 1e-6) break;
                            pool -= dist;
                        }
                    }
                    else
                    {
                        foreach (var a in tAccts)
                        {
                            double sf = Math.Max(0.0, a.ContractSpace - a.Balance);
                            if (sf > 0) a.Balance = Math.Min(a.ContractSpace, a.Balance + fillT * (sf / tShortfall));
                        }
                    }
                    remFill -= fillT;
                }
            }
            // When fill is accrual-driven, contract space fills only from right accrual (BOISTO uses STOIND FILL); leftover physical gain is
            // not contract fill, so it skips the tier-order loop and goes to uncontracted overflow below.
            foreach (var tierGroup in accounts.Where(a => a.Tier < 98 && !accrualDriven).GroupBy(a => a.Tier).OrderBy(g => g.Key))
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

            if (remFill > 0 && !string.Equals(basin.FloodEvacuationMode, "UncontractedOnly", StringComparison.OrdinalIgnoreCase))
                remFill = FloodControlAndSpillEngine.RestoreFloodDebits(accounts, remFill);   // option F: refill restores flood debits first
            if (remFill > 0)
            {
                FloodControlAndSpillEngine.AccrueUncontractedOverflow(accounts, remFill);
                remFill = 0.0;
            }
        }

        if (mode == ReconciliationMode.StorageReport && allocationPeakDate.HasValue && date == allocationPeakDate.Value)
        {
            // BOISTO.FOR: TOTR(I,K) = TOTR(I,K) * PAVAIL(K) — reservoir evaporation yield applies to every account, instream included.
            if (tierYieldFactors is { Count: > 0 })
                foreach (var a in accounts.Where(a => a.Balance > 0 && tierYieldFactors.ContainsKey(a.Tier)))
                    a.Balance *= tierYieldFactors[a.Tier];
            // BOISTO: RTOT = (allotment × PAVAIL) + transfers + bank, then RRTOT = RTOT × operational loss — transfers land between the two.
            afterEvaporation?.Invoke();
            double BoistoShrinkageFactor = operationalLossFactor; // BOISTO RRTOT = RTOT × factor; varies by year (see LoadOperationalLossFactor)
            foreach (var a in accounts.Where(a =>
                a.Tier < 98 &&
                a.Balance > 0 &&
                !a.IsStreamflowAcct &&
                !a.Name.Contains("POWER", StringComparison.OrdinalIgnoreCase) &&
                !a.Name.Contains("UNCONTRACTED", StringComparison.OrdinalIgnoreCase) && !a.Name.Contains("ENDANGERED", StringComparison.OrdinalIgnoreCase) &&
                !OperationalLossExemptStations.Any(s => a.Name.StartsWith($"USER_{s}__", StringComparison.Ordinal))))
            {
                a.Balance *= BoistoShrinkageFactor;
            }
        }

        if (mode == ReconciliationMode.StaticShrinkage)
        {
            foreach (var a in accounts.Where(a => a.StaticShrinkageRate > 0 && a.Balance > 0))
                a.Balance = Math.Max(0.0, a.Balance * (1.0 - a.StaticShrinkageRate / 365.0));
        }

        double totalContractCap = basin.Reservoirs.Sum(r => r.ContractCapacityAf);
        lastFloodAndSpill = FloodControlAndSpillEngine.ReconcileFloodAndSpill(
            accounts, curPhysStorageAf, deltaPhysStorageAf, nfResult.PassThroughAtOutletAf, basin.IsFloodControlDate(date, allocationPeakDate), totalContractCap, basin.FloodControlStorageThresholdRatio,
            !string.Equals(basin.FloodEvacuationMode, "UncontractedOnly", StringComparison.OrdinalIgnoreCase));
        return extraWwsAccrual;
    }

    /// <summary>Contract tier → reservoir right codes (RST jr): T1 Arrowrock jr1+jr2 (260,624 + 11,600), T2 Anderson jr3 (413,770.4),
    /// T3 Lucky Peak jr4 (228,169), T4 Anderson last fill jr5 (36,259.6), T5 Lucky Peak last fill jr6 (36,201).</summary>
    /// <summary>BOISTO RRTOT = RTOT exemptions (no operational loss): F&amp;G and USBR instream, Anderson Dam power, Anderson and USBR
    /// uncontracted, Boise River water bank, endangered species, flood release (WY2004–2005 sources; WY2002 lacks 99999090/99999950).</summary>
    private static readonly int[] OperationalLossExemptStations = { 13201990, 13201991, 99999050, 99999080, 99999090, 99999950, 99999200, 99999300 };

    internal static readonly (int Tier, int[] JrCodes)[] TierRightCodes =
    {
        (1, new[] { 1, 2 }),
        (2, new[] { 3 }),
        (3, new[] { 4 }),
        (4, new[] { 5 }),
        (5, new[] { 6 })
    };

    /// <summary>Distributes up to <paramref name="amountAf"/> across a tier's unfilled accounts pro rata by contract space, iterating as accounts top out. Returns the amount placed.</summary>
    internal static double FillTierProRataBySpace(List<SpaceholderAccount> tierAccounts, double amountAf)
    {
        double pool = amountAf, placed = 0.0;
        while (pool > 1e-6)
        {
            var unfilled = tierAccounts.Where(a => a.ContractSpace - a.Balance > 1e-6).ToList();
            double capSum = unfilled.Sum(a => a.ContractSpace);
            if (unfilled.Count == 0 || capSum <= 0) break;
            double dist = 0.0;
            foreach (var a in unfilled) { double add = Math.Min(pool * (a.ContractSpace / capSum), a.ContractSpace - a.Balance); a.Balance += add; dist += add; }
            if (dist <= 1e-6) break;
            pool -= dist; placed += dist;
        }
        return placed;
    }

    /// <summary>Mirror of <see cref="FillTierProRataBySpace"/>: removes up to <paramref name="amountAf"/> from a tier's accounts pro rata by contract
    /// space, iterating as accounts empty. Returns the amount removed.</summary>
    internal static double DrainTierProRataBySpace(List<SpaceholderAccount> tierAccounts, double amountAf)
    {
        double pool = amountAf, removed = 0.0;
        while (pool > 1e-6)
        {
            var holding = tierAccounts.Where(a => a.Balance > 1e-6).ToList();
            double capSum = holding.Sum(a => a.ContractSpace);
            if (holding.Count == 0 || capSum <= 0) break;
            double dist = 0.0;
            foreach (var a in holding) { double take = Math.Min(pool * (a.ContractSpace / capSum), a.Balance); a.Balance -= take; dist += take; }
            if (dist <= 1e-6) break;
            pool -= dist; removed += dist;
        }
        return removed;
    }

    /// <summary>Storage drawn from each tier before the allocation day in the current run (reset by <see cref="ResetPreAllocationDraws"/>).
    /// Those draws are season use, not missing fill, so the allocation-day final-fill comparison adds them back.</summary>
    [ThreadStatic] private static Dictionary<int, double>? preAllocationDrawsByTier;
    internal static void ResetPreAllocationDraws() => preAllocationDrawsByTier = new Dictionary<int, double>();
    internal static double PreAllocationDraws(int tier) => preAllocationDrawsByTier?.GetValueOrDefault(tier) ?? 0.0;

    public static DailyFloodAndSpillResult LastFloodAndSpill => lastFloodAndSpill;
    public static double LastFloodReleaseAf => lastFloodAndSpill.FloodReleaseAf;
    [ThreadStatic] private static DailyFloodAndSpillResult lastFloodAndSpill = new(0, 0, 0, 0, 0);
}



