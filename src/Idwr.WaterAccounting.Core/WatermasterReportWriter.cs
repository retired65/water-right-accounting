using System.Text;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public static class WatermasterReportWriter
{
    public static Dictionary<int, string> BuildCanalNameLookup(BasinConfiguration basin, string? dataDir = null)
    {
        var map = basin.Spaceholders.Where(s => s.StationId > 0)
            .GroupBy(s => s.StationId)
            .ToDictionary(g => g.Key, g => g.First().Name);

        if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir))
            return map;

        var rx = new Regex(@"^\s*(\d{7,8})\s+([A-Z][A-Z0-9\s\.\-/&'\(\)]{2,36}?)(?:\s{2,}|\s+\d)", RegexOptions.Multiline);
        foreach (var ext in new[] { "*.rts", "*.wmrpt", "*.can", "*.divttl" })
        {
            var file = Directory.EnumerateFiles(dataDir, ext, SearchOption.AllDirectories).FirstOrDefault();
            if (file is null) continue;
            foreach (Match m in rx.Matches(File.ReadAllText(file)))
            {
                if (int.TryParse(m.Groups[1].Value, out int stn))
                {
                    string clean = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ");
                    if (clean.Length >= 3 && (!map.TryGetValue(stn, out var cur) || cur.StartsWith("USER_") || cur.StartsWith("STN_")))
                        map[stn] = clean;
                }
            }
        }
        return map;
    }

    public static string WriteMarkdownReport(
        BasinConfiguration basin,
        IReadOnlyList<YearlyRunSummary> runs,
        string outputPath,
        bool directedNetworkUsed = false,
        string? dataDir = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
        var nameLookup = BuildCanalNameLookup(basin, dataDir);
        string ResolveName(string raw)
        {
            var m = Regex.Match(raw, @"^(?:USER_|STN_)(\d+)$", RegexOptions.IgnoreCase);
            return (m.Success && int.TryParse(m.Groups[1].Value, out int id) && nameLookup.TryGetValue(id, out var n)) ? n : raw;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"# IDWR Watermaster Accounting Report — {basin.BasinName} (`{basin.BasinId}`)");
        sb.AppendLine();
        sb.AppendLine($"* **Generated:** {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"* **Routing Engine:** {(directedNetworkUsed ? "Directed Recursive Branch Network" : "Legacy Reach-Lumped Mass Balance")}");
        sb.AppendLine($"* **Reaches:** {basin.Reaches.Count} | **Reservoirs:** {basin.Reservoirs.Count} | **Spaceholders:** {basin.Spaceholders.Count}");
        sb.AppendLine();

        sb.AppendLine("## 1. Annual Reservoir & Natural Flow Summary");
        sb.AppendLine();
        sb.AppendLine("| Water Year | Days | Allocation Peak Date | Peak Physical Storage (AF) | Reservoir NF Accrual (AF) | Outlet Pass-Through (AF) | Flood Release (AF) | Ending Storage (AF) |");
        sb.AppendLine("|---:|---:|:---:|---:|---:|---:|---:|---:|");
        foreach (var r in runs.OrderBy(x => x.Year))
            sb.AppendLine($"| {r.Year} | {r.DaysSimulated} | {r.DayOfAllocationPeak:yyyy-MM-dd} | {r.PeakPhysStorageAf:N1} | {r.TotalResNfAccrualAf:N1} | {r.TotalPassThroughAf:N1} | {r.Ledger.Sum(x => x.FloodReleaseAf):N1} | {r.EndingPhysStorageAf:N1} |");
        sb.AppendLine();

        if (runs.Count > 0)
        {
            var latest = runs.OrderBy(x => x.Year).Last();
            sb.AppendLine($"## 2. Ending Spaceholder Storage Balances ({latest.Year})");
            sb.AppendLine();
            sb.AppendLine("| Spaceholder / Pool | Ending Balance (AF) |");
            sb.AppendLine("|:---|---:|");
            foreach (var (user, bal) in latest.EndingUserBalances.OrderByDescending(kv => kv.Value))
                sb.AppendLine($"| {ResolveName(user)} | {bal:N1} |");
            sb.AppendLine();

            var stnTotals = new Dictionary<int, (double Div, double Nf)>();
            foreach (var day in latest.Ledger)
            {
                if (day.StationDiversionsAf is null) continue;
                foreach (var (stn, div) in day.StationDiversionsAf)
                {
                    double nf = day.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0;
                    var cur = stnTotals.GetValueOrDefault(stn);
                    stnTotals[stn] = (cur.Div + div, cur.Nf + nf);
                }
            }

            if (stnTotals.Count > 0)
            {
                sb.AppendLine($"## 3. Top Diversions: Natural Flow vs. Storage Supply ({latest.Year})");
                sb.AppendLine();
                sb.AppendLine("| Station ID | Diversion Name | Measured Diversion (AF) | Natural Flow Alloc (AF) | Storage Draw (AF) |");
                sb.AppendLine("|---:|:---|---:|---:|---:|");
                foreach (var (stn, tot) in stnTotals.OrderByDescending(kv => kv.Value.Div).Take(25))
                {
                    string label = nameLookup.GetValueOrDefault(stn, $"STN_{stn}");
                    double draw = Math.Max(0.0, tot.Div - tot.Nf);
                    sb.AppendLine($"| {stn} | {label} | {tot.Div:N1} | {tot.Nf:N1} | {draw:N1} |");
                }
            }
        }

        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
        return outputPath;
    }
}
