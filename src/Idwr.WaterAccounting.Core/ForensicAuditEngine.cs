using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public record ForensicAnomaly(string BasinId, int WaterYear, string DateOrTransition, int StationId, string SpaceholderName, string CheckType, double ExpectedAf, double ActualAf, double DeltaAf, string Severity, string Details);
public record BasinForensicSummary(string BasinId, int YearsFound, int TotalAnomalies, int CarryoverJumps, int NegativeStarts, int PhysicalVsPaperBounds, int RRecordGlitches, int EngineVsStorptDeltas, double MaxAbsDeltaAf);

public static partial class ForensicAuditEngine
{
    [GeneratedRegex(@"^\s*(\d{8})\s+([A-Z0-9][A-Z0-9\s\.\-/&'#()]{1,28}?)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)", RegexOptions.Multiline)]
    private static partial Regex StorptTable5Regex();

    [GeneratedRegex(@"^\s*(\d{8})\s+([A-Z0-9][A-Z0-9\s\.\-/&'#()]{1,24}?)\s+(?:-?\d+(?:\.\d+)?(?:\s+[a-z]{1,2}\))?\s+){7,18}(-?\d+\.\d+)(?:\s+[a-z]{1,2}\))?\s*$")]
    private static partial Regex SnkstoCarryoverRegex();

    [GeneratedRegex(@"^\s*(\d{8}).{22}\s*(-?\d+\.\d)\s*(-?\d+\.\d)\s*(-?\d+\.\d)\s*(-?\d+\.\d)\s*(-?\d+\.\d)")]
    private static partial Regex RawSignedStocryRegex();

    public static List<BasinForensicSummary> RunAllBasins(IEnumerable<(BasinConfiguration Basin, string DataDir)> basins, int startYear = 1985, int endYear = 2015, double toleranceAf = 1.0, string reportsDir = "basins/reports")
    {
        Directory.CreateDirectory(reportsDir);
        var summaries = new List<BasinForensicSummary>();
        var allAnomalies = new List<ForensicAnomaly>();

        foreach (var (basin, dataDir) in basins)
        {
            if (!Directory.Exists(dataDir)) { Console.WriteLine($"[WARN] Skipping {basin.BasinId}: {dataDir}"); continue; }
            Console.WriteLine($"[FORENSIC AUDIT] Scanning {basin.BasinId} ({startYear}-{endYear})...");
            var anomalies = AuditBasin(basin, dataDir, startYear, endYear, toleranceAf);
            allAnomalies.AddRange(anomalies);

            var csv = new StringBuilder("BasinId,WaterYear,DateOrTransition,StationId,SpaceholderName,CheckType,ExpectedAf,ActualAf,DeltaAf,Severity,Details\n");
            foreach (var r in anomalies)
                csv.AppendLine($"{r.BasinId},{r.WaterYear},{r.DateOrTransition},{r.StationId},\"{r.SpaceholderName.Replace("\"", "\"\"")}\",{r.CheckType},{r.ExpectedAf:F2},{r.ActualAf:F2},{r.DeltaAf:F2},{r.Severity},\"{r.Details.Replace("\"", "\"\"")}\"");
            File.WriteAllText(Path.Combine(reportsDir, $"forensic_audit_{basin.BasinId}_anomalies.csv"), csv.ToString());

            summaries.Add(new BasinForensicSummary(basin.BasinId,
                Enumerable.Range(startYear, endYear - startYear + 1).Count(y => Directory.Exists(Path.Combine(dataDir, y.ToString("D4")))),
                anomalies.Count, anomalies.Count(a => a.CheckType == "CARRYOVER_DISCONTINUITY"),
                anomalies.Count(a => a.CheckType == "NEGATIVE_STARTING_CARRYOVER"),
                anomalies.Count(a => a.CheckType is "PHYSICAL_EXCEEDS_CONTRACT_CAP" or "CARRYOVER_EXCEEDS_PHYS_DAY1"),
                anomalies.Count(a => a.CheckType == "R_RECORD_SPIKE_OR_DROP"),
                anomalies.Count(a => a.CheckType == "ENGINE_VS_STORPT_VARIANCE"),
                anomalies.Count > 0 ? anomalies.Max(a => Math.Abs(a.DeltaAf)) : 0.0));
        }

        var md = new StringBuilder($"# IDWR 5-Basin Historical Fortran Forensic Audit ({startYear}-{endYear})\n\n| Basin ID | Years | Total Flags | Carryover Jumps | Negative Starts | Phys vs. Paper | R-Record Spikes | Engine vs. STORPT | Max Delta (AF) |\n| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |\n");
        foreach (var s in summaries)
            md.AppendLine($"| `{s.BasinId}` | {s.YearsFound} | {s.TotalAnomalies} | {s.CarryoverJumps} | {s.NegativeStarts} | {s.PhysicalVsPaperBounds} | {s.RRecordGlitches} | {s.EngineVsStorptDeltas} | {s.MaxAbsDeltaAf:N1} |");
        md.AppendLine("\n## Top 30 Largest Anomalies\n| Basin | WY | Transition / Date | Station | Spaceholder | Check Type | Expected (AF) | Actual (AF) | Delta (AF) |\n| :--- | :---: | :--- | :---: | :--- | :--- | :---: | :---: | :---: |");
        foreach (var a in allAnomalies.OrderByDescending(x => Math.Abs(x.DeltaAf)).Take(30))
            md.AppendLine($"| `{a.BasinId}` | {a.WaterYear} | {a.DateOrTransition} | {a.StationId} | {a.SpaceholderName} | `{a.CheckType}` | {a.ExpectedAf:N1} | {a.ActualAf:N1} | {a.DeltaAf:N1} |");
        File.WriteAllText(Path.Combine(reportsDir, "forensic_audit_all_basins_summary.md"), md.ToString());
        return summaries;
    }
    public static List<ForensicAnomaly> AuditBasin(BasinConfiguration basin, string dataDir, int startYear = 1985, int endYear = 2015, double toleranceAf = 1.0)
    {
        var anomalies = new List<ForensicAnomaly>();
        double maxCeiling = Math.Max(basin.Spaceholders.Sum(s => s.TierCapacitiesAf.Values.Sum()) + basin.WinterWaterSavingsCapAf, basin.Reservoirs.Sum(r => r.ContractCapacityAf));
        Dictionary<int, double>? prevStorptEnd = null;
        int prevYear = -1;

        for (int yr = startYear; yr <= endYear; yr++)
        {
            string yf = Path.Combine(dataDir, yr.ToString("D4"));
            if (!Directory.Exists(yf)) continue;

            var stocryByStn = ParseRawStocry(yf);
            foreach (var (stn, tiers) in stocryByStn)
                foreach (var (tier, val) in tiers.Where(kv => kv.Value < -toleranceAf))
                    anomalies.Add(new ForensicAnomaly(basin.BasinId, yr, $"WY{yr}-NOV01", stn, $"{basin.StationNames.GetValueOrDefault(stn, $"USER_{stn}")} (T{tier})", "NEGATIVE_STARTING_CARRYOVER", 0.0, val, val, "HIGH", "Negative starting balance in legacy .STOCRY/.CRY"));

            var currStocrySum = stocryByStn.ToDictionary(kv => kv.Key, kv => kv.Value.Values.Sum());
            if (prevStorptEnd is { Count: > 0 } && currStocrySum.Count > 0)
            {
                foreach (int stn in prevStorptEnd.Keys.Union(currStocrySum.Keys))
                {
                    double endPrev = prevStorptEnd.GetValueOrDefault(stn, 0.0), startCurr = currStocrySum.GetValueOrDefault(stn, 0.0), delta = startCurr - endPrev;
                    if (Math.Abs(delta) > toleranceAf)
                        anomalies.Add(new ForensicAnomaly(basin.BasinId, yr, $"WY{prevYear}->WY{yr}", stn, basin.StationNames.GetValueOrDefault(stn, $"USER_{stn}"), "CARRYOVER_DISCONTINUITY", endPrev, startCurr, delta, Math.Abs(delta) > 5000.0 ? "HIGH" : "MEDIUM", "Oct 31 STORPT != Nov 1 STOCRY"));
                }
            }

            var hstFiles = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "hst").ToList();
            if (hstFiles.Count > 0)
            {
                var (_, physByDate, _) = LegacyFortranParser.ParseHst(string.Join("\n", hstFiles.Select(f => f.Content)), yr, basin);
                var days = physByDate.OrderBy(kv => kv.Key).ToList();
                if (days.Count > 0)
                {
                    double stocryPosSum = currStocrySum.Values.Where(v => v > 0).Sum();
                    if (stocryPosSum > days[0].Value + toleranceAf)
                        anomalies.Add(new ForensicAnomaly(basin.BasinId, yr, days[0].Key.ToString("yyyy-MM-dd"), 0, "BASIN_SYSTEM", "CARRYOVER_EXCEEDS_PHYS_DAY1", days[0].Value, stocryPosSum, stocryPosSum - days[0].Value, "HIGH", "Positive STOCRY sum > Day-1 physical storage"));

                    double? prevPhys = null; DateOnly? prevD = null;
                    foreach (var (d, phys) in days)
                    {
                        if (maxCeiling > 0 && phys > maxCeiling + toleranceAf)
                            anomalies.Add(new ForensicAnomaly(basin.BasinId, yr, d.ToString("yyyy-MM-dd"), 0, "BASIN_RESERVOIRS", "PHYSICAL_EXCEEDS_CONTRACT_CAP", maxCeiling, phys, phys - maxCeiling, "MEDIUM", "Physical storage > basin contract cap"));
                        if (prevPhys.HasValue && prevD.HasValue && (d.DayNumber - prevD.Value.DayNumber) <= 2 && Math.Abs(phys - prevPhys.Value) > 150_000.0)
                            anomalies.Add(new ForensicAnomaly(basin.BasinId, yr, d.ToString("yyyy-MM-dd"), 0, "BASIN_RESERVOIRS", "R_RECORD_SPIKE_OR_DROP", prevPhys.Value, phys, phys - prevPhys.Value, "HIGH", "Single-day R-record jump > 150,000 AF"));
                        prevPhys = phys; prevD = d;
                    }
                }
            }
            prevStorptEnd = ParseStorptEnd(yf);
            prevYear = yr;
        }

        foreach (var r in LegacyStorptValidator.ValidateAgainstStorpt(basin, dataDir, startYear, endYear).Where(x => Math.Abs(x.VarianceAf) > toleranceAf))
            anomalies.Add(new ForensicAnomaly(basin.BasinId, r.Year, $"WY{r.Year}-OCT31", r.StationId, r.SpaceholderName, "ENGINE_VS_STORPT_VARIANCE", r.LegacyStorptEndAf, r.EngineEndAf, r.VarianceAf, Math.Abs(r.VarianceAf) > 5000.0 ? "HIGH" : "MEDIUM", ".NET 8 end balance != historical STORPT"));

        return anomalies;
    }

    private static Dictionary<int, Dictionary<int, double>> ParseRawStocry(string yf)
    {
        var res = new Dictionary<int, Dictionary<int, double>>();
        var f = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "stocry").FirstOrDefault();
        if (string.IsNullOrEmpty(f.Content)) f = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "cry").FirstOrDefault();
        if (string.IsNullOrEmpty(f.Content)) f = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "ind").Where(x => x.Name.Contains("CAN", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Name.Contains("Final", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
        if (string.IsNullOrEmpty(f.Content)) return res;
        foreach (var line in f.Content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = RawSignedStocryRegex().Match(line);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
            var tiers = new Dictionary<int, double>();
            for (int t = 1; t <= 5; t++)
                if (double.TryParse(m.Groups[t + 1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) && Math.Abs(v) > 0.001) tiers[t] = v;
            if (tiers.Count > 0) res[stn] = tiers;
        }
        return res;
    }

    private static Dictionary<int, double> ParseStorptEnd(string yf)
    {
        var map = new Dictionary<int, double>();
        string? c = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "storpt").FirstOrDefault().Content
            ?? LegacyBasinBuilder.EnumerateLegacyFiles(yf, "rpt").Where(f => f.Name.Contains("sto", StringComparison.OrdinalIgnoreCase) && !f.Name.Contains("doa", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Name.Contains("final", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Name.Length).FirstOrDefault().Content;
        if (string.IsNullOrEmpty(c)) return map;

        if (c.Contains("STORED WATER ACCOUNTS -", StringComparison.OrdinalIgnoreCase))
        {
            int t21 = c.IndexOf("TABLE 21", StringComparison.OrdinalIgnoreCase), t29 = c.IndexOf("TABLE 29", StringComparison.OrdinalIgnoreCase);
            foreach (var line in ((t21 >= 0 && t29 > t21) ? c[t21..t29] : c).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = SnkstoCarryoverRegex().Match(line);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int stn) && !m.Groups[2].Value.Contains("TOTAL", StringComparison.OrdinalIgnoreCase) && double.TryParse(m.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                    map[stn] = v;
            }
        }
        else
        {
            int t5 = c.IndexOf("OCTOBER 31", StringComparison.OrdinalIgnoreCase);
            if (t5 < 0) t5 = c.IndexOf("TABLE  5", StringComparison.OrdinalIgnoreCase);
            foreach (Match m in StorptTable5Regex().Matches(t5 >= 0 ? c[t5..] : c))
                if (int.TryParse(m.Groups[1].Value, out int stn) && !m.Groups[2].Value.Contains("TOTAL", StringComparison.OrdinalIgnoreCase) && double.TryParse(m.Groups[5].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                    map[stn] = v;
        }
        return map;
    }
}







