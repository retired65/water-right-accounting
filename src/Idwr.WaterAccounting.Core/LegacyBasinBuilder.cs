using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public static partial class LegacyBasinBuilder
{
    [GeneratedRegex(@"(\d{8})([FDWRX])(\d{7})(.*?)(?=\d{8}[FDWRX]\d{7}|$)", RegexOptions.Singleline)]
    private static partial Regex HstScanRegex();

    /// <summary>First BOISTO storage file of a kind in a year folder, accepting the names used across years: "stocry" (*.STOCRY or
    /// BOISTOyy.CRY), "stouse" (*.STOUSE or BOISTOyy.USE), "stoind" (*.STOIND or BOISTO.IND — WY2006 naming).</summary>
    public static (string Name, string Content) FindStorageFile(string folder, string kind)
    {
        var hit = EnumerateLegacyFiles(folder, kind).FirstOrDefault();
        if (!string.IsNullOrEmpty(hit.Content)) return hit;
        string? altExt = kind switch { "stocry" => "cry", "stouse" => "use", "stoind" => "ind", _ => null };
        return altExt is null ? default
            : EnumerateLegacyFiles(folder, altExt).FirstOrDefault(f => f.Name.StartsWith("BOISTO", StringComparison.OrdinalIgnoreCase));
    }

    public static IEnumerable<(string Name, string Content)> EnumerateLegacyFiles(string folder, string ext)
    {
        string targetExt = "." + ext.TrimStart('.').ToLowerInvariant();
        if (!Directory.Exists(folder)) yield break;

        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(file).Split(';')[0].ToLowerInvariant();
            if (!name.Contains("dupe") && !name.Contains("ben") && Path.GetExtension(name) == targetExt)
                yield return (Path.GetFileName(file), File.ReadAllText(file));
        }
        foreach (var zip in Directory.EnumerateFiles(folder, "*.zip", SearchOption.AllDirectories))
        {
            using var archive = ZipFile.OpenRead(zip);
            foreach (var entry in archive.Entries.Where(e => Path.GetExtension(e.Name.Split(';')[0]).ToLowerInvariant() == targetExt))
            {
                using var sr = new StreamReader(entry.Open());
                yield return (entry.Name, sr.ReadToEnd());
            }
        }
    }

    public static BasinConfiguration BuildFromFolder(string dataFolder, string basinId, string? basinName = null)
    {
        var cfg = new BasinConfiguration
        {
            DefaultSlidingScale = basinId.Contains("boise", StringComparison.OrdinalIgnoreCase),
            BasinId = basinId.Trim().ToLowerInvariant().Replace(' ', '_'),
            BasinName = basinName ?? $"{basinId} Accounting Model"
        };

        var flowStns = new SortedSet<int>();
        var divStns = new SortedSet<int>();
        var resStns = new SortedSet<int>();
        foreach (var (_, txt) in EnumerateLegacyFiles(dataFolder, "hst").Take(3).Concat(EnumerateLegacyFiles(dataFolder, "alc").Take(3)))
        {
            foreach (Match m in HstScanRegex().Matches(txt))
            {
                int stn = int.Parse(m.Groups.Cast<Group>().ElementAt(1).ValueSpan);
                char typ = char.ToUpperInvariant(m.Groups.Cast<Group>().ElementAt(2).Value.First());
                if (typ == 'F') flowStns.Add(stn);
                else if (typ == 'R') resStns.Add(stn);
                else divStns.Add(stn);
            }
        }

        var rtsSample = EnumerateLegacyFiles(dataFolder, "rts").FirstOrDefault();
        if (!string.IsNullOrEmpty(rtsSample.Content))
        {
            foreach (var wr in LegacyFortranParser.ParseRts(rtsSample.Content).Where(r => !r.IsStorageRight && r.OwnerName.StartsWith("STN_")))
                if (int.TryParse(wr.OwnerName.Substring(4), out int s)) divStns.Add(s);
        }

        var orderedMainstem = flowStns.OrderBy(s => s).ToList();
        for (int i = 0; i < orderedMainstem.Count - 1; i++)
        {
            int up = orderedMainstem.ElementAt(i), dn = orderedMainstem.ElementAt(i + 1), reachIdx = i + 1;
            var sysSample = EnumerateLegacyFiles(dataFolder, "sys").FirstOrDefault();
            int lag = ParseSysLagForReach(sysSample.Content, reachIdx);
            int resInReach = resStns.FirstOrDefault(r => r >= up && r <= dn);
            cfg.Reaches.Add(new ReachDefinition(reachIdx, $"Reach_{reachIdx}_{up}_to_{dn}", up, dn, new List<int>(), resInReach == 0 ? null : resInReach, lag));
        }

        foreach (int dstn in divStns)
        {
            var match = cfg.Reaches.LastOrDefault(r => r.UpstreamGageStn <= dstn);
            cfg.StationToReach.Remove(dstn);
            cfg.StationToReach.Add(dstn, match?.ReachIndex ?? 1);
        }

        var indSample = EnumerateLegacyFiles(dataFolder, "ind").FirstOrDefault();
        var indCaps = string.IsNullOrWhiteSpace(indSample.Content) ? new List<double>() :
            indSample.Content.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.TryParse(s, out var v) ? v : double.NaN).Where(v => !double.IsNaN(v) && v > 0).TakeLast(4).ToList();

        int tier = 1;
        foreach (int rstn in resStns)
        {
            int rIdx = cfg.Reaches.FirstOrDefault(r => r.ReservoirStn == rstn)?.ReachIndex ?? 1;
            double cap = (tier <= indCaps.Count && indCaps.ElementAt(tier - 1) > 1000) ? indCaps.ElementAt(tier - 1) : 250000.0;
            cfg.Reservoirs.Add(new ReservoirDefinition(rstn, $"Reservoir_{rstn}", tier++, rIdx, cap));
        }

        if (cfg.Spaceholders.Count == 0 && divStns.Count > 0)
        {
            double perUser = Math.Round(Math.Max(100000.0, cfg.Reservoirs.Sum(r => r.ContractCapacityAf)) / divStns.Count, 1);
            foreach (int dstn in divStns)
                cfg.Spaceholders.Add(new SpaceholderDefinition(dstn, $"USER_{dstn}", cfg.StationToReach.GetValueOrDefault(dstn, 1), new Dictionary<int, double> { { 1, perUser } }));
        }

        if (divStns.Contains(13203000) && divStns.Contains(13202995)) cfg.CanalRollups.Add(13202995, 13203000);
        if (divStns.Contains(13209480) && divStns.Contains(13210989)) cfg.CanalRollups.Add(13210989, 13209480);
        return cfg;
    }

    private static int ParseSysLagForReach(string? sysText, int reachIdx)
    {
        if (string.IsNullOrWhiteSpace(sysText)) return 0;
        foreach (var raw in sysText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Contains('.') || raw.Length < 10) continue;
            var ints = new List<int>();
            for (int i = 0; i + 5 <= Math.Min(raw.Length, 60); i += 5)
            {
                if (int.TryParse(raw.AsSpan(i, 5).Trim(), out int val))
                    ints.Add(val);
            }
            if (ints.Count >= 4 && (ints.ElementAt(0) == reachIdx || ints.ElementAt(1) == reachIdx))
            {
                int lagCandidate = ints.Skip(2).LastOrDefault(v => v >= 1 && v <= 10);
                if (lagCandidate > 0) return lagCandidate;
            }
        }
        return 0;
    }
}

