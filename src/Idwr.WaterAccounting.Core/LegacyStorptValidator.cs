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

    public static List<StorptComparisonRow> ValidateAgainstStorpt(BasinConfiguration basin, string dataDir, int startYear = 1986, int endYear = 2015, IReadOnlyList<WatermasterTransaction>? adjustments = null, List<WatermasterAuditEntry>? auditOut = null, ReconciliationMode recMode = ReconciliationMode.StorageReport, bool useLags = true, bool? slidingScaleOverride = null, string? rtsOverride = null, string? rentalLeases = null, RiverNetwork? network = null, bool isContinuous = false, IReadOnlyList<StorageChangeEvent>? storageChanges = null, bool printAllotmentUseSplit = false)
    {
        var results = new List<StorptComparisonRow>();
        for (int yr = startYear; yr <= endYear; yr++)
        {
            string yf = Path.Combine(dataDir, yr.ToString("D4"));
            if (!Directory.Exists(yf)) continue;

            string? content = LegacySpaceholderLoader.FindStorageReportContent(dataDir, yr);
            if (string.IsNullOrEmpty(content)) continue;

            bool isBoise = basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase);
            if (basin.UseLegacyBoiseFillCounters) LegacySpaceholderLoader.ImportContractSpaceFromStorpt(basin, dataDir, yr); // contract space varies by year
            var run = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.StorageReport, 5, true, SlidingScaleConfig.BoiseDefault(isBoise), adjustments: adjustments?.Where(t => t.WaterYear == yr).ToList(), adjustmentAuditOut: auditOut, storageChanges: storageChanges);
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

            if (printAllotmentUseSplit) // allotment (Table 5 beginning storage vs balance after allocation) vs season use (.STOUSE)
            {
                var begByStn = new Dictionary<int, double>();
                int t5 = content.IndexOf("OCTOBER 31", StringComparison.OrdinalIgnoreCase);
                foreach (Match m in StorptTable5StationRegex().Matches(t5 >= 0 ? content[t5..] : content))
                    if (int.TryParse(m.Groups[1].Value, out int s5) && double.TryParse(m.Groups[3].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double b5)) begByStn[s5] = b5;
                var useByStn = LegacySpaceholderLoader.LoadStouseUse(dataDir, yr);
                var peakBal = run.Ledger.First(e => e.Date == run.DayOfAllocationPeak).Balances;
                var endBal = run.Ledger.Last().Balances;
                var preAllocBal = run.Ledger.LastOrDefault(e => e.Date < run.DayOfAllocationPeak)?.Balances ?? peakBal;
                double Sum(Dictionary<string, double> b, int s) => b.Where(kv => kv.Key.StartsWith($"USER_{s}__")).Sum(kv => kv.Value);
                Console.WriteLine($"  {yr} allotment vs use | {"stn",-9}{"legBeg",11}{"engPeak",11}{"dBeg",10} |{"legUse",11}{"engUse",11}{"dUse",10}");
                foreach (var s in begByStn.Keys.Order())
                {
                    double eb = Sum(peakBal, s), ee = Sum(endBal, s), lu = useByStn.GetValueOrDefault(s);
                    string tiers = string.Join(" ", preAllocBal.Where(kv => kv.Key.StartsWith($"USER_{s}__")).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key.Split("__")[1]}={kv.Value:F0}"));
                    Console.WriteLine($"  {yr} allotment vs use | {s,-9}{begByStn[s],11:F1}{eb,11:F1}{eb - begByStn[s],10:F1} |{lu,11:F1}{eb - ee,11:F1}{eb - ee - lu,10:F1} | day-before-allocation {tiers} | allocation-day {string.Join(" ", peakBal.Where(kv => kv.Key.StartsWith($"USER_{s}__")).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key.Split("__")[1]}={kv.Value:F0}"))}");
                }
                Console.WriteLine($"  {yr} tier totals day before allocation: " + string.Join(" ", preAllocBal.Where(kv => kv.Key.StartsWith("USER_")).GroupBy(kv => kv.Key.Split("__")[1]).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Sum(x => x.Value):F0}"))
                    + " | Table 1 fill: " + string.Join(" ", LegacySpaceholderLoader.ReadStorptTable1(dataDir, yr).OrderBy(kv => kv.Key).Select(kv => $"T{kv.Key}={kv.Value.Fill:F0}")));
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
            var legRun = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.StorageReport, 5, true, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase)), null);
            var clnRun = UnifiedAccountingEngine.RunYear(basin, dataDir, yr, ReconciliationMode.StorageReport, 5, true, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase)), cleanRtsPath);
            if (legRun is not null && clnRun is not null)
                rows.Add(new RtsBenchmarkRow(yr, legRun.PeakPhysStorageAf, clnRun.PeakPhysStorageAf, legRun.TotalPassThroughAf, clnRun.TotalPassThroughAf, Math.Round(clnRun.TotalPassThroughAf - legRun.TotalPassThroughAf, 1), legRun.EndingPhysStorageAf, clnRun.EndingPhysStorageAf));
        }
        return rows;
    }
}













