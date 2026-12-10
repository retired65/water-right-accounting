using System.Globalization;
using System.Text;

namespace Idwr.WaterAccounting.Core.Reporting;

public static class LegacyWraReportWriter
{
    private const double AfToCfs = 1.0 / 1.9835;

    public static void WriteWraReport(
        BasinConfiguration basin,
        IEnumerable<YearlyRunSummary> summaries,
        string outputPath,
        int diversionPrintIntervalDays = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var sb = new StringBuilder();
        string runDate = DateTime.Now.ToString("dd-MMM-yy", CultureInfo.InvariantCulture).ToUpperInvariant();

        foreach (var yr in summaries.OrderBy(s => s.Year))
        {
            AppendYearWraReport(sb, basin, yr, runDate, Math.Max(1, diversionPrintIntervalDays));
        }

        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
    }

    private static void AppendYearWraReport(
        StringBuilder sb,
        BasinConfiguration basin,
        YearlyRunSummary yr,
        string runDate,
        int jdp)
    {
        var inv = CultureInfo.InvariantCulture;
        var stnToReach = basin.StationToReach;
        var reachByIdx = basin.Reaches.OrderBy(r => r.ReachIndex).ToList();

        var cumStorUsedAf = new Dictionary<int, double>();
        var cumDivAf = new Dictionary<int, double>();
        var initBalByStn = new Dictionary<int, double>();

        if (yr.Ledger.Count > 0)
        {
            foreach (var (acct, bal) in yr.Ledger[0].Balances)
            {
                if (!acct.StartsWith("USER_", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = acct.Split("__");
                if (int.TryParse(parts[0].AsSpan(5), out int stn))
                    initBalByStn[stn] = initBalByStn.GetValueOrDefault(stn) + bal;
            }
        }

        double prevPhysAf = yr.Ledger.FirstOrDefault()?.PhysStorageAf ?? 0.0;
        double ytdDeltaStorAf = 0.0;
        double ytdStorDivAf = 0.0;
        double ytdResAccrualAf = 0.0;

        for (int idx = 0; idx < yr.Ledger.Count; idx++)
        {
            var day = yr.Ledger[idx];
            string monStr = day.Date.ToString("MMM", inv).ToUpperInvariant();
            int dayNum = day.Date.Day;
            int yearNum = day.Date.Year;

            // SECTION 41-2: REACH FLOWS IN CFS (SNKWRA FORMAT 18, 164, 19, 22)
            sb.AppendLine($"\f{new string(' ', 26)}{basin.BasinName.ToUpperInvariant()} FLOW ACCOUNTING (IDWR .NET 8)  -   {monStr}{dayNum,3}, {yearNum,4}{new string(' ', 16)}{runDate}");
            sb.AppendLine();
            sb.AppendLine("      REACH FLOWS IN CFS         ACTUAL  NATURAL   ACTUAL RMAINING    POWER   STORED RESRVOIR  NATURAL    TOTAL     REACH");
            sb.AppendLine("                                  DATE     FLOW     FLOW NAT FLOW     FLOW     FLOW     EVAP FLOW DIV  RCH DIV     GAIN LAST RIGHT");
            sb.AppendLine();

            double totNatDivCfs = 0.0;
            double totRchDivCfs = 0.0;
            double totGainCfs = 0.0;

            foreach (var r in reachByIdx)
            {
                double actQAf = day.ReachStreamflowAf?.GetValueOrDefault(r.ReachIndex) ?? 0.0;
                double actQCfs = actQAf * AfToCfs;

                double rchDivAf = 0.0;
                double rchNfDivAf = 0.0;
                if (day.StationDiversionsAf is not null)
                {
                    foreach (var (stn, divAf) in day.StationDiversionsAf)
                    {
                        if (stnToReach.GetValueOrDefault(stn, 1) == r.ReachIndex)
                        {
                            rchDivAf += divAf;
                            rchNfDivAf += day.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0;
                        }
                    }
                }

                double rchDivCfs = rchDivAf * AfToCfs;
                double rchNfDivCfs = rchNfDivAf * AfToCfs;
                double remNatCfs = Math.Max(0.0, actQCfs - Math.Max(0.0, rchDivCfs - rchNfDivCfs));
                double natFlowCfs = remNatCfs + rchNfDivCfs;
                double storFlowCfs = Math.Max(0.0, actQCfs - remNatCfs);

                totNatDivCfs += rchNfDivCfs;
                totRchDivCfs += rchDivCfs;

                string rName = (r.Name.Length > 24 ? r.Name[..24] : r.Name).PadRight(24);
                sb.AppendLine($"  {r.ReachIndex,2}  {rName}   {monStr}{dayNum,3}{natFlowCfs,9:F0}{actQCfs,9:F0}{remNatCfs,9:F0}{0.0,9:F0}{storFlowCfs,9:F0}{0.0,9:F0}{rchNfDivCfs,9:F0}{rchDivCfs,9:F0}{totGainCfs,9:F0}{day.Date:yyyyMMdd}");
            }

            sb.AppendLine();
            sb.AppendLine($"{new string(' ', 25)}* - INDICATES FLOW ESTIMATED, NOT MEASURED{new string(' ', 16)}TOTALS   {totNatDivCfs,9:F0}{totRchDivCfs,9:F0}{totGainCfs,9:F0}");

            // SECTION 42-1: RESERVOIR DATA (SNKWRA FORMAT 97, 62, 101, 119-121)
            double deltaStorAf = day.PhysStorageAf - prevPhysAf;
            double deltaStorCfs = deltaStorAf * AfToCfs;
            ytdDeltaStorAf += deltaStorAf;

            double dayStorDivAf = 0.0;
            if (day.StationDiversionsAf is not null)
            {
                foreach (var (stn, divAf) in day.StationDiversionsAf)
                {
                    double nfAf = day.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0;
                    double stDrawAf = Math.Max(0.0, divAf - nfAf);
                    dayStorDivAf += stDrawAf;
                    cumStorUsedAf[stn] = cumStorUsedAf.GetValueOrDefault(stn) + stDrawAf;
                    cumDivAf[stn] = cumDivAf.GetValueOrDefault(stn) + divAf;
                }
            }
            ytdStorDivAf += dayStorDivAf;

            sb.AppendLine();
            sb.AppendLine("      RESERVOIR     PREVIOUS AF CURRNT AF  CHNG CFS ACCRD CFS  TOTAL AF EVAP AF   PRIORITY   RESERVOIR         AF RIGHT   AF STORED");
            sb.AppendLine();

            int resIdx = 1;
            var reservoirs = basin.Reservoirs.Count > 0
                ? basin.Reservoirs
                : new List<ReservoirDefinition> { new(0, basin.BasinName, 1, 1, yr.PeakPhysStorageAf) };
            double totCap = Math.Max(1.0, reservoirs.Sum(r => r.ContractCapacityAf));

            foreach (var res in reservoirs)
            {
                double share = res.ContractCapacityAf / totCap;
                string rName = (res.Name.Length > 16 ? res.Name[..16] : res.Name).PadRight(16);
                string rtName = (res.Name.Length > 17 ? res.Name[..17] : res.Name).PadRight(17);
                sb.AppendLine($"  {resIdx,2} {rName}{prevPhysAf * share,10:F1}{day.PhysStorageAf * share,10:F1}{deltaStorCfs * share,10:F1}{0.0,10:F1}{day.PhysStorageAf * share,10:F1}{0.0,8:F1}   {res.PriorityTier,5}  {rtName}{res.ContractCapacityAf,12:F1}{day.PhysStorageAf * share,12:F1}");
                resIdx++;
            }

            sb.AppendLine($"     TOTAL           {prevPhysAf,10:F1}{day.PhysStorageAf,10:F1}{deltaStorCfs,10:F1}{0.0,10:F1}{day.PhysStorageAf,10:F1}{0.0,8:F1}");
            sb.AppendLine("                      CHANGE IN   STORAGE  STO PAST     TOTAL    UNACCT  AM FALLS");
            sb.AppendLine("                        CONTENT  DIVERTED    MILNER    STORED    STORED GAIN DIFF");
            sb.AppendLine($"   YEAR-TO-DATE AF   {ytdDeltaStorAf,10:F1}{ytdStorDivAf,10:F1}{day.PassThroughAf,10:F1}{ytdResAccrualAf,10:F1}{0.0,10:F1}{0.0,10:F1}");

            prevPhysAf = day.PhysStorageAf;

            // SECTION 43-1: DIVERSION DATA IN 3 PARALLEL COLUMNS (SNKWRA FORMAT 20, 110, 111)
            bool isPrintDay = (idx == 0) || (idx == yr.Ledger.Count - 1) || ((idx + 1) % jdp == 0);
            if (!isPrintDay || day.StationDiversionsAf is null || day.StationDiversionsAf.Count == 0)
                continue;

            var divRows = day.StationDiversionsAf
                .OrderBy(kv => kv.Key)
                .Select((kv, i) =>
                {
                    int stn = kv.Key;
                    double divCfs = kv.Value * AfToCfs;
                    double nfCfs = (day.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0) * AfToCfs;
                    double storCfs = Math.Max(0.0, divCfs - nfCfs);
                    int usedAf = (int)Math.Round(cumStorUsedAf.GetValueOrDefault(stn));
                    int rmngAf = (int)Math.Round(initBalByStn.GetValueOrDefault(stn) - cumStorUsedAf.GetValueOrDefault(stn));
                    string rawName = basin.StationNames.GetValueOrDefault(stn, $"STN_{stn}");
                    string dName = (rawName.Length > 16 ? rawName[..16] : rawName).PadRight(16);
                    return (Num: i + 1, Name: dName, DivCfs: (int)Math.Round(divCfs), StorCfs: (int)Math.Round(storCfs), UsedAf: usedAf, RmngAf: rmngAf);
                })
                .ToList();

            int nk = divRows.Count;
            int ke = (int)Math.Ceiling(nk / 3.0);
            int kee = ke * 2;

            sb.AppendLine($"\f{new string(' ', 44)}DIVERSION    DATA -    {monStr}{dayNum,3}, {yearNum,4}{new string(' ', 41)}{runDate}");
            sb.AppendLine();
            sb.AppendLine("                       CFS  CFS   AF     AF                          CFS  CFS   AF     AF                          CFS  CFS   AF     AF   ");
            sb.AppendLine(" DIVERSION            DIVN STOR  USED   RMNG     DIVERSION            DIVN STOR  USED   RMNG     DIVERSION            DIVN STOR  USED   RMNG");
            sb.AppendLine();

            for (int r = 0; r < ke; r++)
            {
                var line = new StringBuilder();
                foreach (int colIdx in new[] { r, r + ke, r + kee })
                {
                    if (colIdx >= nk) continue;
                    var item = divRows[colIdx];
                    line.Append($" {item.Num,3} {item.Name}{item.DivCfs,5}{item.StorCfs,5}{item.UsedAf,6}{item.RmngAf,7}");
                }
                sb.AppendLine(line.ToString());
            }
        }
    }
}
