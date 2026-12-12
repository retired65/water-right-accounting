using Idwr.WaterAccounting.Core.Accounting;
namespace Idwr.WaterAccounting.Core;

public static class UnifiedAccountingEngine
{
        public static List<ReturnFlowRule> BuildEffectiveReturnFlowRules(BasinConfiguration basin, RiverNetwork? network)
    {
        var rules = new List<ReturnFlowRule>(basin.ReturnFlowRules);
        if (network is null) return rules;

        foreach (var rfNode in network.Nodes.OfType<ReturnFlowInflowNode>().Where(n => n.SourceStationId is > 0 && n.ReturnFraction > 0.0))
        {
            int srcStn = rfNode.SourceStationId!.Value;
            int targetReach = rfNode.ReachIndex > 0 ? rfNode.ReachIndex : 1;
            rules.RemoveAll(r => r.SourceDiversionStn == srcStn && r.TargetReachIndex == targetReach);
            rules.Add(new ReturnFlowRule(srcStn, targetReach, rfNode.ReturnFraction, rfNode.ReturnLagDays));
        }

        foreach (var edge in network.Edges.Where(e => e.IsReturnFlowPath && e.ReturnFraction > 0.0 && e.LagDays > 0))
        {
            if (edge.FromNode is DiversionNode srcDiv && srcDiv.StationId > 0)
            {
                int targetReach = edge.ToNode.ReachIndex > 0 ? edge.ToNode.ReachIndex : 1;
                rules.RemoveAll(r => r.SourceDiversionStn == srcDiv.StationId && r.TargetReachIndex == targetReach);
                rules.Add(new ReturnFlowRule(srcDiv.StationId, targetReach, edge.ReturnFraction, edge.LagDays));
            }
        }
        return rules;
    }

    public static YearlyRunSummary? RunYear(
        BasinConfiguration basin,
        string dataDir,
        int year,
        ReconciliationMode mode = ReconciliationMode.NestedDownstream,
        int windowDays = 5,
        bool useLags = true, SlidingScaleConfig? slidingScale = null, string? rtsOverridePath = null, SolverMode solverMode = SolverMode.DirectPass, string? rentalLeasesPath = null,
        string? climateCsvPath = null, RiverNetwork? network = null, IReadOnlyList<WatermasterTransaction>? adjustments = null, List<WatermasterAuditEntry>? adjustmentAuditOut = null, Dictionary<(int StationId, int Tier), double>? carryForwardFromPreviousYear = null, IReadOnlyList<WaterRightChangeEvent>? waterRightChanges = null, List<WaterRight>? carryForwardRights = null, List<WaterRight>? endingRightsOut = null, List<WaterRightAuditEntry>? waterRightAuditOut = null, IReadOnlyList<StorageChangeEvent>? storageChanges = null, List<SpaceholderAccount>? carryForwardAccounts = null, List<SpaceholderAccount>? endingAccountsOut = null, ReachLossAllocationMode reachLossMode = ReachLossAllocationMode.NaturalFlowWriteOff, Action<DailyLedgerEntry>? onDaySolved = null)
    {
        var rtsTxt = (!string.IsNullOrWhiteSpace(rtsOverridePath) && File.Exists(rtsOverridePath)) ? File.ReadAllText(rtsOverridePath) : (FindAnyExtForYear(dataDir, year, "rts") ?? FindAnyExtFallback(dataDir, year, "rts"));
        var hstTxt = FindAnyExtForYear(dataDir, year, "hst");
        if (rtsTxt is null || hstTxt is null) return null;

        var alcTxt = (!hstTxt.Contains("R19") && !hstTxt.Contains("R20")) ? FindAnyExtForYear(dataDir, year, "alc") : null;
        if (alcTxt is not null) hstTxt += "\n" + alcTxt;

        List<WaterRight> rights; if (carryForwardRights is { Count: > 0 }) { rights = new List<WaterRight>(carryForwardRights); } else { var (consolidatedRights, _) = SlidingScaleWaterRightSplitter.ConsolidateAndVerifyFromRts(LegacyFortranParser.ParseRts(rtsTxt, basin.StationToReach)); rights = SlidingScaleWaterRightSplitter.ApplySlidingScale(consolidatedRights, slidingScale ?? SlidingScaleConfig.BoiseDefault(true)); }
        var (obsByDate, physByDate, _) = LegacyFortranParser.ParseHst(hstTxt, year, basin);
        var dates = obsByDate.Keys.Order().ToList();
        if (dates.Count == 0) return null;

        double initPhys = physByDate.GetValueOrDefault(dates.First());
        DateOnly peakDt = physByDate.Count > 0 ? physByDate.MaxBy(kv => kv.Value).Key : dates.Last();
        List<SpaceholderAccount> accounts; if (carryForwardAccounts is { Count: > 0 }) { accounts = carryForwardAccounts.Select(a => new SpaceholderAccount { Name = a.Name, Tier = a.Tier, ContractSpace = a.ContractSpace, Balance = a.Balance, ReachIndex = a.ReachIndex, StaticShrinkageRate = a.StaticShrinkageRate, IsStreamflowAcct = a.IsStreamflowAcct }).ToList(); } else { var initCarryover = carryForwardFromPreviousYear ?? LegacySpaceholderLoader.LoadInitialCarryoverFromStocry(dataDir, year); accounts = StorageAllocator.InitializeAccounts(basin, initPhys, initCarryover); }
        var stnToSub = basin.Spaceholders.ToDictionary(
            sh => sh.StationId,
            sh => sh.TierCapacitiesAf.Keys.Select(t => $"{sh.Name}__T{t}").ToList());

        var rentalMgr = RentalPoolManager.LoadFromFile(rentalLeasesPath);
        var rentalPools = new List<ReservoirStoragePool>();
        foreach (var tierGrp in accounts.GroupBy(a => a.Tier))
        {
            var pool = new ContractReservoirPool { Tier = tierGrp.Key, FillOrderRank = tierGrp.Key, PoolName = $"Tier_{tierGrp.Key}", PriorityDate = "Decreed" };
            foreach (var a in tierGrp)
                pool.SubAccounts.Add(new UserStorageSubAccount { SubAccountId = a.Name, UserName = a.Name.Split("__")[0], ReachIndex = a.ReachIndex, ContractSpace = a.ContractSpace, Balance = a.Balance, IsStreamflowAcct = a.IsStreamflowAcct, ParentPool = pool });
            rentalPools.Add(pool);
        }

        var router = new ChannelRouter(basin.Reaches, useLags);
        var returnCalc = new ReturnFlowCalculator(BuildEffectiveReturnFlowRules(basin, network));
        var ledger = new List<DailyLedgerEntry>();
        var lossHistory = new Queue<Dictionary<int, double>>();
        double prevPhys = initPhys, totNfAccrual = 0.0, totPassThrough = 0.0;
        int maxReach = Math.Max(1, basin.Reaches.Count);
        var cumulativeRightVolAf = new Dictionary<string, double>();
        var wmAudit = adjustmentAuditOut ?? new List<WatermasterAuditEntry>();
        var wmLeases = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in dates)
        {
            WaterRightChangeEngine.ApplyEventsForDate(rights, waterRightChanges, d, waterRightAuditOut);
            StorageHistoryTracker.ApplyEventsForDate(accounts, storageChanges, d);
            var obsList = obsByDate.GetValueOrDefault(d, new());
            double curPhys = physByDate.GetValueOrDefault(d);
            double deltaS = curPhys - prevPhys;
            prevPhys = curPhys;

            var returnsByReach = returnCalc.ComputeDailyReturnFlows(obsList);
            var adjustedObs = obsList.Select(o => o with { ReturnFlowsAf = returnsByReach.GetValueOrDefault(o.ReachIndex, o.ReturnFlowsAf) }).ToList();
            var reachBalances = ReachGainCalculator.ComputeAllReaches(basin.Reaches, adjustedObs, router);
            var reachGains = reachLossMode == ReachLossAllocationMode.Proportional ? reachBalances.ToDictionary(kv => kv.Key, kv => kv.Value.NaturalGainAf - kv.Value.ConveyanceLossAf) : reachBalances.ToDictionary(kv => kv.Key, kv => kv.Value.NaturalGainAf);

            var nfResult = solverMode == SolverMode.Iterative
                ? WaterRightAllocator.AllocateIterative(rights, adjustedObs, reachGains, returnCalc, maxReach, network: network, currentDate: d, cumulativeRightVolumeAf: cumulativeRightVolAf, basin: basin, reachLossMode: reachLossMode)
                : WaterRightAllocator.AllocateDailyNaturalFlow(rights, adjustedObs, reachGains, maxReach, network, currentDate: d, cumulativeRightVolumeAf: cumulativeRightVolAf, basin: basin, reachLossMode: reachLossMode);
            totNfAccrual += nfResult.ReservoirNaturalFlowAccrualAf;

            lossHistory.Enqueue(reachBalances.ToDictionary(kv => kv.Key, kv => kv.Value.ConveyanceLossAf));
            if (lossHistory.Count > windowDays) lossHistory.Dequeue();

            if (!string.IsNullOrWhiteSpace(rentalLeasesPath))
            {
                foreach (var a in accounts)
                    if (rentalPools.SelectMany(p => p.SubAccounts).FirstOrDefault(s => s.SubAccountId == a.Name) is { } sub) sub.Balance = a.Balance;
                rentalMgr.ApplyDailyLeases(d, rentalPools);
                rentalMgr.CloseExpiredLeases(d, rentalPools);
                foreach (var a in accounts)
                    if (rentalPools.SelectMany(p => p.SubAccounts).FirstOrDefault(s => s.SubAccountId == a.Name) is { } sub) a.Balance = sub.Balance;
                if (rentalPools.OfType<RentalPoolStorageAccount>().FirstOrDefault() is { } rp)
                {
                    foreach (var rSub in rp.SubAccounts)
                    {
                        var ex = accounts.FirstOrDefault(a => a.Name == rSub.SubAccountId);
                        if (ex is null)
                        {
                            accounts.Add(new SpaceholderAccount { Name = rSub.SubAccountId, Tier = 4, ContractSpace = rSub.ContractSpace, Balance = rSub.Balance, ReachIndex = rSub.ReachIndex, IsStreamflowAcct = rSub.IsStreamflowAcct });
                            if (!stnToSub.TryGetValue(rSub.StationId, out var l)) stnToSub[rSub.StationId] = l = new();
                            l.Add(rSub.SubAccountId);
                        }
                        else ex.Balance = rSub.Balance;
                    }
                }
            }

            totNfAccrual += StorageAllocator.StepDailyStorage(
                basin, accounts, stnToSub, obsList, nfResult, d, curPhys, deltaS, lossHistory, mode, peakDt);
            if (adjustments is { Count: > 0 }) WatermasterLedgerEngine.ApplyTransactionsForDate(accounts, adjustments, d, wmAudit, wmLeases);

            double netPass = Math.Max(0.0, nfResult.PassThroughAtOutletAf);
            totPassThrough += netPass;

            var dayDivs = new Dictionary<int, double>();
            var dayFlows = new Dictionary<int, double>();
            foreach (var o in obsList)
            {
                dayFlows[o.ReachIndex] = Math.Round(o.DownstreamGageAf, 1);
                foreach (var (cname, val) in o.MeasuredDiversionsAf)
                    if (cname.StartsWith("STN_") && int.TryParse(cname.AsSpan(4), out int stn))
                        dayDivs[stn] = Math.Round(dayDivs.GetValueOrDefault(stn) + val, 1);
            }
            var dayNf = nfResult.AllocatedByStationAf.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1));
            int outletReach = basin.Reaches.Count > 0 ? basin.Reaches.Max(r => r.ReachIndex) : 1;
            double hwIn = adjustedObs.Where(o => o.ReachIndex == 1).Sum(o => o.UpstreamGageAf);
            double retIn = adjustedObs.Sum(o => o.ReturnFlowsAf);
            double measDiv = dayDivs.Values.Sum();
            double rawOutletOut = adjustedObs.Where(o => o.ReachIndex == outletReach).Sum(o => o.DownstreamGageAf); double outletOut = rawOutletOut > 0.0 ? rawOutletOut : netPass;
            double basinNetResidual = outletOut - hwIn + measDiv - retIn + deltaS;
            double natGain = Math.Max(0.0, basinNetResidual);
            double convLoss = Math.Max(0.0, -basinNetResidual);
            double storageDrawDiv = Math.Min(Math.Max(0.0, measDiv - dayNf.Values.Sum()), Math.Max(0.0, -deltaS));
            double allocDiv = dayNf.Values.Sum() + storageDrawDiv;
            double flRel = Math.Round(StorageAllocator.LastFloodReleaseAf, 1);
            double totIn = hwIn + natGain + retIn;
            double obsOut = measDiv + outletOut + convLoss;
            double accOut = allocDiv + netPass + flRel + convLoss + (rawOutletOut > 0.0 ? Math.Max(0.0, deltaS) : 0.0);
            var mb = new BasinDailyMassBalance(Math.Round(hwIn, 1), Math.Round(natGain, 1), Math.Round(retIn, 1), Math.Round(measDiv, 1), Math.Round(allocDiv, 1), Math.Round(netPass, 1), flRel, Math.Round(convLoss, 1), Math.Round(deltaS, 1), Math.Round(obsOut + deltaS - totIn, 1), Math.Round(accOut + deltaS - totIn, 1));
            var dayEntry = new DailyLedgerEntry(d, curPhys, netPass, flRel,
                accounts.ToDictionary(a => a.Name, a => Math.Round(a.Balance, 1)),
                dayDivs, dayNf, dayFlows, nfResult.BranchNaturalFlowRoutedAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)), nfResult.EdgeNaturalFlowLossAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)), nfResult.EdgeStoredFlowLossAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)), mb);
            ledger.Add(dayEntry);
            onDaySolved?.Invoke(dayEntry);
        }

        if (adjustments is { Count: > 0 }) WatermasterLedgerEngine.RevertUnusedLeasesAtSeasonEnd(accounts, dates.Last(), wmLeases, wmAudit);
        var peak = ledger.MaxBy(x => x.PhysStorageAf)!;
        var end = ledger.Last();
        var userEnd = end.Balances.GroupBy(kv => kv.Key.Split("__").First())
            .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Value), 1));

        if (endingRightsOut is not null) { endingRightsOut.Clear(); endingRightsOut.AddRange(rights); } if (endingAccountsOut is not null) { endingAccountsOut.Clear(); endingAccountsOut.AddRange(accounts); }
        return new YearlyRunSummary(
            year, dates.Count, dates.First(), end.Date, peak.Date,
            Math.Round(peak.PhysStorageAf, 1), Math.Round(totNfAccrual, 1),
            Math.Round(totPassThrough, 1), Math.Round(end.PhysStorageAf, 1), userEnd, ledger);
    }

    private static string? FindAnyExtForYear(string baseDir, int year, string ext)
    {
        var yf = Path.Combine(baseDir, year.ToString("D4"));
        return Directory.Exists(yf) ? LegacyBasinBuilder.EnumerateLegacyFiles(yf, ext).Select(x => x.Content).FirstOrDefault() : null;
    }

    private static string? FindAnyExtFallback(string baseDir, int year, string ext)
    {
        for (int off = 1; off <= 10; off++)
        {
            var t = FindAnyExtForYear(baseDir, year - off, ext) ?? FindAnyExtForYear(baseDir, year + off, ext);
            if (t is not null) return t;
        }
        return null;
    }

    public static Dictionary<(int StationId, int Tier), double> ExtractCarryoverMap(YearlyRunSummary summary)
    {
        var map = new Dictionary<(int StationId, int Tier), double>();
        foreach (var (acctName, bal) in summary.EndingUserBalances)
        {
            if (bal <= 0.0 || !acctName.StartsWith("USER_", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = acctName.Split("__T");
            if (parts.Length == 2 && int.TryParse(parts[0].AsSpan(5), out int stn) && int.TryParse(parts[1], out int tier))
                map[(stn, tier)] = bal;
        }
        return map;
    }
}





