namespace Idwr.WaterAccounting.Core;

/// <summary>Core daily hydrologic and water-right accounting engine for legacy basin archives.</summary>
public static class AccountingEngine
{
    /// <summary>Runs a single-year daily priority allocation, combined-station storage rollup, and reach-loss reconciliation.</summary>
    public static YearlyRunSummary? RunYear(string dataDir, int year, ReconciliationMode mode = ReconciliationMode.NestedDownstream, int windowDays = 5)
    {
        var rtsTxt = LegacyFortranParser.FindRtsWithFallback(dataDir, year);
        var hstTxt = LegacyFortranParser.ReadYearText(dataDir, year, "hst");
        if (rtsTxt is null || hstTxt is null) return null;

        if (!hstTxt.Contains("R19") && !hstTxt.Contains("R20"))
        {
            var alcTxt = LegacyFortranParser.ReadYearText(dataDir, year, "alc");
            if (alcTxt is not null) hstTxt += "\n" + alcTxt;
        }

        var rights = LegacyFortranParser.ParseRts(rtsTxt);
        var (obsByDate, physByDate, fishByDate) = LegacyFortranParser.ParseHst(hstTxt, year);
        var dates = obsByDate.Keys.Order().ToList();
        if (dates.Count == 0) return null;

        double initPhys = physByDate.GetValueOrDefault(dates.First());
        double totCap = LegacyFortranParser.OfficialUsers.Sum(u => u.Arr + u.And + u.Lp);
        double fillRatio = Math.Clamp(initPhys / totCap, 0.0, 1.0);

        var accounts = new List<SpaceholderAccount>();
        var stnToSub = new Dictionary<int, List<string>>();
        foreach (var u in LegacyFortranParser.OfficialUsers)
        {
            bool isFish = u.Stn is 13201990 or 13201991;
            foreach (var (suffix, tier, cap) in new[] { ("ARR", 1, u.Arr), ("AND", 3, u.And), ("LP", 4, u.Lp) })
            {
                if (cap <= 0) continue;
                string sname = $"{u.Name}__{suffix}";
                if (!stnToSub.TryGetValue(u.Stn, out var lst)) stnToSub.Add(u.Stn, lst = new());
                lst.Add(sname);
                accounts.Add(new SpaceholderAccount { Name = sname, Tier = tier, ContractSpace = cap, Balance = cap * fillRatio, ReachIndex = u.Reach, IsStreamflowAcct = isFish });
            }
        }

        var ledger = new List<DailyLedgerEntry>();
        var lossHistory = new Queue<Dictionary<int, double>>();
        double prevPhys = initPhys, totNfAccrual = 0.0, totPassThrough = 0.0;

        foreach (var d in dates)
        {
            var obsList = obsByDate.GetValueOrDefault(d, new());
            double curPhys = physByDate.GetValueOrDefault(d);
            double deltaS = curPhys - prevPhys;
            prevPhys = curPhys;

            var reachGains = obsList.ToDictionary(o => o.ReachIndex, o => Math.Max(0.0, o.DownstreamGageAf + o.DeltaReservoirStorageAf - o.UpstreamGageAf + o.MeasuredDiversionsAf.Values.Sum() - o.ReturnFlowsAf));
            double cumNat = 0.0;
            var remNat = new Dictionary<int, double>();
            for (int r = 1; r <= 12; r++) { cumNat += reachGains.GetValueOrDefault(r); remNat.Add(r, cumNat); }

            var nfAllocByStn = new Dictionary<int, double>();
            foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
            {
                foreach (var wr in grp)
                {
                    double avail = Enumerable.Range(wr.ReachIndex, 13 - wr.ReachIndex).Min(r => remNat.GetValueOrDefault(r));
                    if (wr.IsStorageRight)
                    {
                        double take = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, avail);
                        if (take > 0) { totNfAccrual += take; for (int r = wr.ReachIndex; r <= 12; r++) { double v = remNat.GetValueOrDefault(r) - take; remNat.Remove(r); remNat.Add(r, v); } }
                    }
                    else if (wr.OwnerName.StartsWith("STN_"))
                    {
                        int stn = int.Parse(wr.OwnerName.Substring(4));
                        double req = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{stn}").Sum(kv => kv.Value);
                        double remReq = Math.Max(0.0, req - nfAllocByStn.GetValueOrDefault(stn));
                        double take = Math.Min(Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, remReq), avail);
                        if (take > 0)
                        {
                            double prevNf = nfAllocByStn.GetValueOrDefault(stn); nfAllocByStn.Remove(stn); nfAllocByStn.Add(stn, prevNf + take);
                            for (int r = wr.ReachIndex; r <= 12; r++) { double v = remNat.GetValueOrDefault(r) - take; remNat.Remove(r); remNat.Add(r, v); }
                        }
                    }
                }
            }

            var storByParent = new Dictionary<int, double>();
            foreach (var (cname, divAf) in obsList.SelectMany(o => o.MeasuredDiversionsAf))
            {
                if (!cname.StartsWith("STN_")) continue;
                int stn = int.Parse(cname.Substring(4));
                int parent = LegacyFortranParser.Section38_1ParentMap.GetValueOrDefault(stn, stn);
                double prevS = storByParent.GetValueOrDefault(parent); storByParent.Remove(parent);
                storByParent.Add(parent, prevS + Math.Max(0.0, divAf - nfAllocByStn.GetValueOrDefault(stn)));
            }

            foreach (var (parent, usedAf) in storByParent)
            {
                if (!stnToSub.TryGetValue(parent, out var subs) || usedAf <= 0) continue;
                double rem = usedAf;
                foreach (var acct in accounts.Where(a => subs.Contains(a.Name)).OrderByDescending(a => a.Tier))
                {
                    double draw = Math.Min(acct.Balance, rem);
                    acct.Balance -= draw; rem -= draw;
                }
            }

            if (deltaS > 0)
            {
                double totalShortfall = accounts.Sum(a => Math.Max(0.0, a.ContractSpace - a.Balance));
                if (totalShortfall > 0)
                    foreach (var a in accounts) a.Balance = Math.Min(a.ContractSpace, a.Balance + deltaS * (Math.Max(0.0, a.ContractSpace - a.Balance) / totalShortfall));
            }

            var dailyLoss = obsList.ToDictionary(o => o.ReachIndex, o => Math.Max(0.0, o.UpstreamGageAf + o.ReturnFlowsAf - o.DownstreamGageAf - o.MeasuredDiversionsAf.Values.Sum() - o.DeltaReservoirStorageAf));
            lossHistory.Enqueue(dailyLoss);
            if (lossHistory.Count > windowDays) lossHistory.Dequeue();

            if (mode == ReconciliationMode.NestedDownstream)
            {
                for (int r = 6; r <= 12; r++)
                {
                    double avgLoss = lossHistory.Average(h => h.GetValueOrDefault(r));
                    var active = accounts.Where(a => a.ReachIndex >= r && !a.IsStreamflowAcct && a.Balance > 0).ToList();
                    double pool = active.Sum(a => a.Balance);
                    if (pool > 0 && avgLoss > 0)
                        foreach (var a in active) a.Balance = Math.Max(0.0, a.Balance - avgLoss * (a.Balance / pool));
                }
            }

            double paperSum = accounts.Sum(a => a.Balance);
            if (paperSum > 0 && Math.Abs(paperSum - curPhys) > 0.01)
            {
                double scale = curPhys / paperSum;
                foreach (var a in accounts) a.Balance *= scale;
            }
            ledger.Add(new DailyLedgerEntry(d, curPhys, remNat.GetValueOrDefault(12), 0.0, accounts.ToDictionary(a => a.Name, a => Math.Round(a.Balance, 1))));
        }

        var peak = ledger.MaxBy(x => x.PhysStorageAf)!;
        var end = ledger.Last();
        var userEnd = end.Balances.GroupBy(kv => kv.Key.Split("__").First()).ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Value), 1));
        return new YearlyRunSummary(year, dates.Count, dates.First(), end.Date, peak.Date, Math.Round(peak.PhysStorageAf, 1), Math.Round(totNfAccrual, 1), Math.Round(totPassThrough, 1), Math.Round(end.PhysStorageAf, 1), userEnd, ledger);
    }
}

