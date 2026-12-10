using System.Globalization;
using System.Text;

namespace Idwr.WaterAccounting.Core.Reporting;

public static class LegacyStoreReportWriter
{
    public static void WriteStoreReport(
        BasinConfiguration basin,
        IEnumerable<YearlyRunSummary> summaries,
        string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var sb = new StringBuilder();
        string runDate = DateTime.Now.ToString("dd-MMM-yy", CultureInfo.InvariantCulture).ToUpperInvariant();

        foreach (var yr in summaries.OrderBy(s => s.Year))
        {
            AppendYearStoreReport(sb, basin, yr, runDate);
        }

        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
    }

    private static void AppendYearStoreReport(
        StringBuilder sb,
        BasinConfiguration basin,
        YearlyRunSummary yr,
        string runDate)
    {
        var firstDay = yr.Ledger.FirstOrDefault();
        var lastDay = yr.Ledger.LastOrDefault();
        if (firstDay is null || lastDay is null) return;

        var userTotals = new List<(int Id, string Name, int ReachIdx, double SpaceAf, double AllocAf, double UsedAf, double EndAf)>();

        var firstUserBal = firstDay.Balances
            .GroupBy(kv => kv.Key.Split("__")[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Value), StringComparer.OrdinalIgnoreCase);

        var endUserBal = lastDay.Balances
            .GroupBy(kv => kv.Key.Split("__")[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Value), StringComparer.OrdinalIgnoreCase);

        var usedByStn = new Dictionary<int, double>();
        foreach (var day in yr.Ledger)
        {
            if (day.StationDiversionsAf is null) continue;
            foreach (var (stn, divAf) in day.StationDiversionsAf)
            {
                double nfAf = day.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0;
                double stDraw = Math.Max(0.0, divAf - nfAf);
                usedByStn[stn] = usedByStn.GetValueOrDefault(stn) + stDraw;
            }
        }

        foreach (var sh in basin.Spaceholders.OrderBy(s => s.ReachIndex).ThenBy(s => s.StationId))
        {
            string key = $"USER_{sh.StationId}";
            double spaceAf = sh.TierCapacitiesAf.Values.Sum();
            double allocAf = firstUserBal.TryGetValue(key, out double fb) ? fb : Math.Min(spaceAf, yr.PeakPhysStorageAf);
            double endAf = endUserBal.TryGetValue(key, out double eb) ? eb : yr.EndingUserBalances.GetValueOrDefault(key, 0.0);
            double usedAf = usedByStn.GetValueOrDefault(sh.StationId, Math.Max(0.0, allocAf - endAf));
            userTotals.Add((sh.StationId, sh.Name, sh.ReachIndex, spaceAf, allocAf, usedAf, endAf));
        }

        // PAGE 1: RESERVOIR SPACE, FILL, EVAPORATION AND YIELD (SNKSTO FORMAT 100-130)
        sb.AppendLine($"\f{new string(' ', 114)}{runDate}");
        sb.AppendLine();
        sb.AppendLine($"{new string(' ', 42)}{yr.Year} {basin.BasinName.ToUpperInvariant()} STORED WATER BY RESERVOIR");
        sb.AppendLine($"{new string(' ', 54)}(ACRE-FEET)");
        sb.AppendLine();
        sb.AppendLine($"{new string(' ', 31)}RESERVOIR{new string(' ', 14)}SPACE{new string(' ', 8)}FILL{new string(' ', 1)}EVAPORATION{new string(' ', 7)}YIELD");
        sb.AppendLine();

        double totSpace = 0, totFill = 0, totEvap = 0, totYield = 0;
        var reservoirs = basin.Reservoirs.Count > 0
            ? basin.Reservoirs
            : new List<ReservoirDefinition> { new(0, basin.BasinName, 1, 1, userTotals.Sum(u => u.SpaceAf)) };

        double basinSpaceSum = Math.Max(1.0, reservoirs.Sum(r => r.ContractCapacityAf));
        foreach (var res in reservoirs)
        {
            double share = res.ContractCapacityAf / basinSpaceSum;
            double sp = res.ContractCapacityAf;
            double fl = Math.Min(sp, yr.TotalResNfAccrualAf * share + firstDay.PhysStorageAf * share);
            double ev = 0.0;
            double yd = Math.Max(0.0, fl - ev);
            totSpace += sp; totFill += fl; totEvap += ev; totYield += yd;

            string rName = (res.Name.Length > 14 ? res.Name[..14] : res.Name).PadRight(14);
            sb.AppendLine($"{new string(' ', 31)}{rName}  {sp,12:F1}{fl,12:F1}{ev,12:F1}{yd,12:F1}");
        }
        sb.AppendLine();
        sb.AppendLine($"{new string(' ', 31)}TOTAL           {totSpace,12:F1}{totFill,12:F1}{totEvap,12:F1}{totYield,12:F1}");

        // PART 1 & PART 2: REACH & USER ALLOCATION TABLES (SNKSTO SUBROUTINE TABLE)
        for (int part = 1; part <= 2; part++)
        {
            sb.AppendLine($"\f{new string(' ', 57)}PART {part,2}{new string(' ', 59)}{runDate}");
            sb.AppendLine();
            string title = part == 1
                ? $"{yr.Year} {basin.BasinName.ToUpperInvariant()} RESERVOIR SPACE BY USER ASSUMING FULL RESERVOIRS (ACRE-FEET)"
                : $"{yr.Year} {basin.BasinName.ToUpperInvariant()} RESERVOIR STORAGE BY USER AFTER PERCENT FILL AND EVAPORATION (ACRE-FEET)";
            sb.AppendLine($"{new string(' ', 15)}{title}");
            sb.AppendLine();
            sb.AppendLine(" NUMBER   USER               SPACE/ALLOC   RENTAL POOL         TOTAL");
            sb.AppendLine();

            double gSpace = 0, gRental = 0, gTotal = 0;
            foreach (var u in userTotals)
            {
                double val = part == 1 ? u.SpaceAf : u.AllocAf;
                double rental = 0.0;
                double tot = val + rental;
                gSpace += val; gRental += rental; gTotal += tot;
                string uName = (u.Name.Length > 14 ? u.Name[..14] : u.Name).PadRight(14);
                sb.AppendLine($" {u.Id,8} {uName} {val,13:F1} {rental,13:F1} {tot,13:F1}");
            }
            sb.AppendLine();
            sb.AppendLine($"          TOTAL          {gSpace,13:F1} {gRental,13:F1} {gTotal,13:F1}");
        }

        // TABLE 21: STORED WATER ACCOUNTS SUMMARY BY USER (SNKSTO SUBROUTINE TABL2 FORMAT 510-530)
        sb.AppendLine($"\f{new string(' ', 122)}{runDate}");
        sb.AppendLine();
        sb.AppendLine($"{new string(' ', 17)}TABLE  21.  SUMMARY BY USER OF {yr.Year} STORED WATER ACCOUNTS IN {basin.BasinName.ToUpperInvariant()} (ACRE-FEET)");
        sb.AppendLine();
        sb.AppendLine("                                            STORAGE OR                       RETURN TO");
        sb.AppendLine("                                           RENTAL POOL           REVERTED TO SPACEHOLDER");
        sb.AppendLine("                               STORAGE     PURCHASE,     STORAGE RENTAL POOL        FROM                    ADJUST-       EXCESS       CARRY-");
        sb.AppendLine("    NUMBER   NAME            ALLOCATED    SUPPLY (-)        USED   FROM USER RENTAL POOL     BALANCE          MENT         USED         OVER");
        sb.AppendLine();

        double tAlloc = 0, tUsed = 0, tBal = 0, tExcs = 0, tCryo = 0;
        foreach (var u in userTotals)
        {
            double rawBal = u.AllocAf - u.UsedAf;
            double excess = rawBal < 0 ? -rawBal : 0.0;
            double cryo = u.EndAf;
            tAlloc += u.AllocAf; tUsed += u.UsedAf; tBal += Math.Max(0.0, rawBal); tExcs += excess; tCryo += cryo;

            string uName = (u.Name.Length > 14 ? u.Name[..14] : u.Name).PadRight(14);
            sb.AppendLine($"    {u.Id,8} {uName}  {u.AllocAf,9:F1}  {0.0,9:F1}  {u.UsedAf,9:F1}  {0.0,9:F1}  {0.0,9:F1}  {Math.Max(0.0, rawBal),9:F1}  {0.0,9:F1}  {excess,9:F1}  {cryo,9:F1}");
        }
        sb.AppendLine();
        sb.AppendLine($"     TOTAL                   {tAlloc,9:F1}  {0.0,9:F1}  {tUsed,9:F1}  {0.0,9:F1}  {0.0,9:F1}  {tBal,9:F1}  {0.0,9:F1}  {tExcs,9:F1}  {tCryo,9:F1}");

        // SYSTEM TOTAL CARRYOVER FOOTER (SNKSTO FORMAT 642-644)
        sb.AppendLine();
        sb.AppendLine($"{new string(' ', 34)}{yr.Year} {basin.BasinName.ToUpperInvariant()} RESERVOIR CARRYOVER - SYSTEM TOTAL (ACRE-FEET)");
        sb.AppendLine();
        double unalloc = Math.Max(0.0, yr.EndingPhysStorageAf - tCryo);
        sb.AppendLine($"{new string(' ', 54)}ALLOCATED        - {tCryo,10:F1}");
        sb.AppendLine($"{new string(' ', 54)}UNALLOCATED      - {unalloc,10:F1}");
        sb.AppendLine();
        sb.AppendLine($"{new string(' ', 54)}TOTAL SYSTEM     - {yr.EndingPhysStorageAf,10:F1}");
    }
}
