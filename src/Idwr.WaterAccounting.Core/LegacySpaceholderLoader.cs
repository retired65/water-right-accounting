using System.Globalization;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public static partial class LegacySpaceholderLoader
{
    [GeneratedRegex(@"^\s*(\d{8})\s+([A-Z0-9][A-Z0-9\s\.\-/&'#()]{1,28}?)\s+((?:-?\d+(?:\.\d+)?\s+)*-?\d+(?:\.\d+)?)\s*$")]
    private static partial Regex StorptSpaceLineRegex();

    [GeneratedRegex(@"^\s*(\d{8}).{22}\s*(-?\d+\.\d)\s*(-?\d+\.\d)\s*(-?\d+\.\d)\s*(-?\d+\.\d)\s*(-?\d+\.\d)")]
    private static partial Regex StocryLineRegex();

    public static string? FindStorageReportContent(string dataDir, int preferredYear = 2005)
    {
        string yf = Path.Combine(dataDir, preferredYear.ToString("D4"));
        if (Directory.Exists(yf))
        {
            var st = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "storpt").FirstOrDefault().Content;
            if (!string.IsNullOrEmpty(st)) return st;

            var rpt = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "rpt")
                .Where(f => f.Name.Contains("sto", StringComparison.OrdinalIgnoreCase) && !f.Name.Contains("doa", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.Name.Contains("final", StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => f.Name.Length)
                .FirstOrDefault().Content;
            if (!string.IsNullOrEmpty(rpt)) return rpt;
        }
        return LegacyBasinBuilder.EnumerateLegacyFiles(dataDir, "storpt").OrderByDescending(f => f.Name).FirstOrDefault().Content;
    }

    public static Dictionary<(int StationId, int Tier), double> LoadInitialCarryoverFromStocry(string dataDir, int year)
    {
        var map = new Dictionary<(int StationId, int Tier), double>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        var stocry = Directory.Exists(yf) ? LegacyBasinBuilder.EnumerateLegacyFiles(yf, "stocry").FirstOrDefault() : default;
        if (string.IsNullOrEmpty(stocry.Content)) return map;

        foreach (var rawLine in stocry.Content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = StocryLineRegex().Match(rawLine);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
            for (int t = 1; t <= 5; t++)
                if (double.TryParse(m.Groups[t + 1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double val) && val > 0.0)
                    map[(stn, t)] = val;
        }
        return map;
    }

    public static int ImportContractSpaceFromStorpt(BasinConfiguration basin, string dataDir, int preferredYear = 2005)
    {
        string? content = FindStorageReportContent(dataDir, preferredYear);
        if (string.IsNullOrEmpty(content)) return 0;

        int t2Idx = content.IndexOf("SPACE BY USER", StringComparison.OrdinalIgnoreCase);
        if (t2Idx < 0) t2Idx = content.IndexOf("TABLE  2", StringComparison.OrdinalIgnoreCase);
        if (t2Idx < 0) return 0;

        string sub = content[t2Idx..];
        int stopIdx = sub.IndexOf("PART 2", StringComparison.OrdinalIgnoreCase);
        if (stopIdx < 0) stopIdx = sub.IndexOf("TABLE  3", StringComparison.OrdinalIgnoreCase);
        if (stopIdx > 0) sub = sub[..stopIdx];

        var byStn = new Dictionary<int, SpaceholderDefinition>();
        foreach (var rawLine in sub.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = StorptSpaceLineRegex().Match(rawLine);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
            string rawName = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ");
            if (rawName.Contains("TOTAL", StringComparison.OrdinalIgnoreCase)) continue;

            var nums = m.Groups[3].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0.0).ToList();
            if (nums.Count < 2 || nums[^1] <= 0.0) continue;

            var tierCaps = new Dictionary<int, double>();
            for (int i = 0; i < nums.Count - 1; i++)
                if (nums[i] > 0.0) tierCaps[i + 1] = nums[i];
            if (tierCaps.Count == 0) continue;

            basin.StationNames.TryAdd(stn, rawName);
            bool isInstream = rawName.Contains("INSTREAM", StringComparison.OrdinalIgnoreCase) || rawName.Contains("FLOW", StringComparison.OrdinalIgnoreCase);
            byStn[stn] = new SpaceholderDefinition(stn, $"USER_{stn}", basin.StationToReach.GetValueOrDefault(stn, 1), tierCaps, 0.0, isInstream);
        }

        if (byStn.Count > 0) { basin.Spaceholders.Clear(); basin.Spaceholders.AddRange(byStn.Values.OrderBy(s => s.StationId)); }
        return byStn.Count;
    }
}
