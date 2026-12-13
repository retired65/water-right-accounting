using System.Globalization;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public record StorptComparisonRow(int Year, int StationId, string SpaceholderName, double LegacyStorptEndAf, double EngineEndAf, double VarianceAf);
public record RtsBenchmarkRow(int Year, double LegacyPeakStorageAf, double CleanPeakStorageAf, double LegacyPassThroughAf, double CleanPassThroughAf, double PassThroughDeltaAf, double LegacyEndStorageAf, double CleanEndStorageAf);

public static partial class LegacyStorptValidator
{
    [GeneratedRegex(@"^\s*(\d{8})\s+([A-Z0-9][A-Z0-9\s\.\-/&'#()]{1,28}?)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)", RegexOptions.Multiline)]
    private static partial Regex StorptTable5StationRegex();

    [GeneratedRegex(@"^\s*(\d{8})\s+([A-Z0-9][A-Z0-9\s\.\-/&'#()]{1,28}?)\s+(?:-?\d+(?:\.\d+)?(?:\s+[a-z]{1,2}\))?\s+){7,18}(-?\d+\.\d+)(?:\s+[a-z]{1,2}\))?\s*$")]
    private static partial Regex SnkstoCarryoverRegex();

    public static List<StorptComparisonRow> ValidateAgainstStorpt(BasinConfiguration basin, string dataDir, int startYear = 1986, int endYear = 2015, IReadOnlyList<WatermasterTransaction>? adjustments = null, List<WatermasterAuditEntry>? auditOut = null, ReconciliationMode recMode = ReconciliationMode.NestedDownstream, bool useLags = true, bool? slidingScaleOverride = null, string? rtsOverride = null, string? rentalLeases = null, RiverNetwork? network = null, bool isContinuous = false)
    {
        var results = new List<StorptComparisonRow>();
        for (int yr = startYear; yr <= endYear; yr++)
        {
            string yf = Path.Combine(dataDir, yr.ToString("D4"));
            if (!Directory.Exists(yf)) continue;

            string? content = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "storpt").FirstOrDefault().Content;
            if (string.IsNullOrEmpty(content))
                content = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "rpt")
                    .Where(f => f.Name.Contains("sto", StringComparison.OrdinalIgnoreCase) && !f.Name.Contains("doa", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.Name.Contains("final", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(f => f.Name.Length)
                    .FirstOrDefault().Content;
            if (string.IsNullOrEmpty(content)) continue;

            bool isBoise = basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase);
            var run = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.NestedDownstream, 5, true, SlidingScaleConfig.BoiseDefault(isBoise), adjustments: adjustments?.Where(t => t.WaterYear == yr).ToList(), adjustmentAuditOut: auditOut);
            if (run is null) continue;

            var legacyByStn = new Dictionary<int, (string Name, double Oct31Af)>();
            if (basin.BasinId.Contains("snake", StringComparison.OrdinalIgnoreCase) || content.Contains("STORED WATER ACCOUNTS", StringComparison.OrdinalIgnoreCase))
            {
                int octIdx = content.IndexOf("13032450", content.Length / 2);
                if (octIdx < 0) octIdx = content.LastIndexOf("CARRYOVER", StringComparison.OrdinalIgnoreCase);
                string sect = octIdx >= 0 ? content[octIdx..] : content;
                foreach (var rawLine in sect.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var m = SnkstoCarryoverRegex().Match(rawLine);
                    if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
                    string name = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ");
                    if (!name.Contains("TOTAL", StringComparison.OrdinalIgnoreCase) && double.TryParse(m.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double carryVal))
                        legacyByStn[stn] = (name, carryVal);
                }
            }
            else
            {
                int t5Idx = content.IndexOf("OCTOBER 31", StringComparison.OrdinalIgnoreCase);
                if (t5Idx < 0) t5Idx = content.IndexOf("TABLE 5", StringComparison.OrdinalIgnoreCase);
                foreach (Match m in StorptTable5StationRegex().Matches(t5Idx >= 0 ? content[t5Idx..] : content))
                {
                    if (!int.TryParse(m.Groups[1].Value, out int stn)) continue;
                    string name = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ");
                    if (!name.Contains("TOTAL", StringComparison.OrdinalIgnoreCase) && double.TryParse(m.Groups[5].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double oct31Val))
                        legacyByStn[stn] = (name, oct31Val);
                }
            }

            var userEndMap = run.Ledger.Last().Balances.GroupBy(kv => kv.Key.Split("__").First()).ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Value), 1));
            foreach (var (engUser, engEnd) in userEndMap)
                if (engUser.StartsWith("USER_", StringComparison.OrdinalIgnoreCase) && int.TryParse(engUser.AsSpan(5), out int stn) && legacyByStn.TryGetValue(stn, out var legStn))
                    results.Add(new StorptComparisonRow(yr, stn, $"{stn} {legStn.Name}", Math.Round(legStn.Oct31Af, 1), engEnd, Math.Round(engEnd - legStn.Oct31Af, 1)));
        }
        return results;
    }

    public static List<RtsBenchmarkRow> CompareLegacyVsCleanRts(BasinConfiguration basin, string dataDir, string cleanRtsPath, int startYear = 1986, int endYear = 2015)
    {
        var rows = new List<RtsBenchmarkRow>();
        for (int yr = startYear; yr <= endYear; yr++)
        {
            var legRun = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.NestedDownstream, 5, true, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase)), null);
            var clnRun = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.NestedDownstream, 5, true, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase)), cleanRtsPath);
            if (legRun is not null && clnRun is not null)
                rows.Add(new RtsBenchmarkRow(yr, legRun.PeakPhysStorageAf, clnRun.PeakPhysStorageAf, legRun.TotalPassThroughAf, clnRun.TotalPassThroughAf, Math.Round(clnRun.TotalPassThroughAf - legRun.TotalPassThroughAf, 1), legRun.EndingPhysStorageAf, clnRun.EndingPhysStorageAf));
        }
        return rows;
    }
}











