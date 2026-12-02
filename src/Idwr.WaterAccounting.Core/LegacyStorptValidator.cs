using System.Globalization;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public record StorptComparisonRow(
    int Year,
    string SpaceholderName,
    double LegacyStorptEndAf,
    double EngineEndAf,
    double VarianceAf
);

public record RtsBenchmarkRow(
    int Year,
    double LegacyPeakStorageAf,
    double CleanPeakStorageAf,
    double LegacyPassThroughAf,
    double CleanPassThroughAf,
    double PassThroughDeltaAf,
    double LegacyEndStorageAf,
    double CleanEndStorageAf
);

public static partial class LegacyStorptValidator
{
    [GeneratedRegex(@"^\s*(?:\d+\s+)?([A-Z][A-Z0-9\s\.\-/&]{2,34}?)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)\s+(-?\d+\.\d)", RegexOptions.Multiline)]
    private static partial Regex StorptUserRowRegex();

    public static List<StorptComparisonRow> ValidateAgainstStorpt(
        BasinConfiguration basin,
        string dataDir,
        int startYear = 1986,
        int endYear = 2015)
    {
        var results = new List<StorptComparisonRow>();
        for (int yr = startYear; yr <= endYear; yr++)
        {
            string yf = Path.Combine(dataDir, yr.ToString("D4"));
            if (!Directory.Exists(yf)) continue;

            var storpt = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "storpt").FirstOrDefault();
            if (string.IsNullOrEmpty(storpt.Content)) continue;

            bool isBoise = basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase);
            var run = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.NestedDownstream, 5, true, SlidingScaleConfig.BoiseDefault(isBoise));
            if (run is null) continue;

            var legacyMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in StorptUserRowRegex().Matches(storpt.Content))
            {
                string rawName = Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", "_").ToUpperInvariant();
                if (rawName.Contains("TOTAL") || rawName.Contains("RESERVOIR") || rawName.Contains("SPACEHOLDER")) continue;
                if (double.TryParse(m.Groups[5].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double endVal))
                    legacyMap[rawName] = endVal;
            }

            var userEndMap = run.Ledger.Last().Balances
                .GroupBy(kv => kv.Key.Split("__").First())
                .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Value), 1));
            foreach (var (engUser, engEnd) in userEndMap)
            {
                string key = engUser.ToUpperInvariant();
                string? matchKey = legacyMap.ContainsKey(key)
                    ? key
                    : legacyMap.Keys.FirstOrDefault(k => k.Contains(key) || key.Contains(k));
                if (matchKey is not null)
                {
                    double legVal = legacyMap[matchKey];
                    results.Add(new StorptComparisonRow(yr, engUser, Math.Round(legVal, 1), engEnd, Math.Round(engEnd - legVal, 1)));
                }
            }
        }
        return results;
    }

    public static List<RtsBenchmarkRow> CompareLegacyVsCleanRts(
        BasinConfiguration basin,
        string dataDir,
        string cleanRtsPath,
        int startYear = 1986,
        int endYear = 2015)
    {
        var rows = new List<RtsBenchmarkRow>();
        for (int yr = startYear; yr <= endYear; yr++)
        {
            var legRun = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.NestedDownstream, 5, true, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase)), null);
            var clnRun = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.NestedDownstream, 5, true, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase)), cleanRtsPath);
            if (legRun is null || clnRun is null) continue;

            rows.Add(new RtsBenchmarkRow(
                yr,
                legRun.PeakPhysStorageAf,
                clnRun.PeakPhysStorageAf,
                legRun.TotalPassThroughAf,
                clnRun.TotalPassThroughAf,
                Math.Round(clnRun.TotalPassThroughAf - legRun.TotalPassThroughAf, 1),
                legRun.EndingPhysStorageAf,
                clnRun.EndingPhysStorageAf
            ));
        }
        return rows;
    }
}





