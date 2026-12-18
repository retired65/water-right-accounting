using System.Globalization;
using System.Data.OleDb;
using Idwr.WaterAccounting.Core.Accounting;
namespace Idwr.WaterAccounting.Core;

public static class UnifiedAccountingEngine
{
    /// <summary>Boise EAGLE IS CANALS rollup account (BOISTO IEG).</summary>
    private const int EagleIslandCanalsStn = 99999100;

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

    /// <summary>Per reach, the gaged inflow that is natural flow entering the lumped model: the full upstream inflow of a headwater reach
    /// (no reach drains into its upstream gage), otherwise only the tributary inflow gages (upstream inflow minus the feeding reach's outflow).</summary>
    public static Dictionary<int, double> ComputeGagedNaturalInflows(BasinConfiguration basin, IReadOnlyList<DailyReachObservation> obs)
    {
        var result = new Dictionary<int, double>();
        var obsByReach = obs.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.First());
        foreach (var rDef in basin.Reaches)
        {
            if (!obsByReach.TryGetValue(rDef.ReachIndex, out var o)) continue;
            double inflow;
            if (basin.ReachTopology == "graph")
            {
                // graph-derived reaches: every inflow gage that ends an upstream reach is already natural flow of that reach
                var inGages = new HashSet<int>(rDef.TributaryInflowStns ?? new List<int>()) { rDef.UpstreamGageStn };
                var feeders = basin.Reaches.Where(p => p.ReachIndex != rDef.ReachIndex && (inGages.Contains(p.DownstreamGageStn) || p.CoOutflowStns?.Any(inGages.Contains) == true)).ToList();
                // every inflow gage ends an upstream reach: nothing is a headwater inflow. (Subtracting the feeders' outflow, read on their
                // own outlet-time day, from this reach's lagged inflow left a one-day hydrograph difference that the clip turned into a
                // positive bias: +300..700 cfs at Idaho Falls-Shelley on the April rise.)
                if (inGages.All(g => g <= 0 || feeders.Any(p => p.DownstreamGageStn == g || p.CoOutflowStns?.Contains(g) == true))) continue;
                double fed = feeders.Sum(p => obsByReach.TryGetValue(p.ReachIndex, out var po) ? po.DownstreamGageAf : 0.0);
                inflow = Math.Max(0.0, o.UpstreamGageAf - fed);
            }
            else
            {
                var feeder = basin.Reaches.FirstOrDefault(p => p.ReachIndex != rDef.ReachIndex && p.DownstreamGageStn == rDef.UpstreamGageStn);
                inflow = feeder is null ? o.UpstreamGageAf
                    : Math.Max(0.0, o.UpstreamGageAf - (obsByReach.TryGetValue(feeder.ReachIndex, out var fo) ? fo.DownstreamGageAf : 0.0));
            }
            if (inflow > 0.0) result[rDef.ReachIndex] = inflow;
        }
        return result;
    }

    /// <summary>Network-mode canal deliveries (<see cref="BasinConfiguration.CanalDeliveries"/>): credits added to a station's supply not drawn
    /// from storage, so its storage use = diversion - natural flow - credit (the legacy RD reduction; reported with the natural flow, as
    /// SNKWRAPC's DM = DIV - RD includes it).</summary>
    public static void ApplyCanalDeliveryCredits(BasinConfiguration basin, IReadOnlyList<DailyReachObservation> obs, Dictionary<int, double> supplyByStation, IReadOnlyDictionary<int, double>? canalLossAf = null)
    {
        var flow = new Dictionary<int, double>(); var div = new Dictionary<int, double>();
        foreach (var (k, v) in obs.SelectMany(o => o.MeasuredDiversionsAf))
        {
            if (k.StartsWith("FLOW_") && int.TryParse(k.AsSpan(5), out int fs)) flow[fs] = flow.GetValueOrDefault(fs) + v;
            else if (k.StartsWith("STN_") && int.TryParse(k.AsSpan(4), out int ds)) div[ds] = div.GetValueOrDefault(ds) + v;
        }
        double Unmet(int s) => Math.Max(0.0, div.GetValueOrDefault(s) - supplyByStation.GetValueOrDefault(s));
        foreach (var rule in basin.CanalDeliveries)
        {
            // delivered water less its share of the loss in the losing reach it enters
            double delivered = rule.DeliveredAt.Sum(s => Math.Max(0.0, flow.GetValueOrDefault(s) - (canalLossAf?.GetValueOrDefault(s) ?? 0.0)));
            if (rule.Mode.Equals("CreditReceivers", StringComparison.OrdinalIgnoreCase))
            {
                foreach (int r in rule.Receivers)
                {
                    if (delivered <= 0.0) break;
                    double c = Math.Min(delivered, Unmet(r));
                    if (c <= 0.0) continue;
                    supplyByStation[r] = supplyByStation.GetValueOrDefault(r) + c;
                    delivered -= c;
                }
            }
            else
            {
                double branched = rule.BranchedAboveGage is int g ? Math.Max(0.0, div.GetValueOrDefault(rule.HeadStation) - flow.GetValueOrDefault(g)) : 0.0;
                double c = Math.Min(delivered + branched, Unmet(rule.HeadStation));
                if (c > 0.0) supplyByStation[rule.HeadStation] = supplyByStation.GetValueOrDefault(rule.HeadStation) + c;
            }
        }
    }

    /// <summary>Network-mode headgate splits (<see cref="BasinConfiguration.DiversionSplits"/>), applied after the day's allocation: the head's
    /// measured diversion and natural flow are divided between the capped part (head station) and the split part, and the rights' volume
    /// counters are reset to the split (the capped part's counted at its volume gage less the split part's delivery).</summary>
    public static void ApplyDiversionSplits(BasinConfiguration basin, IReadOnlyList<WaterRight> rights, IReadOnlyList<DailyReachObservation> obs,
        Dictionary<int, double> natByStation, IReadOnlyDictionary<string, double> cumBefore, Dictionary<string, double> cum, DateOnly day)
    {
        const double C = LegacyFortranParser.CfsToAf;
        var lagByReach = basin.Reaches.ToDictionary(r => r.ReachIndex, r => r.OutletLagDays);
        foreach (var sp in basin.DiversionSplits)
        {
            string hk = $"STN_{sp.HeadStation}", sk = $"STN_{sp.SplitStation}";
            double div = obs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == hk).Sum(kv => kv.Value);
            if (div <= 0.0) continue;
            int lag = lagByReach.GetValueOrDefault(basin.StationToReach.GetValueOrDefault(sp.HeadStation));
            bool IsCapped(WaterRight w) => sp.CappedRights.Any(s =>
            {
                var p = s.Split(':');
                return p.Length == 2 && DateOnly.TryParse(p[0], CultureInfo.InvariantCulture, out var pd) && pd == w.PriorityDate
                    && double.TryParse(p[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double cfs) && Math.Abs(cfs - w.MaxRateCfs) < 0.01;
            });
            var head = rights.Where(w => w.OwnerName == hk && !w.IsStorageRight && w.IsActiveOnDate(day.AddDays(-lag)))
                .OrderBy(w => w.PriorityDate).ThenBy(w => IsCapped(w) ? 1 : 0).ToList();
            // natural flow to the head's rights in priority order, the split part's first at an equal priority
            double rest = natByStation.GetValueOrDefault(sp.HeadStation), nSplit = 0.0, nCap = 0.0;
            var take = new Dictionary<WaterRight, double>(ReferenceEqualityComparer.Instance);
            foreach (var w in head)
            {
                double t = Math.Min(rest, Math.Min(w.MaxRateCfs * C, WaterRightAllocator.RemainingSeasonalCapAf(w, cumBefore)));
                if (t <= 0.0) continue;
                take[w] = t; rest -= t;
                if (IsCapped(w)) nCap += t; else nSplit += t;
            }
            nSplit += Math.Max(0.0, rest);
            // the capped part takes the next CapCfs of the diversion; when its rights have reached their volume, the split part takes it all
            bool capOpen = head.Any(w => IsCapped(w) && WaterRightAllocator.RemainingSeasonalCapAf(w, cumBefore) > 0.5);
            double capDiv = capOpen ? Math.Min(sp.CapCfs * C, Math.Max(0.0, div - nSplit)) : 0.0;
            if (!capOpen) { nSplit += nCap; nCap = 0.0; }
            nCap = Math.Min(nCap, capDiv);
            double splitDiv = div - capDiv;
            bool placed = false;
            foreach (var o in obs)
                if (o.MeasuredDiversionsAf.ContainsKey(hk))
                {
                    o.MeasuredDiversionsAf[hk] = placed ? 0.0 : capDiv;
                    if (!placed) o.MeasuredDiversionsAf[sk] = o.MeasuredDiversionsAf.GetValueOrDefault(sk) + splitDiv;
                    placed = true;
                }
            natByStation[sp.HeadStation] = nCap;
            natByStation[sp.SplitStation] = natByStation.GetValueOrDefault(sp.SplitStation) + Math.Min(nSplit, splitDiv);
            // volume counters: the split part's rights count their natural flow; the capped part's count at the volume gage less the split
            // part's delivery (the Tribal volume at the Drop), or its natural flow without a gage
            double gageAf = sp.CappedVolumeGage is int vg ? obs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"FLOW_{vg}").Sum(kv => kv.Value) : 0.0;
            double capVol = sp.CappedVolumeGage is int ? Math.Max(0.0, gageAf - splitDiv) : nCap;
            foreach (var w in head)
            {
                if (WaterRightAllocator.SeasonalCapKey(w) is not string key) continue;
                double add = IsCapped(w) ? (capOpen ? Math.Min(capVol, WaterRightAllocator.RemainingSeasonalCapAf(w, cumBefore)) : 0.0) : take.GetValueOrDefault(w);
                if (IsCapped(w)) capVol -= add;
                cum[key] = cumBefore.GetValueOrDefault(key) + add;
            }
        }
    }

    /// <summary>HST-format lines (station, record type, year, day of year, cfs) for the basin's supplemental station records, covering
    /// the accounting year with a month on either side (the history files run past the year's ends).</summary>
    internal static string SupplementalHstRecords(BasinConfiguration basin, int year)
    {
        int m = basin.AccountingYearStartMonth;
        var start = new DateOnly(m > 1 ? year - 1 : year, m, 1).AddMonths(-1);
        var end = start.AddMonths(14);
        var sb = new System.Text.StringBuilder(Environment.NewLine);
        foreach (var grp in basin.SupplementalStationRecords.GroupBy(r => r.File))
        {
            string path = Path.IsPathRooted(grp.Key) ? grp.Key : Path.Combine(basin.BasinDirectory ?? Path.Combine("basins", basin.BasinId), grp.Key);
            if (!File.Exists(path)) { Console.WriteLine($"  supplemental records: {path} not found"); continue; }
            var lines = File.ReadAllLines(path);
            var head = lines[0].Split(',');
            int cDate = Array.FindIndex(head, h => h.Trim().Equals("Date", StringComparison.OrdinalIgnoreCase));
            int n = 0;
            foreach (var rec in grp)
            {
                int c = Array.FindIndex(head, h => h.Trim().Equals(rec.Column, StringComparison.OrdinalIgnoreCase));
                if (c < 0 || cDate < 0) { Console.WriteLine($"  supplemental records: column {rec.Column} not in {path}"); continue; }
                foreach (var line in lines.Skip(1))
                {
                    var f = line.Split(',');
                    if (f.Length <= c || !DateOnly.TryParse(f[cDate], out var d) || d < start || d > end) continue;
                    if (!double.TryParse(f[c], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double q)) continue;
                    sb.Append($"{rec.Station:D8}{rec.RecordType}{d.Year:D4}{d.DayOfYear:D3}{q.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),7}").AppendLine(); n++;
                }
            }
            Console.WriteLine($"  supplemental records: {n} days from {Path.GetFileName(path)}");
        }
        return sb.ToString();
    }

    public static YearlyRunSummary? RunYear(
        BasinConfiguration basin,
        string dataDir,
        int year,
        ReconciliationMode mode = ReconciliationMode.NestedDownstream,
        int windowDays = 5,
        bool useLags = true, SlidingScaleConfig? slidingScale = null, string? rtsOverridePath = null, SolverMode solverMode = SolverMode.DirectPass, string? rentalLeasesPath = null,
        string? climateCsvPath = null, RiverNetwork? network = null, IReadOnlyList<WatermasterTransaction>? adjustments = null, List<WatermasterAuditEntry>? adjustmentAuditOut = null, Dictionary<(int StationId, int Tier), double>? carryForwardFromPreviousYear = null, IReadOnlyList<WaterRightChangeEvent>? waterRightChanges = null, List<WaterRight>? carryForwardRights = null, List<WaterRight>? endingRightsOut = null, List<WaterRightAuditEntry>? waterRightAuditOut = null, IReadOnlyList<StorageChangeEvent>? storageChanges = null, List<SpaceholderAccount>? carryForwardAccounts = null, List<SpaceholderAccount>? endingAccountsOut = null, ReachLossAllocationMode reachLossMode = ReachLossAllocationMode.NaturalFlowWriteOff, Action<DailyLedgerEntry>? onDaySolved = null, List<InstreamDay>? instreamReportOut = null)
    {
        // Legacy mode by a ported legacy program (WD01 SNKWRAPC): reproduce the historical Fortran output; a GIS network selects network mode.
        if (network is null && string.Equals(basin.LegacyProgram, "SNKWRA", StringComparison.OrdinalIgnoreCase))
            return LegacySnkwraModel.RunAsEngineYear(basin, dataDir, year, onDaySolved);
        var rtsTxt = (!string.IsNullOrWhiteSpace(rtsOverridePath) && File.Exists(rtsOverridePath)) ? File.ReadAllText(rtsOverridePath) : (FindAnyExtForYear(dataDir, year, "rts") ?? FindAnyExtFallback(dataDir, year, "rts"));
        var hstTxt = FindAnyExtForYear(dataDir, year, "hst");
        if (rtsTxt is null || hstTxt is null) return null;

        if (network is not null && basin.SupplementalStationRecords.Count > 0) hstTxt += SupplementalHstRecords(basin, year);
        var alcTxt = (!hstTxt.Contains("R19") && !hstTxt.Contains("R20")) ? FindAnyExtForYear(dataDir, year, "alc") : null;
        if (alcTxt is not null) hstTxt += "\n" + alcTxt;

        List<WaterRight> rights; if (carryForwardRights is { Count: > 0 }) { rights = new List<WaterRight>(carryForwardRights); } else { var parsedRights = LegacyFortranParser.ParseRts(rtsTxt, basin.StationToReach, basin.UseLegacyBoiseFillCounters ? LegacySpaceholderLoader.LoadStorageRightCapsFromFortran(dataDir, year) : LegacySpaceholderLoader.LoadSnakeStorageRightCaps(dataDir, year), decreeOrder: basin.SlidingScaleDecreeOrder); if (basin.SlidingScaleDecreeOrder) rights = parsedRights; /* the file is already split, in BOIWRA's order */ else { var (consolidatedRights, _) = SlidingScaleWaterRightSplitter.ConsolidateAndVerifyFromRts(parsedRights); rights = SlidingScaleWaterRightSplitter.ApplySlidingScale(consolidatedRights, slidingScale ?? SlidingScaleConfig.BoiseDefault(true)); } }
        // rights filed at the wrong station in the legacy file (network mode): moved to the diversion that holds them
        if (basin.ReachTopology == "graph" && basin.RightStationOverrides.Count > 0)
            rights = rights.Select(w => basin.RightStationOverrides.FirstOrDefault(o => !w.IsStorageRight && w.OwnerName == $"STN_{o.FromStation}" && w.PriorityDate.ToString("yyyy-MM-dd") == o.PriorityDate) is { } o
                ? w with { OwnerName = $"STN_{o.ToStation}", ReachIndex = basin.StationToReach.GetValueOrDefault(o.ToStation, w.ReachIndex), MaxRateCfs = o.RateCfs > 0.0 ? o.RateCfs : w.MaxRateCfs }
                : w).ToList();
        if (basin.ReachTopology == "graph" && basin.CombinedGroupsDissolved.Count > 0)
        {
            var gone = basin.CombinedGroups.Where(g => basin.CombinedGroupsDissolved.Contains(g.GroupNum)).Select(g => g.StationId).ToHashSet();
            basin.CombinedGroups = basin.CombinedGroups.Where(g => !basin.CombinedGroupsDissolved.Contains(g.GroupNum)).ToList();
            foreach (int st in gone) basin.CanalRollups.Remove(st);
        }
        if (basin.ReachTopology == "graph" && !string.IsNullOrWhiteSpace(basin.IdwrRightsTable))
            rights = IdwrRightsTable.Apply(basin, rights);
        else IdwrRightsTable.Reset();
        if (basin.ReachTopology == "graph" && !string.IsNullOrWhiteSpace(basin.RightsLedgerEvents))
            rights = RightsLedger.ApplyDocumentedEvents(basin, rights, year);
        var (obsByDate, physByDate, _) = LegacyFortranParser.ParseHst(hstTxt, year, basin);
        var resContentsByDate = LegacyFortranParser.LastReservoirContents;
        var dates = obsByDate.Keys.Order().ToList();
        // Network mode on a SNKWRA basin: reservoir evaporation as SNKWRAPC computes it (pan and precipitation on the reservoir records, the
        // IND area curves), added to the reservoir reach's storage change like the legacy reach gain (G = AF + dS + EVAP - ...). The HST
        // E records are exchange wells there, not evaporation, so without it every reservoir reach lost its evaporation.
        Dictionary<DateOnly, double>? afEtph = null;
        if (network is not null && string.Equals(basin.ReservoirEvaporationFrom, "SNKWRA", StringComparison.OrdinalIgnoreCase)
            && LegacySnkwraModel.ReservoirEvaporation(basin, dataDir, year) is { } snkEv)
        {
            afEtph = snkEv.AfEtphCfs;
            var resReach = basin.Reaches.Where(r => r.ReservoirStn is int).GroupBy(r => r.ReservoirStn!.Value).ToDictionary(g => g.Key, g => g.First().ReachIndex);
            foreach (var ((stn, date), af) in snkEv.EvapAf)
                if (resReach.TryGetValue(stn, out int rr) && obsByDate.TryGetValue(date, out var ol))
                    for (int i = 0; i < ol.Count; i++)
                        if (ol[i].ReachIndex == rr) { ol[i] = ol[i] with { DeltaReservoirStorageAf = ol[i].DeltaReservoirStorageAf + af }; break; }
        }
        // Outlet time (graph reaches with travel times): natural flow accumulates down the tree on the same day, so each reach's
        // observations (gages, diversions, reservoir change) for outlet day d are those of day d - its travel time to the outlet, as
        // SNKWRAPC reads every reach in Milner time. Without it the natural flow at the outlet leads the river by the travel time.
        if (basin.ReachTopology == "graph" && basin.Reaches.Any(r => r.OutletLagDays > 0) && dates.Count > 0)
        {
            var outletLag = basin.Reaches.ToDictionary(r => r.ReachIndex, r => r.OutletLagDays);
            var byDateReach = obsByDate.ToDictionary(kv => kv.Key, kv => kv.Value.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.ToList()));
            DateOnly first = dates[0];
            var shifted = new Dictionary<DateOnly, List<DailyReachObservation>>();
            foreach (var d in dates)
            {
                var list = new List<DailyReachObservation>();
                foreach (var (r, _) in byDateReach[d])
                {
                    var src = d.AddDays(-outletLag.GetValueOrDefault(r));
                    if (src < first) src = first;
                    if (byDateReach.TryGetValue(src, out var sr) && sr.TryGetValue(r, out var obs)) list.AddRange(obs.Select(o => o with { Date = d }));
                }
                shifted[d] = list;
            }
            obsByDate = shifted;
        }
        // warm-up days (network mode) feed the outlet-time shift above and the gain averages below, but the year is accounted from its start
        int acctStartMonth = Math.Clamp(basin.AccountingYearStartMonth, 1, 12);
        var accountStart = new DateOnly(acctStartMonth >= 10 ? year - 1 : year, acctStartMonth, 1);
        var warmupDates = dates.Where(x => x < accountStart).ToList();
        dates = dates.Where(x => x >= accountStart).ToList();
        if (dates.Count < 30) return null;

        double initPhys = physByDate.GetValueOrDefault(dates.First());
        DateOnly peakDt = physByDate.Count > 0 ? physByDate.MaxBy(kv => kv.Value).Key : dates.Last();
        List<SpaceholderAccount> accounts; if (carryForwardAccounts is { Count: > 0 }) { accounts = carryForwardAccounts.Select(a => new SpaceholderAccount { Name = a.Name, Tier = a.Tier, ContractSpace = a.ContractSpace, Balance = a.Balance, ReachIndex = a.ReachIndex, StaticShrinkageRate = a.StaticShrinkageRate, IsStreamflowAcct = a.IsStreamflowAcct }).ToList(); } else { var initCarryover = carryForwardFromPreviousYear ?? LegacySpaceholderLoader.LoadInitialCarryoverFromStocry(dataDir, year); accounts = StorageAllocator.InitializeAccounts(basin, initPhys, initCarryover); }
        // Combined-group storage (network mode): a member's space is either folded into its lead's account (the Fortran's practice: member
        // allocation 0, space in the lead's) or, for a member that holds its own allocation, filled and charged on its own. Otherwise a
        // member account fills and is never drawn (a dead end).
        var ownAcctMembers = new HashSet<int>(basin.CombinedStorageOwnAccountMembers);
        if (basin.ReachTopology == "graph")
            foreach (int m in ownAcctMembers) basin.CanalRollups.Remove(m);
        void FoldMemberAccounts()
        {
            if (basin.ReachTopology != "graph" || basin.CombinedGroups.Count == 0 || Environment.GetEnvironmentVariable("IDWR_NOFOLD") == "1") return;
            foreach (var (mem, lead) in basin.CanalRollups)
            {
                if (ownAcctMembers.Contains(mem) || !basin.CombinedGroups.Any(g => g.StationId == mem)) continue;
                foreach (var ma in accounts.Where(x => x.Name.StartsWith($"USER_{mem}__", StringComparison.Ordinal) && (x.ContractSpace > 0.0 || x.Balance > 0.0)).ToList())
                {
                    string ln = $"USER_{lead}__T{ma.Tier}";
                    var la = accounts.FirstOrDefault(x => x.Name == ln);
                    if (la is null) { la = new SpaceholderAccount { Name = ln, Tier = ma.Tier, ContractSpace = 0.0, Balance = 0.0, ReachIndex = ma.ReachIndex, StaticShrinkageRate = ma.StaticShrinkageRate }; accounts.Add(la); }
                    la.ContractSpace += ma.ContractSpace; la.Balance += ma.Balance; la.FloodDebitAf += ma.FloodDebitAf;
                    ma.ContractSpace = 0.0; ma.Balance = 0.0; ma.FloodDebitAf = 0.0;
                }
            }
        }
        FoldMemberAccounts();
        var stnToSub = basin.Spaceholders.ToDictionary(
            sh => sh.StationId,
            sh => sh.TierCapacitiesAf.Keys.Select(t => $"{sh.Name}__T{t}").ToList());

        var tierYield = LegacySpaceholderLoader.LoadReservoirYieldFactors(dataDir, year);
        var storageUseStart = basin.UseLegacyBoiseFillCounters ? LegacySpaceholderLoader.LoadStorageUseResetDate(dataDir, year) : null;
        if (basin.UseLegacyBoiseFillCounters)
        {
            // BOISTO rolls the 'E'-flagged canals' use into EAGLE IS CANALS; the flagged set is read from the year's carryover file. Years
            // without the account (WY2010+, canals hold their own accounts) get no Eagle Island rollup at all.
            foreach (var k in basin.CanalRollups.Where(kv => kv.Value == EagleIslandCanalsStn).Select(kv => kv.Key).ToList()) basin.CanalRollups.Remove(k);
            if (basin.Spaceholders.Any(s => s.StationId == EagleIslandCanalsStn))
                foreach (var stn in LegacySpaceholderLoader.LoadEagleIslandStations(dataDir, year))
                if (!basin.Spaceholders.Any(s => s.StationId == stn)) basin.CanalRollups[stn] = EagleIslandCanalsStn;
        }
        double opLossFactor = (basin.UseLegacyBoiseFillCounters ? LegacySpaceholderLoader.LoadOperationalLossFactor(dataDir, year) : null) ?? 0.96433;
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
        var streamReturnNatFrac = basin.CanalStreamReturns.ToDictionary(c => c.CanalEnd, _ => 1.0);   // heads' natural share, previous day
        var conveyedStreamNat = new Dictionary<int, double>();   // conveyed-to diversions' own stream natural flow, previous day
        int maxReach = Math.Max(1, basin.Reaches.Count);
        var cumulativeRightVolAf = new Dictionary<string, double>();
        StorageAllocator.ResetPreAllocationDraws();
        // BOISTO applies STORPT Table 4 transfers / rental pool after evaporation and before operational loss, so hold them for the allocation day.
        var deferredTransfers = basin.UseLegacyBoiseFillCounters && storageChanges is { Count: > 0 }
            ? storageChanges.Where(e => e.ChangeType == StorageChangeType.StorageTransfer && e.Notes?.Contains("STORPT Table 4", StringComparison.OrdinalIgnoreCase) == true).ToList()
            : new List<StorageChangeEvent>();
        var dailyStorageChanges = deferredTransfers.Count > 0 ? storageChanges!.Except(deferredTransfers).ToList() : storageChanges;
        var restartCounters = basin.UseLegacyBoiseFillCounters ? LegacySpaceholderLoader.LoadRestartFillCounters(dataDir, year) : new Dictionary<int, double>();
        var finalFills = basin.UseLegacyBoiseFillCounters ? LegacySpaceholderLoader.ReadStorptTable1(dataDir, year) : new Dictionary<int, (double Space, double Fill, double Evap)>();
        var gainHistory = new Dictionary<int, Queue<double>>();
        Dictionary<(DateOnly, int), double>? gainOverride = null;
        if (Environment.GetEnvironmentVariable("IDWR_GAIN_OVERRIDE") is string gop && File.Exists(gop))
        {
            gainOverride = new();
            foreach (var gl in File.ReadLines(gop).Skip(1))
            {
                var gp = gl.Split(',');
                if (gp.Length >= 3 && DateOnly.TryParse(gp[0], out var gd) && int.TryParse(gp[1], out int gri) && double.TryParse(gp[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double gv))
                    gainOverride[(gd, gri)] = gv;
            }
            Console.WriteLine($"  gain override: {gainOverride.Count} reach-days from {gop}");
        }
        var gainModelDrift = new Dictionary<int, double>();
        bool boiseFill = basin.UseLegacyBoiseFillCounters;
        double lpRightCapAf = rights.Where(r => r.IsStorageRight && r.RightTypeCode == 4).Select(r => r.MaxVolumeAf).DefaultIfEmpty(double.PositiveInfinity).Min();
        if (!boiseFill && LegacySpaceholderLoader.LoadSnakeStorageRightCaps(dataDir, year) is { } snkCaps)
        {
            // WD01: storage-right fill counters start from the Nov 1 reset file's fill since Sep 15
            var fill0 = LegacySpaceholderLoader.LoadSnakeInitialFillCounters(dataDir, year, snkCaps.Length);
            // no Nov 1 SNKSYS file archived (WY2010): the starting fill the legacy run used, from its run spec (backed out of SNKWRA.NAL)
            if (fill0.Count == 0 && string.Equals(basin.ReservoirEvaporationFrom ?? basin.LegacyProgram, "SNKWRA", StringComparison.OrdinalIgnoreCase)
                && LegacySnkwraModel.InitialFillCounters(basin, dataDir, year) is { } portFill) fill0 = portFill;
            foreach (var (jr, af) in fill0)
                cumulativeRightVolAf[$"RES_JR_{jr}"] = af;
        }
        if (boiseFill)
        {
            var startCounters = LegacySpaceholderLoader.LoadInitialRightFillCounters(dataDir, year);
            foreach (var (jr, af) in startCounters)
                cumulativeRightVolAf[$"RES_JR_{jr}"] = af;
            // The starting counter (BRST) includes fill stored since the Aug 15 reset (late fill) on top of carryover. BOISTO allots each
            // reservoir's FILL = final BRST, so that late fill belongs to this year's accounts: credit counter − tier balance pro rata by space,
            // taking it from the uncontracted pool so physical storage is unchanged.
            if (carryForwardAccounts is not { Count: > 0 })
                foreach (var (tier, codes) in StorageAllocator.TierRightCodes)
                {
                    var tierAccts = accounts.Where(a => a.Tier == tier).ToList();
                    double credit = codes.Sum(c => startCounters.GetValueOrDefault(c)) - tierAccts.Sum(a => a.Balance);
                    if (credit <= 0.5 || tierAccts.Count == 0) continue;
                    double placed = StorageAllocator.FillTierProRataBySpace(tierAccts, credit);
                    if (accounts.FirstOrDefault(a => a.Name == "UNCONTRACTED_SYSTEM__T99") is { } unc) unc.Balance = Math.Max(0.0, unc.Balance - placed);
                }
        }
        var wmAudit = adjustmentAuditOut ?? new List<WatermasterAuditEntry>();
        var wmLeases = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        Dictionary<int, int>? instreamStations = null;
        foreach (var d in warmupDates.Concat(dates))
        {
            bool warmup = d < accountStart;
            if (!warmup) WaterRightChangeEngine.ApplyEventsForDate(rights, waterRightChanges, d, waterRightAuditOut);
            if (!warmup) StorageHistoryTracker.ApplyEventsForDate(accounts, dailyStorageChanges, d); FoldMemberAccounts(); foreach (var a in accounts) if (a.Name.StartsWith("USER_") && int.TryParse(a.Name.Split("__")[0].AsSpan(5), out int aStn)) { if (!stnToSub.TryGetValue(aStn, out var sl)) stnToSub[aStn] = sl = new(); if (!sl.Contains(a.Name)) sl.Add(a.Name); }
            var obsList = obsByDate.GetValueOrDefault(d, new());
            double curPhys = physByDate.GetValueOrDefault(d);
            double deltaS = curPhys - prevPhys;
            prevPhys = curPhys;

            var returnsByReach = returnCalc.ComputeDailyReturnFlows(obsList);
            var adjustedObs = obsList.Select(o => o with { ReturnFlowsAf = returnsByReach.GetValueOrDefault(o.ReachIndex, o.ReturnFlowsAf) }).ToList();
            var reachBalances = ReachGainCalculator.ComputeAllReaches(basin.Reaches, adjustedObs, router);
            // BOIWRA carries signed reach gains (a losing reach reduces natural flow downstream); the default write-off mode clips losses to zero.
            // Graph-derived reaches average the signed daily residual (as SNKWRAPC 25-1 averages G before allocating); the write-off of a
            // losing reach, unless the basin carries signed gains, is applied to the averaged gain below rather than to each day's.
            bool graphReaches = basin.ReachTopology == "graph";
            var reachGains = (reachLossMode == ReachLossAllocationMode.Proportional || basin.SignedReachGains || graphReaches) ? reachBalances.ToDictionary(kv => kv.Key, kv => kv.Value.NaturalGainAf - kv.Value.ConveyanceLossAf) : reachBalances.ToDictionary(kv => kv.Key, kv => kv.Value.NaturalGainAf);
            // canal ends rejoining a stream as ordinary flow: their natural part is supply of the reach they enter (not netted out of its gain)
            var streamReturnNatAf = new Dictionary<int, double>();
            var conveyedEarmark = new Dictionary<int, double>();
            if (graphReaches)
                foreach (var cr in basin.CanalStreamReturns)
                {
                    var rdc = basin.Reaches.FirstOrDefault(x => x.CanalInflowStns?.Contains(cr.CanalEnd) == true);
                    if (rdc is null) continue;
                    double q = adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"FLOW_{cr.CanalEnd}").Sum(kv => kv.Value);
                    double need = cr.ConveyedTo.Sum(s0 => Math.Max(0.0, adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{s0}").Sum(kv => kv.Value) - conveyedStreamNat.GetValueOrDefault(s0)));
                    double earmark = Math.Min(Math.Max(0.0, q), need);
                    conveyedEarmark[cr.CanalEnd] = earmark;
                    if (cr.NeedLimitedHeads.Count > 0)
                    {
                        // the heads divert natural flow only for the owner's downstream need; the rest is not charged and returns to the stream
                        double Div(int st) => adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{st}").Sum(kv => kv.Value);
                        double dHeads = cr.NeedLimitedHeads.Sum(Div);
                        double dOther = cr.Heads.Where(h => !cr.NeedLimitedHeads.Contains(h)).Sum(Div);
                        double spillOwn = Math.Clamp(Math.Max(0.0, q) - dOther, 0.0, dHeads);
                        double needAf = (dHeads - spillOwn) + Math.Min(spillOwn, need);
                        basin.DailyDemandCapAf ??= new Dictionary<int, double>();
                        foreach (int h in cr.NeedLimitedHeads)
                            basin.DailyDemandCapAf[h] = dHeads > 0.0 ? needAf * Div(h) / dHeads : 0.0;
                    }
                    if (cr.BranchRights is { } br)
                    {
                        // branch rights: the owner's unmeasured canal use is the heads' diversion less the owner's part of the spill (the other
                        // heads' diversion is taken to reach the spill; an unmeasured canal tail is taken as used)
                        double Dv(int st) => adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{st}").Sum(kv => kv.Value);
                        double dOwn = br.HeadStations.Sum(Dv);
                        double dOth = cr.Heads.Where(h => !br.HeadStations.Contains(h)).Sum(Dv);
                        double spillOwn = Math.Clamp(Math.Max(0.0, q) - dOth, 0.0, dOwn);
                        basin.BranchDemandAf ??= new Dictionary<int, (double, double)>();
                        basin.BranchDemandAf[br.FromStation] = (dOwn - spillOwn, spillOwn);
                    }
                    double nq = Math.Max(0.0, q - earmark) * Math.Clamp(streamReturnNatFrac.GetValueOrDefault(cr.CanalEnd, 1.0), 0.0, 1.0);
                    if (nq <= 0.0) continue;
                    reachGains[rdc.ReachIndex] = reachGains.GetValueOrDefault(rdc.ReachIndex) + nq;
                    streamReturnNatAf[rdc.ReachIndex] = streamReturnNatAf.GetValueOrDefault(rdc.ReachIndex) + nq;
                }
            // Losing reaches (network mode): the loss is shared in proportion to the water carried - natural flow, stored water passing through,
            // canal deliveries entering the reach - and natural flow bears only its share; a reservoir reach first gives the reservoir its share.
            // Done on the raw daily gain, before averaging (as SNKWRAPC 24-1 splits the Willow Creek loss before 25-1).
            double rawReachGainNet = reachGains.Values.Sum() - streamReturnNatAf.Values.Sum();   // signed daily reach gains (+ gain / - loss), before sharing and averaging; canal water rejoining a stream is not gain
            var canalLossAf = new Dictionary<int, double>();
            if (graphReaches && (basin.LosingReachLossSharing || basin.ProportionalLossReaches.Count > 0))
            {
                var headRaw = ComputeGagedNaturalInflows(basin, adjustedObs);
                var obsByR = adjustedObs.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.First());
                var flowKeys = adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("FLOW_") && int.TryParse(kv.Key.AsSpan(5), out _))
                    .GroupBy(kv => int.Parse(kv.Key.AsSpan(5))).ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
                var natRaw = new Dictionary<int, double>();
                double resShare = Math.Clamp(basin.ReservoirReachLossToReservoir, 0.0, 1.0);
                foreach (var rd in basin.Reaches.OrderBy(x => x.ReachIndex))
                {
                    var inG = new HashSet<int>(rd.TributaryInflowStns ?? new List<int>()) { rd.UpstreamGageStn };
                    double natIn = headRaw.GetValueOrDefault(rd.ReachIndex) + basin.Reaches
                        .Where(p0 => p0.ReachIndex != rd.ReachIndex && (inG.Contains(p0.DownstreamGageStn) || p0.CoOutflowStns?.Any(inG.Contains) == true))
                        .Sum(p0 => natRaw.GetValueOrDefault(p0.ReachIndex));
                    double g0 = reachGains.GetValueOrDefault(rd.ReachIndex);
                    bool shares = basin.LosingReachLossSharing || basin.ProportionalLossReaches.Contains(rd.DownstreamGageStn);
                    if (shares && g0 < 0.0 && obsByR.TryGetValue(rd.ReachIndex, out var ro))
                    {
                        double loss = -g0;
                        double rShare = basin.ReservoirReachLossEnabled && rd.ReservoirStn is int rsn ? Math.Clamp(basin.Reservoirs.FirstOrDefault(rv => rv.StationId == rsn)?.ReachLossShare ?? resShare, 0.0, 1.0) : 0.0;
                        double rest = loss * (1.0 - rShare);   // the reservoir's share (per reservoir, else the basin default) is not natural flow's
                        double upQ = Math.Max(0.0, ro.UpstreamGageAf);
                        double natQ = Math.Min(Math.Max(0.0, natIn), upQ);        // natural water in the channel
                        double stoQ = Math.Max(0.0, upQ - Math.Max(0.0, natIn));  // stored water passing through
                        double srn = streamReturnNatAf.GetValueOrDefault(rd.ReachIndex);   // natural canal water rejoining here counts as natural
                        natQ += srn;
                        double canQ = Math.Max(0.0, ro.ReturnFlowsAf - srn);       // canal deliveries and returns entering the reach
                        double totQ = natQ + stoQ + canQ;
                        reachGains[rd.ReachIndex] = -(totQ > 0.0 ? rest * natQ / totQ : rest);
                        if (totQ > 0.0 && canQ > 0.0 && rd.CanalInflowStns is { Count: > 0 } cis)
                            foreach (int cst in cis)
                            {
                                double cq = flowKeys.GetValueOrDefault(cst);
                                if (cq > 0.0) canalLossAf[cst] = canalLossAf.GetValueOrDefault(cst) + rest * cq / totQ;
                            }
                    }
                    natRaw[rd.ReachIndex] = natIn + reachGains.GetValueOrDefault(rd.ReachIndex);
                }
            }
            // Natural flow at reach r = gaged headwater/tributary inflows + reach gains. Reach gains net out the upstream gage, so headwater gages
            // (reach with no upstream reach) and tributary inflow gages must be added back or the allocator only sees local ungaged gains.
            // diagnostic: the raw (unaveraged) daily gain of the reach ending at a given gage, or of every reach (IDWR_DBG_RAWGAIN=<gage>|all)
            if (Environment.GetEnvironmentVariable("IDWR_DBG_RAWGAIN") is string rgs)
                foreach (var rgRd in basin.Reaches.Where(x => rgs == "all" || (int.TryParse(rgs, out int rgStn) && x.DownstreamGageStn == rgStn)))
                    Console.WriteLine($"RAWGAIN,{d:yyyy-MM-dd},{rgRd.ReachIndex},{reachGains.GetValueOrDefault(rgRd.ReachIndex) / LegacyFortranParser.CfsToAf:F1},{rgRd.DownstreamGageStn},{basin.GainAveragingDays.GetValueOrDefault(rgRd.ReachIndex, 1)}");
            // BOIWRA 25-1: allocate with each reach's gain averaged over its trailing IDA(L)-day window.
            foreach (var (gr, nDays) in basin.GainAveragingDays)
            {
                if (nDays <= 1 || !reachGains.ContainsKey(gr)) continue;
                if (!gainHistory.TryGetValue(gr, out var hist)) gainHistory[gr] = hist = new Queue<double>();
                hist.Enqueue(reachGains[gr]);
                while (hist.Count > nDays) hist.Dequeue();
                reachGains[gr] = hist.Average();
            }
            // test hook: replace the day's (averaged) reach gains from a file of date,reach,cfs (e.g. centered averages for an end-of-year check)
            if (gainOverride is not null)
                foreach (var gr in reachGains.Keys.ToList())
                    if (gainOverride.TryGetValue((d, gr), out double gcfs)) reachGains[gr] = gcfs * LegacyFortranParser.CfsToAf;
            if (warmup) continue;   // warm-up day: gain history only
            // modelled reach gains (network mode, e.g. WD01 American Falls): replace the averaged measured gain, carrying the drift term
            foreach (var gm in basin.ReachGainModels.Where(m => m.Enabled))
            {
                var rd = basin.Reaches.FirstOrDefault(x => x.DownstreamGageStn == gm.DownstreamGage);
                if (rd is null) continue;
                double idx = adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"FLOW_{gm.IndexStation}").Sum(kv => kv.Value) / LegacyFortranParser.CfsToAf;
                double model = gm.Slope * idx + gm.InterceptCfs - (afEtph?.GetValueOrDefault(d) ?? 0.0); // SNKWRAPC 25-2: less phreatophyte ET
                double measured = reachGains.GetValueOrDefault(rd.ReachIndex) / LegacyFortranParser.CfsToAf;
                double drift = gainModelDrift.GetValueOrDefault(rd.ReachIndex) + (measured - model);
                double corr = Math.Abs(drift * gm.DriftRate) * drift;
                gainModelDrift[rd.ReachIndex] = drift - corr;
                reachGains[rd.ReachIndex] = (model + corr) * LegacyFortranParser.CfsToAf;
                if (Environment.GetEnvironmentVariable("IDWR_DBG_GAINMODEL") == "1")
                    Console.WriteLine($"GAINMODEL,{d:yyyy-MM-dd},{rd.ReachIndex},{idx:F1},{measured:F1},{model:F1},{(afEtph?.GetValueOrDefault(d) ?? 0.0):F1},{corr:F1},{drift - corr:F1}");
            }
            if (graphReaches && !basin.SignedReachGains && reachLossMode != ReachLossAllocationMode.Proportional)
                foreach (var gr in reachGains.Keys.ToList()) reachGains[gr] = Math.Max(0.0, reachGains[gr]);
            var headIn = ComputeGagedNaturalInflows(basin, adjustedObs);
            if (Environment.GetEnvironmentVariable("IDWR_DBG_GAINS") is string dbgDays && dbgDays.Split(',').Contains(d.ToString("yyyy-MM-dd"))) foreach (var rd0 in basin.Reaches) Console.WriteLine($"DBG {d:yyyy-MM-dd} reach {rd0.ReachIndex,2} {rd0.DownstreamGageStn} gain {reachGains.GetValueOrDefault(rd0.ReachIndex) / LegacyFortranParser.CfsToAf,8:F0} headIn {headIn.GetValueOrDefault(rd0.ReachIndex) / LegacyFortranParser.CfsToAf,8:F0} dS {adjustedObs.Where(o => o.ReachIndex == rd0.ReachIndex).Sum(o => o.DeltaReservoirStorageAf) / LegacyFortranParser.CfsToAf,8:F0} up {adjustedObs.Where(o => o.ReachIndex == rd0.ReachIndex).Sum(o => o.UpstreamGageAf) / LegacyFortranParser.CfsToAf,8:F0} dn {adjustedObs.Where(o => o.ReachIndex == rd0.ReachIndex).Sum(o => o.DownstreamGageAf) / LegacyFortranParser.CfsToAf,8:F0} res {rd0.ReservoirStn}");
            foreach (var (hr, headAf) in headIn) reachGains[hr] = reachGains.GetValueOrDefault(hr) + headAf;
            // Cumulative natural flow at each reach's downstream end before any allocation (legacy .RPT "NATURAL FLOW").
            var reachNatural = new Dictionary<int, double>(); double cumNatural = 0.0;
            if (basin.ReachTopology == "graph")
            {
                // tree: a reach's natural flow is its own gain plus the natural flow of every reach ending at one of its inflow gages
                var nat = new Dictionary<int, double>();
                foreach (var rd in basin.Reaches.OrderBy(x => x.ReachIndex))
                {
                    var inG = new HashSet<int>(rd.TributaryInflowStns ?? new List<int>()) { rd.UpstreamGageStn };
                    double v = reachGains.GetValueOrDefault(rd.ReachIndex) + basin.Reaches.Where(p => p.ReachIndex < rd.ReachIndex && inG.Contains(p.DownstreamGageStn)).Sum(p => nat.GetValueOrDefault(p.ReachIndex));
                    nat[rd.ReachIndex] = basin.SignedReachGains ? v : Math.Max(0.0, v);
                    reachNatural[rd.ReachIndex] = Math.Round(nat[rd.ReachIndex], 1);
                }
            }
            else
            for (int r = 1; r <= maxReach; r++) { cumNatural = basin.SignedReachGains ? cumNatural + reachGains.GetValueOrDefault(r) : Math.Max(0.0, cumNatural + reachGains.GetValueOrDefault(r)); reachNatural[r] = Math.Round(cumNatural, 1); }

            // BOIWRA 28-2: until the Lucky Peak right fills, F&G + USBR instream releases come from carryover, so they reduce that right's
            // fill counter and the space can refill. Skipped Jul 2 – Oct 31 (day 183–304) so the storage-use program charges them instead.
            if (boiseFill && d.DayOfYear is <= 182 or >= 305 && Math.Abs(lpRightCapAf - cumulativeRightVolAf.GetValueOrDefault("RES_JR_4")) > 0.02)
            {
                double insAf = adjustedObs.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("INSTREAM_")).Sum(kv => kv.Value);
                if (insAf > 0) cumulativeRightVolAf["RES_JR_4"] = cumulativeRightVolAf.GetValueOrDefault("RES_JR_4") - insAf;
            }

            var cumBeforeSplit = basin.DiversionSplits.Count > 0 ? new Dictionary<string, double>(cumulativeRightVolAf) : null;
            var nfResult = solverMode == SolverMode.Iterative
                ? WaterRightAllocator.AllocateIterative(rights, adjustedObs, reachGains, returnCalc, maxReach, network: network, currentDate: d, cumulativeRightVolumeAf: cumulativeRightVolAf, basin: basin, reachLossMode: reachLossMode)
                : WaterRightAllocator.AllocateDailyNaturalFlow(rights, adjustedObs, reachGains, maxReach, network, currentDate: d, cumulativeRightVolumeAf: cumulativeRightVolAf, basin: basin, reachLossMode: reachLossMode);
            totNfAccrual += nfResult.ReservoirNaturalFlowAccrualAf;
            if (instreamReportOut is not null)
            {
                instreamStations ??= InstreamFlowReport.Stations(rights, basin);
                instreamReportOut.AddRange(InstreamFlowReport.Day(d, instreamStations, rights, basin, adjustedObs, nfResult));
            }
            // BOIWRA 40-2: on Aug 15 (day 227) reset reservoir fill counters to zero to allow new (late) fill.
            if (boiseFill && d.Month == 8 && d.Day == 15)
                foreach (var k in cumulativeRightVolAf.Keys.Where(k => k.StartsWith("RES_JR_")).ToList()) cumulativeRightVolAf[k] = 0.0;
            // Other basins: storage rights fill again from the configured day (WD01 SNKWRAPC 40-2: Sep 15)
            if (!boiseFill && basin.StorageRightFillResetMonth is int frm && d.Month == frm && d.Day == (basin.StorageRightFillResetDay ?? 1))
                foreach (var k in cumulativeRightVolAf.Keys.Where(k => k.StartsWith("RES_JR_")).ToList()) cumulativeRightVolAf[k] = 0.0;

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

            // Final fill per reservoir (BOISTO allots FILL = final BRST, STORPT Table 1 = STOIND FILL). The legacy fill keeps counting past the
            // model's allocation day (physical peak) and can be cut by watermaster restarts (e.g. WY2004 Arrowrock 272,224 -> 252,261), so on
            // the allocation day, before evaporation and operational loss, each tier is set to its Table 1 fill in both directions. Years without
            // Table 1 fall back to the restart snapshots (BOISYS{MMDD}.IND / *.SYS) as floors, since counters only grow during the fill season.
            // Water moves between the tier's accounts (pro rata by space) and late/uncontracted storage.
            if (d == peakDt && (finalFills.Count > 0 || restartCounters.Count > 0) && carryForwardAccounts is not { Count: > 0 })
                foreach (var (tier, codes) in StorageAllocator.TierRightCodes)
                {
                    bool hasFinal = finalFills.TryGetValue(tier, out var ff);
                    if (!hasFinal && !codes.Any(restartCounters.ContainsKey)) continue;
                    double target = hasFinal ? ff.Fill : codes.Sum(c => restartCounters.GetValueOrDefault(c));
                    // BOISTO new fill = FILL - carryover. The tier's fill so far is the larger of two lower bounds, each capped at contract space:
                    // the right's counter (can exceed space, e.g. WY2009 jr6 45,052 vs 40,932) and the tier's balance plus storage already drawn
                    // from it before allocation (season use, not missing fill). The counter alone runs low after the Lucky Peak instream
                    // reductions in a year it did not fill (WY2001); the balance alone runs low when accrual found no unfilled account.
                    double tierSpace = accounts.Where(a => a.Tier == tier).Sum(a => a.ContractSpace);
                    double counterFill = Math.Min(codes.Sum(c => cumulativeRightVolAf.GetValueOrDefault($"RES_JR_{c}")), tierSpace);
                    double balanceFill = Math.Min(accounts.Where(a => a.Tier == tier).Sum(a => a.Balance) + StorageAllocator.PreAllocationDraws(tier), tierSpace);
                    double current = Math.Max(counterFill, balanceFill);
                    double delta = Math.Min(target, tierSpace) - current;
                    if (!hasFinal && delta <= 0.0) continue;
                    // Counter bookkeeping: the tier's first right absorbs the change (e.g. Arrowrock jr1 before jr2).
                    cumulativeRightVolAf[$"RES_JR_{codes[0]}"] = cumulativeRightVolAf.GetValueOrDefault($"RES_JR_{codes[0]}") + delta;
                    var tierAccts = accounts.Where(a => a.Tier == tier).ToList();
                    var pool = accounts.Where(a => a.Name is "LATE_SEASON_FILL__T98" or "UNCONTRACTED_SYSTEM__T99").OrderByDescending(a => a.Tier).ToList();
                    if (delta > 0.5)
                    {
                        double placed = StorageAllocator.FillTierProRataBySpace(tierAccts, delta);
                        foreach (var src in pool) { double take = Math.Min(src.Balance, placed); src.Balance -= take; placed -= take; if (placed <= 1e-6) break; }
                    }
                    else if (delta < -0.5)
                    {
                        double removed = StorageAllocator.DrainTierProRataBySpace(tierAccts, -delta);
                        if (pool.LastOrDefault() is { } unc) unc.Balance += removed;
                    }
                }
            if (cumBeforeSplit is not null) ApplyDiversionSplits(basin, rights, obsList, nfResult.AllocatedByStationAf, cumBeforeSplit, cumulativeRightVolAf, d);
            if (basin.CanalDeliveries.Count > 0) ApplyCanalDeliveryCredits(basin, obsList, nfResult.AllocatedByStationAf, canalLossAf);
            // need-limited heads: allocation stays physical (the heads take natural flow for what they divert, so the river is debited),
            // but storage is charged only up to the owner's downstream need: storage = min(diversion, need) - natural; the rest is waived.
            // The heads' natural share for the returning spill uses the natural flow before the waiver.
            var preWaiverNf = new Dictionary<int, double>();
            if (basin.DailyDemandCapAf is { Count: > 0 } caps)
            {
                foreach (var (h, needAf) in caps)
                {
                    double dv = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{h}").Sum(kv => kv.Value);
                    double nf0 = nfResult.AllocatedByStationAf.GetValueOrDefault(h);
                    preWaiverNf[h] = nf0;
                    double waived = Math.Max(0.0, dv - Math.Max(needAf, nf0));
                    if (waived > 0.0) nfResult.AllocatedByStationAf[h] = nf0 + waived;
                }
                caps.Clear();
            }
            foreach (var cr in basin.CanalStreamReturns)
            {
                if (cr.BranchRights is { } br)
                {
                    // branch rights: the heads are conveyance. Booked at the heads: the natural flow delivered to the owner's canal use, plus the
                    // owner's part of the spill (uncharged there: charged at the receivers). Storage at the heads = canal use - its natural flow.
                    double Dv(int st) => obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{st}").Sum(kv => kv.Value);
                    var (resAf, spillOwn) = basin.BranchDemandAf?.GetValueOrDefault(br.FromStation) ?? (0.0, 0.0);
                    var dlv = basin.BranchDeliveredAf ?? new Dictionary<int, double>();
                    double natUse = dlv.GetValueOrDefault(br.FromStation);
                    double dOwn = br.HeadStations.Sum(Dv);
                    foreach (int h in br.HeadStations)
                        nfResult.AllocatedByStationAf[h] = dOwn > 0.0 ? (natUse + spillOwn) * Dv(h) / dOwn : 0.0;
                    foreach (int s0 in br.AllReceivers)
                        conveyedStreamNat[s0] = nfResult.AllocatedByStationAf.GetValueOrDefault(s0) - dlv.GetValueOrDefault(s0);   // own stream natural flow
                    // natural share of the rest of the spill (mixed pool): the other heads' natural flow, and the owner's excess diversion only
                    // up to the river natural flow left unallocated at the origin head; the rest of the excess is stored water and stays stored
                    double toRecv = br.AllReceivers.Sum(r => dlv.GetValueOrDefault(r));
                    double excess = Math.Max(0.0, spillOwn - toRecv);
                    var oth = cr.Heads.Where(h => !br.HeadStations.Contains(h)).ToList();
                    double natIn = oth.Sum(h => nfResult.AllocatedByStationAf.GetValueOrDefault(h)) + Math.Min(excess, basin.BranchOriginUnallocatedAf?.GetValueOrDefault(br.FromStation) ?? 0.0);
                    double den = oth.Sum(Dv) + excess;
                    streamReturnNatFrac[cr.CanalEnd] = den > 0.0 ? Math.Clamp(natIn / den, 0.0, 1.0) : 1.0;
                    basin.BranchDemandAf?.Remove(br.FromStation);
                    continue;
                }
                // conveyed water: covers the conveyed-to diversions' remaining (unmet in priority) diversion, in order, up to the set-aside
                double left = conveyedEarmark.GetValueOrDefault(cr.CanalEnd);
                foreach (int s0 in cr.ConveyedTo)
                {
                    double own = nfResult.AllocatedByStationAf.GetValueOrDefault(s0);
                    conveyedStreamNat[s0] = own;
                    double dv = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{s0}").Sum(kv => kv.Value);
                    double c = Math.Min(left, Math.Max(0.0, dv - own));
                    if (c <= 0.0) continue;
                    nfResult.AllocatedByStationAf[s0] = own + c;
                    left -= c;
                }
                var hk = cr.Heads.Select(h => $"STN_{h}").ToHashSet();
                double hdiv = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => hk.Contains(kv.Key)).Sum(kv => kv.Value);
                if (hdiv > 0.0) streamReturnNatFrac[cr.CanalEnd] = Math.Clamp(cr.Heads.Sum(h => preWaiverNf.TryGetValue(h, out double p0) ? p0 : nfResult.AllocatedByStationAf.GetValueOrDefault(h)) / hdiv, 0.0, 1.0);
            }
            totNfAccrual += StorageAllocator.StepDailyStorage(
                basin, accounts, stnToSub, obsList, nfResult, d, curPhys, deltaS, lossHistory, mode, peakDt, tierYield, opLossFactor,
                d == peakDt && deferredTransfers.Count > 0 ? () => StorageHistoryTracker.ApplyEventsForDate(accounts, deferredTransfers.Where(e => e.EffectiveDate >= dates.First() && e.EffectiveDate <= dates.Last()).Select(e => e with { EffectiveDate = d }), d) : null, storageUseStart);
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
            if (basin.ReachTopology == "graph")
            {
                // headwater inflow: every reach's measured inflow less what upstream reaches deliver to it (not reach 1 alone)
                var obsR = adjustedObs.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.First());
                hwIn = 0.0;
                foreach (var rd in basin.Reaches)
                {
                    if (!obsR.TryGetValue(rd.ReachIndex, out var o0)) continue;
                    var inG = new HashSet<int>(rd.TributaryInflowStns ?? new List<int>()) { rd.UpstreamGageStn };
                    double fed = basin.Reaches.Where(p0 => p0.ReachIndex != rd.ReachIndex && (inG.Contains(p0.DownstreamGageStn) || p0.CoOutflowStns?.Any(inG.Contains) == true) && obsR.ContainsKey(p0.ReachIndex))
                        .Sum(p0 => obsR[p0.ReachIndex].DownstreamGageAf);
                    hwIn += Math.Max(0.0, o0.UpstreamGageAf - fed);
                }
            }
            double retIn = adjustedObs.Sum(o => o.ReturnFlowsAf);
            double measDiv = dayDivs.Values.Sum();
            double rawOutletOut = adjustedObs.Where(o => o.ReachIndex == outletReach).Sum(o => o.DownstreamGageAf); double outletOut = rawOutletOut > 0.0 ? rawOutletOut : netPass;
            double basinNetResidual = outletOut - hwIn + measDiv - retIn + deltaS;
            double natGain = Math.Max(0.0, basinNetResidual);
            double convLoss = Math.Max(0.0, -basinNetResidual);
            double storageDrawDiv = Math.Max(0.0, measDiv - dayNf.Values.Sum());
            double allocDiv = dayNf.Values.Sum() + storageDrawDiv;
            double flRel = Math.Round(StorageAllocator.LastFloodReleaseAf, 1);
            double totIn = hwIn + natGain + retIn;
            double obsOut = measDiv + outletOut + convLoss;
            double accOut = allocDiv + outletOut + convLoss;
            var mb = new BasinDailyMassBalance(Math.Round(hwIn, 1), Math.Round(natGain, 1), Math.Round(retIn, 1), Math.Round(measDiv, 1), Math.Round(allocDiv, 1), Math.Round(netPass, 1), flRel, Math.Round(convLoss, 1), Math.Round(deltaS, 1), Math.Round(obsOut + deltaS - totIn, 1), Math.Round(accOut + deltaS - totIn, 1),
                Math.Round(rawReachGainNet, 1), Math.Round(accounts.Sum(a => a.Balance) - curPhys, 1));
            var dayEntry = new DailyLedgerEntry(d, curPhys, netPass, flRel,
                accounts.ToDictionary(a => a.Name, a => Math.Round(a.Balance, 1)),
                dayDivs, dayNf, dayFlows, nfResult.BranchNaturalFlowRoutedAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)), nfResult.EdgeNaturalFlowLossAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)), nfResult.EdgeStoredFlowLossAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)), mb, reachNatural,
                network is not null && basin.ReachTopology == "graph" ? NodeFlowRouter.Route(basin, network, adjustedObs) : null,
                resContentsByDate?.GetValueOrDefault(d), nfResult.ReservoirAccrualByRightCodeAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)),
                nfResult.BranchRightConveyedAf?.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 1)));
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
        if (Directory.Exists(yf))
        {
            var sub = LegacyBasinBuilder.EnumerateLegacyFiles(yf, ext).Select(x => x.Content).FirstOrDefault() ?? TryExportLegacyFromAccdb(yf, year, ext);
            if (sub is not null) return sub;
        }
        if (!Directory.Exists(baseDir)) return null;
        string yy = (year % 100).ToString("D2"), yyyy = year.ToString("D4"), targetExt = "." + ext.TrimStart('.').ToLowerInvariant();
        var rootFiles = Directory.EnumerateFiles(baseDir, "*", SearchOption.TopDirectoryOnly)
            .Select(f => (Path: f, Clean: Path.GetFileName(f).Split(';')[0].ToLowerInvariant(), Ver: int.TryParse(Path.GetFileName(f).Split(';').Skip(1).FirstOrDefault(), out int v) ? v : 0))
            .Where(x => !x.Clean.Contains("dupe") && !x.Clean.Contains("ben") && !x.Clean.EndsWith(".orig") && !x.Clean.EndsWith(".$$") && !x.Clean.Contains("_2.") && Path.GetExtension(x.Clean) == targetExt)
            .OrderByDescending(x => x.Ver).ToList();
        var exact = rootFiles.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.Clean) is var s && (s.EndsWith(yyyy) || s.EndsWith(yy)));
        if (exact.Path is not null) return File.ReadAllText(exact.Path);
        if (targetExt == ".hst")
        {
            string yToken = $"F{yyyy}", yPrev = $"F{year - 1}27";
            var multi = rootFiles.FirstOrDefault(x => File.ReadLines(x.Path).Any(l => l.Contains(yToken) || l.Contains(yPrev)));
            if (multi.Path is not null) return File.ReadAllText(multi.Path);
        }
        return null;
    }

    private static string? FindAnyExtFallback(string baseDir, int year, string ext)
    {
        for (int off = 1; off <= 30; off++)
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

    private static string? TryExportLegacyFromAccdb(string yearFolder, int year, string ext)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(yearFolder)) return null;
        var accdb = Directory.EnumerateFiles(yearFolder, "*.accdb", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f => !Path.GetFileName(f).Contains("Forms", StringComparison.OrdinalIgnoreCase));
        if (accdb is null) return null;

        try
        {
            using var conn = new OleDbConnection($"Provider=Microsoft.ACE.OLEDB.16.0;Data Source=\"{accdb}\";Mode=Read;");
            conn.Open();
            var sb = new System.Text.StringBuilder();
            if (ext.Equals("hst", StringComparison.OrdinalIgnoreCase))
            {
                using var cmd = new OleDbCommand("SELECT SiteID, SiteType, JDate, V1, V2 FROM HST WHERE V1 IS NOT NULL ORDER BY SiteID, SiteType, JDate", conn);
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read())
                {
                    int stn = Convert.ToInt32(rdr["SiteID"]);
                    string typ = rdr["SiteType"]?.ToString()?.Trim() ?? "F";
                    string jdt = rdr["JDate"]?.ToString()?.Trim() ?? "";
                    if (jdt.Length != 7) continue;
                    double v1 = Convert.ToDouble(rdr["V1"]);
                    string v2Str = rdr["V2"] is DBNull ? "" : $" {Convert.ToDouble(rdr["V2"]),10:F2}";
                    sb.AppendLine($"{stn,8}{typ}{jdt}{v1,10:F2}{v2Str}");
                }
            }
            else if (ext.Equals("rts", StringComparison.OrdinalIgnoreCase))
            {
                using var cmd = new OleDbCommand("SELECT PriYear, PriMonth, PriDay, CFS, SiteID, VariableRight, RightTypeCode, VolumeLimit, StartDay, EndDay, Comments FROM RTS WHERE Version = (SELECT MAX(Version) FROM RTS) ORDER BY PriYear, PriMonth, PriDay, SiteID", conn);
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read())
                {
                    int iy = Convert.ToInt32(rdr["PriYear"]);
                    int im = Convert.ToInt32(rdr["PriMonth"]);
                    int id = Convert.ToInt32(rdr["PriDay"]);
                    double cfs = Convert.ToDouble(rdr["CFS"]);
                    int stn = Convert.ToInt32(rdr["SiteID"]);
                    int iv = rdr["VariableRight"] is DBNull ? 0 : Convert.ToInt32(rdr["VariableRight"]);
                    int jr = rdr["RightTypeCode"] is DBNull ? 0 : Convert.ToInt32(rdr["RightTypeCode"]);
                    double svl = rdr["VolumeLimit"] is DBNull ? 0.0 : Convert.ToDouble(rdr["VolumeLimit"]);
                    int kbg = rdr["StartDay"] is DBNull ? 1 : Convert.ToInt32(rdr["StartDay"]);
                    int ken = rdr["EndDay"] is DBNull ? 366 : Convert.ToInt32(rdr["EndDay"]);
                    string note = rdr["Comments"]?.ToString()?.Trim() ?? "";
                    sb.AppendLine($"{iy,6}{im:D2}{id:D2}     {cfs,10:F3}{stn,10}{iv,5}{jr,5}{svl,6:F0}{kbg,5}{ken,5}  {note}");
                }
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
    }
}


