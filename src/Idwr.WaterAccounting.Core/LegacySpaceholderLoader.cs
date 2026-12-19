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
                // Several runs may be kept (WY2009: draft BOISTO2.RPT 20100107 and final BOISTO09.RPT 20100108): prefer the name carrying the
                // year, then the newest run-date stamp printed at the top of the report.
                .OrderByDescending(f => f.Name.Contains((preferredYear % 100).ToString("D2")) || f.Name.Contains(preferredYear.ToString()))
                .ThenByDescending(f => Regex.Match(f.Content.Length > 3000 ? f.Content[..3000] : f.Content, @"\b(19|20)\d{6}\b").Value)
                .ThenByDescending(f => f.Name.Contains("final", StringComparison.OrdinalIgnoreCase))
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
        var stocry = Directory.Exists(yf) ? LegacyBasinBuilder.FindStorageFile(yf, "stocry") : default;
        if (!string.IsNullOrEmpty(stocry.Content))
        {
            // Fortran FORMAT(I8,1X,A18,F5.1,2F8.1,2F3.1,2F10.1) from WY2002 (the abutting 2F3.1 last-fill fields print as e.g. "0.00.0");
            // WY2001 and earlier have only three reservoirs: FORMAT(I8,1X,A18,5F10.1) = Arrowrock, Anderson, Lucky Peak, transfers, bank.
            bool threeReservoirLayout = !stocry.Content.Contains(".00.0");
            (int Start, int Len)[] cols = threeReservoirLayout
                ? new[] { (27, 10), (37, 10), (47, 10) }
                : new[] { (27, 5), (32, 8), (40, 8), (48, 3), (51, 3) };
            foreach (var rawLine in stocry.Content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (rawLine.Length < 48 || !int.TryParse(rawLine.AsSpan(0, 8).Trim(), out int stn)) continue;
                if (rawLine[8] == 'S' || rawLine[8] == 's') continue;
                for (int t = 1; t <= cols.Length; t++)
                {
                    var (s, l) = cols[t - 1];
                    if (rawLine.Length >= s + l && double.TryParse(rawLine.AsSpan(s, l).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double val) && val > 0.0)
                        map[(stn, t)] = val;
                }
            }
        }
        if (map.Count > 0) return map;

        string? storpt = FindStorageReportContent(dataDir, year);
        int t3Idx = storpt?.IndexOf("TABLE  3", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (t3Idx < 0) return map;
        string t3 = storpt![t3Idx..];
        int t4Idx = t3.IndexOf("TABLE  4", StringComparison.OrdinalIgnoreCase);
        if (t4Idx > 0) t3 = t3[..t4Idx];
        int contIdx = t3.IndexOf("CONTINUED", StringComparison.OrdinalIgnoreCase);
        string p1 = contIdx > 0 ? t3[..contIdx] : t3;
        string p2 = contIdx > 0 ? t3[contIdx..] : "";

        foreach (var rawLine in p1.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = StorptSpaceLineRegex().Match(rawLine.Replace('*', ' ')); // STORPT flags some entries with '*'
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
            var n = m.Groups[3].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0.0).ToList();
            if (n.Count >= 7)
            {
                if (n[0] > 0) map[(stn, 1)] = n[0];
                if (n[1] > 0) map[(stn, 2)] = n[1];
                if (n[4] > 0) map[(stn, 3)] = n[4];
            }
        }
        foreach (var rawLine in p2.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = StorptSpaceLineRegex().Match(rawLine.Replace('*', ' ')); // STORPT flags some entries with '*'
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
            var n = m.Groups[3].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0.0).ToList();
            if (n.Count >= 9)
            {
                if (n[0] > 0) map[(stn, 4)] = n[0];
                if (n[3] > 0) map[(stn, 5)] = n[3];
            }
        }
        return map;
    }

    /// <summary>Reads the BOISTO.FOR reservoir input (.STOIND, FORMAT(9X,A18,3F10.0): name, SPACE, FILL, EVAP; one row per reservoir K = tier 1..5)
    /// and returns each tier's evaporation yield ratio PAVAIL(K) = (FILL - EVAP) / FILL (0 when FILL is 0). Empty when no .STOIND exists.</summary>
    public static Dictionary<int, double> LoadReservoirYieldFactors(string dataDir, int year)
    {
        var map = new Dictionary<int, double>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        var stoind = Directory.Exists(yf) ? LegacyBasinBuilder.FindStorageFile(yf, "stoind") : default;
        if (string.IsNullOrEmpty(stoind.Content))
        {
            foreach (var (tier, r) in ReadStorptTable1(dataDir, year)) map[tier] = r.Fill > 0.0 ? (r.Fill - r.Evap) / r.Fill : 0.0;
            return map;
        }
        int k = 0;
        foreach (var rawLine in stoind.Content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (rawLine.Length < 47 || k >= 5) continue;
            double Fld(int start) => rawLine.Length >= start + 10 && double.TryParse(rawLine.AsSpan(start, 10).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0.0;
            if (!double.TryParse(rawLine.AsSpan(27, 10).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out _)) continue;
            double fill = Fld(37), evap = Fld(47);
            map[++k] = fill > 0.0 ? (fill - evap) / fill : 0.0;
        }
        return map;
    }

    /// <summary>Season storage use per station from the year's BOISTO use file (.STOUSE / BOISTOyy.USE / BOISTO.USE: "stnDyyyyddd  AF").</summary>
    public static Dictionary<int, double> LoadStouseUse(string dataDir, int year)
    {
        var map = new Dictionary<int, double>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        if (!Directory.Exists(yf)) return map;
        foreach (var ln in (LegacyBasinBuilder.FindStorageFile(yf, "stouse").Content ?? "").Split('\n'))
            // First number after "stnDyyyyddd" is the season use (WY2009+ files add remaining/other columns after it).
            if (ln.Length > 17 && int.TryParse(ln.AsSpan(0, 8), out int stn) && ln[17..].Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && double.TryParse(first, NumberStyles.Any, CultureInfo.InvariantCulture, out double af))
                map[stn] = map.GetValueOrDefault(stn) + af;
        return map;
    }

    /// <summary>Stations whose storage use BOISTO rolls into EAGLE IS CANALS (99999100): carryover-file rows flagged 'E' after the station
    /// number (IK(I) = 'E'). The set changes by year (WY2009 adds 13206274; WY2010+ have no flags — those canals hold their own accounts).</summary>
    public static HashSet<int> LoadEagleIslandStations(string dataDir, int year)
    {
        var set = new HashSet<int>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        if (!Directory.Exists(yf)) return set;
        foreach (var ln in (LegacyBasinBuilder.FindStorageFile(yf, "stocry").Content ?? "").Split('\n'))
            if (ln.Length > 8 && (ln[8] == 'E' || ln[8] == 'e') && int.TryParse(ln.AsSpan(0, 8), out int stn)) set.Add(stn);
        return set;
    }

    /// <summary>Date from which BOISTO charges storage use: the latest day on which BOIWRA's cumulative "AF USED" restarts for several
    /// diversions at once in the season's daily report (.RPT). That happens when a run is restarted with the canal accounts reloaded
    /// (WY2010: the 7-2to10-31 run, NEW YORK 6,267 -> 48 on Jul 2); storage diverted before it is not charged. A BOICAN{date}.IND file
    /// alone does not imply this (WY2007-2009 and 2011 have them without a restart of the use count). Null = charged all season.</summary>
    public static DateOnly? LoadStorageUseResetDate(string dataDir, int year)
    {
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        if (!Directory.Exists(yf)) return null;
        var rpt = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "rpt").Where(f => !f.Name.Contains("sto", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Content.Length).FirstOrDefault();
        if (string.IsNullOrEmpty(rpt.Content)) return null;
        var (_, divs) = LegacyRptValidator.ParseRpt(rpt.Content, new Dictionary<string, int>());
        DateOnly? reset = null;
        foreach (var day in divs.GroupBy(x => x.Name).SelectMany(g =>
                 {
                     var ordered = g.OrderBy(x => x.Date).ToList();
                     return ordered.Skip(1).Select((x, k) => (x.Date, Drop: ordered[k].UsedAf - x.UsedAf, x.UsedAf)).Where(t => t.Drop > 50.0 && t.UsedAf < 0.1 * (t.Drop + t.UsedAf));
                 }).GroupBy(t => t.Date).Where(gd => gd.Count() >= 3).Select(gd => gd.Key))
            if (reset is null || day > reset) reset = day;
        return reset;
    }

    /// <summary>Month/day from a legacy file-name date tag: M-D (6-30), MDD (530), MMDD or MMDDYY (1101, 110105). Null if not a date.</summary>
    private static (int Month, int Day)? ParseNameDate(string tag)
    {
        var dash = Regex.Match(tag, @"^(\d{1,2})-(\d{1,2})$");
        if (dash.Success) return (int.Parse(dash.Groups[1].Value), int.Parse(dash.Groups[2].Value));
        if (Regex.IsMatch(tag, @"^\d{3}$")) return (tag[0] - '0', int.Parse(tag[1..]));
        if (Regex.IsMatch(tag, @"^\d{4}(\d{2})?$")) return (int.Parse(tag[..2]), int.Parse(tag[2..4]));
        return null;
    }

    public enum SysFileRole { None, Start, Restart }

    /// <summary>Classifies a BOIWRA system file by the date in its name: BOISYS1101 / BOISYS110105 / BOISYS11-01 = Nov 1 start of run;
    /// other dated names (BOISYS530, BOISYS6-30, BOISYS04-01) = watermaster restarts. An undated BOISYS.IND is a working copy that
    /// duplicates one of the dated files (WY2007 = start, WY2008 = Jun 17 restart), so it is ignored.</summary>
    public static SysFileRole ClassifySysFile(string fileName)
    {
        string n = Path.GetFileNameWithoutExtension(fileName.Split(';')[0]);
        if (!n.StartsWith("BOISYS", StringComparison.OrdinalIgnoreCase)) return SysFileRole.None;
        if (ParseNameDate(n[6..]) is not (int month, int day)) return SysFileRole.None;
        return month == 11 && day == 1 ? SysFileRole.Start : SysFileRole.Restart;
    }

    /// <summary>Reads the BOIWRA start-of-run system file (BOISYS1101.IND: CEV, GT(1..5), BRST(1..NSR) as 8F10.1 lines) and returns the
    /// reservoir-right fill counters BRST keyed by right code jr (1-based). Empty when the year has no BOISYS1101 file.</summary>
    public static Dictionary<int, double> LoadInitialRightFillCounters(string dataDir, int year)
    {
        var map = new Dictionary<int, double>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        var sys = Directory.Exists(yf)
            ? LegacyBasinBuilder.EnumerateLegacyFiles(yf, "ind").FirstOrDefault(f => ClassifySysFile(f.Name) == SysFileRole.Start)
            : default;
        if (string.IsNullOrEmpty(sys.Content)) return LoadRightFillCountersFromPriorStorpt(dataDir, year);
        var lines = sys.Content.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count < 3) return map;
        string brst = lines[2];
        for (int k = 0; k * 10 < brst.Length; k++)
            if (double.TryParse(brst.AsSpan(k * 10, Math.Min(10, brst.Length - k * 10)).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                map[k + 1] = v;
        return map;
    }

    /// <summary>BOISTO operational loss factor for the year (RRTOT = RTOT × factor; 0.96433 in WY2005, 0.99260 in WY2003), derived from STORPT
    /// Table 4 as the most common "AFTER LOSS" / "TOTAL" ratio among accounts with a loss (exempt accounts have ratio 1). Null if not found.</summary>
    public static double? LoadOperationalLossFactor(string dataDir, int year)
    {
        string? storpt = FindStorageReportContent(dataDir, year);
        int t4 = storpt?.IndexOf("TABLE  4", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (t4 < 0) return null;
        int t5 = storpt!.IndexOf("TABLE  5", t4, StringComparison.OrdinalIgnoreCase);
        // No "AFTER LOSS" column (WY2001 and earlier): BOISTO applied no operational loss.
        if (!storpt[t4..(t5 > t4 ? t5 : storpt.Length)].Contains("AFTER LOSS", StringComparison.OrdinalIgnoreCase)) return 1.0;
        var ratios = new List<double>();
        foreach (var raw in storpt[t4..(t5 > t4 ? t5 : storpt.Length)].Split('\n'))
        {
            var m = StorptSpaceLineRegex().Match(raw.TrimEnd('\r').Replace('*', ' ')); // STORPT flags some entries with '*'
            if (!m.Success || m.Groups[2].Value.Contains("TOTAL", StringComparison.OrdinalIgnoreCase)) continue;
            var n = m.Groups[3].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(s => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToList();
            if (n.Count < 2 || n[^2] < 1000.0 || double.IsNaN(n[^1])) continue;
            double r = n[^1] / n[^2];
            if (r is > 0.8 and < 0.99999) ratios.Add(r);
        }
        return ratios.Count == 0 ? null : ratios.GroupBy(r => Math.Round(r, 4)).OrderByDescending(g => g.Count()).First().Average();
    }

    /// <summary>Watermaster restart snapshots of the reservoir-right fill counters BRST(jr): BOISYS{MMDD}.IND files other than the Nov 1 start
    /// (BOISYS1101) and the year's *.SYS file (BRST on the third 8F10.1 line). Several snapshots are combined by taking each right's maximum;
    /// since counters only grow during the fill season, each value is a floor on the counter at the day of allocation.</summary>
    public static Dictionary<int, double> LoadRestartFillCounters(string dataDir, int year)
    {
        var map = new Dictionary<int, double>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        if (!Directory.Exists(yf)) return map;
        var files = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "ind").Where(f => ClassifySysFile(f.Name) == SysFileRole.Restart)
            .Concat(LegacyBasinBuilder.EnumerateLegacyFiles(yf, "sys"));
        foreach (var f in files)
        {
            var lines = f.Content.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
            if (lines.Count < 3) continue;
            string brst = lines[2];
            for (int k = 0; k * 10 < brst.Length; k++)
                if (double.TryParse(brst.AsSpan(k * 10, Math.Min(10, brst.Length - k * 10)).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                    map[k + 1] = Math.Max(map.GetValueOrDefault(k + 1), v);
        }
        return map;
    }

    /// <summary>Fallback start counters when a year has no BOISYS1101.IND: the prior year's STORPT Table 6 ("RESERVOIR TOTAL STORAGE -
    /// OCTOBER 31": carryover + late fill per reservoir). Verified against WY2005 (Anderson exact; Lucky Peak = total + unused bank and
    /// transfers; Arrowrock 2,000 AF high, apparently a manual adjustment). Reservoir rows map to right codes ARROWROCK→1, ANDERSON RANCH→3,
    /// LUCKY PEAK→4, ANDERSON LST FIL→5, LUCKY PEAK LST FIL→6.</summary>
    public static Dictionary<int, double> LoadRightFillCountersFromPriorStorpt(string dataDir, int year)
    {
        var map = new Dictionary<int, double>();
        string? prior = FindStorageReportContent(dataDir, year - 1);
        int t6 = prior?.IndexOf("TABLE 6", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (t6 < 0) return map;
        (string Label, int Jr)[] rows = { ("ANDERSON LST FIL", 5), ("LUCKY PEAK LST FIL", 6), ("ARROWROCK", 1), ("ANDERSON RANCH", 3), ("LUCKY PEAK", 4) };
        var lateFill = new Dictionary<int, double>();
        foreach (var raw in prior![t6..].Split('\n').Skip(1))
        {
            string line = raw.TrimEnd('\r');
            if (line.Contains("TABLE", StringComparison.OrdinalIgnoreCase)) break;
            string t = line.Trim();
            var nums = Regex.Matches(t, @"-?\d+\.\d").Select(x => double.Parse(x.Value, CultureInfo.InvariantCulture)).ToList();
            if (nums.Count == 0) continue;
            if (t.StartsWith("UNUSED BANK", StringComparison.OrdinalIgnoreCase)) { lateFill[4] = lateFill.GetValueOrDefault(4) + nums[^1]; continue; }
            var hit = rows.FirstOrDefault(r => t.StartsWith(r.Label, StringComparison.OrdinalIgnoreCase));
            if (hit.Label is not null && nums.Count >= 3) lateFill[hit.Jr] = lateFill.GetValueOrDefault(hit.Jr) + nums[^2];
        }
        // Counter = this year's carryover (the legacy can cut carryover between years, e.g. WY2001 Lucky Peak 195,414 -> 114,637) + the prior
        // year's late fill. Reproduces WY2005 BOISYS1101 for Anderson (72,849.1) and Lucky Peak (195,448.2 incl. unused bank and transfers).
        var carry = LoadInitialCarryoverFromStocry(dataDir, year);
        (int Jr, int Tier)[] jrTier = { (1, 1), (3, 2), (4, 3), (5, 4), (6, 5) };
        foreach (var (jr, tier) in jrTier)
        {
            double c = carry.Where(kv => kv.Key.Tier == tier).Sum(kv => kv.Value) + lateFill.GetValueOrDefault(jr);
            if (c > 0.0) map[jr] = c;
        }
        return map;
    }

    /// <summary>Reservoir storage-right caps RST(1..6) from the year's own BOIWRA source (non-comment "DATA RST/.../"), or null if absent.</summary>
    public static double[]? LoadStorageRightCapsFromFortran(string dataDir, int year)
    {
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        if (!Directory.Exists(yf)) return null;
        foreach (var f in LegacyBasinBuilder.EnumerateLegacyFiles(yf, "for").Concat(LegacyBasinBuilder.EnumerateLegacyFiles(yf, "wrafor")))
            foreach (var raw in f.Content.Split('\n'))
            {
                if (raw.Length == 0 || raw[0] is 'C' or 'c' or '*' or '!') continue;
                var m = Regex.Match(raw, @"DATA\s+RST\s*/([^/]+)/", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var caps = m.Groups[1].Value.Split(',').Select(s => double.TryParse(s.Trim().TrimEnd('.'), NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToArray();
                if (caps.Length >= 4 && caps.All(c => !double.IsNaN(c))) return caps;
            }
        // No source for the year: STORPT Table 1 SPACE per reservoir (Arrowrock = RST1 + RST2, split 260,624 + 11,600 as in every year's RST).
        var t1 = ReadStorptTable1(dataDir, year);
        if (!t1.TryGetValue(1, out var arrow)) return null;
        double jr2 = Math.Min(11600.0, arrow.Space);
        return new[] { arrow.Space - jr2, jr2, t1.GetValueOrDefault(2).Space, t1.GetValueOrDefault(3).Space, t1.GetValueOrDefault(4).Space, t1.GetValueOrDefault(5).Space };
    }

    /// <summary>STORPT Table 1 ("STORED WATER BY RESERVOIR": SPACE, FILL, EVAPORATION, YIELD) keyed by contract tier:
    /// ARROWROCK→1, ANDERSON RANCH→2, LUCKY PEAK→3, ANDERSON LST FIL→4, LUCKY PEAK LST FIL→5. Same data BOISTO reads from .STOIND.</summary>
    public static Dictionary<int, (double Space, double Fill, double Evap)> ReadStorptTable1(string dataDir, int year)
    {
        var map = new Dictionary<int, (double, double, double)>();
        string? storpt = FindStorageReportContent(dataDir, year);
        int t1 = storpt?.IndexOf("TABLE  1", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (t1 < 0) return map;
        (string Label, int Tier)[] rows = { ("ANDERSON LST FIL", 4), ("LUCKY PEAK LST FIL", 5), ("ARROWROCK", 1), ("ANDERSON RANCH", 2), ("LUCKY PEAK", 3) };
        foreach (var raw in storpt![t1..].Split('\n').Skip(1))
        {
            string t = raw.Trim();
            if (t.StartsWith("TOTAL", StringComparison.OrdinalIgnoreCase) || t.Contains("TABLE", StringComparison.OrdinalIgnoreCase)) break;
            var hit = rows.FirstOrDefault(r => t.StartsWith(r.Label, StringComparison.OrdinalIgnoreCase));
            if (hit.Label is null) continue;
            var nums = Regex.Matches(t, @"-?\d+\.\d").Select(x => double.Parse(x.Value, CultureInfo.InvariantCulture)).ToList();
            if (nums.Count >= 3) map[hit.Tier] = (nums[0], nums[1], nums[2]);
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
            var m = StorptSpaceLineRegex().Match(rawLine.Replace('*', ' ')); // STORPT flags some entries with '*'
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

    /// <summary>WD01 reservoir storage rights for the year from SNKRRT.IND (FORMAT(A18,I4,F10.0): name, reservoir, AF right), in right
    /// order (the .RTS reservoir code JR). Null when the year folder has none.</summary>
    public static double[]? LoadSnakeStorageRightCaps(string dataDir, int year)
    {
        string p = Path.Combine(dataDir, year.ToString("D4"), "SNKRRT.IND");
        if (!File.Exists(p))
        {
            // no SNKRRT.IND (WY2005, 2006, 2009): the storage-right volumes from the legacy report's first page (AF RIGHT column).
            // Without them the parser fell back to Boise defaults (six caps; Island Park 1921 and American Falls unlimited).
            var rc = ReadRptRightTable(Path.Combine(dataDir, year.ToString("D4")), 16);
            if (rc.Count == 0) return null;
            Console.WriteLine($"  storage-right volumes from the legacy report (no SNKRRT.IND): {string.Join(", ", rc.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value.Right:F0}"))}");
            return Enumerable.Range(1, rc.Keys.Max()).Select(k => rc.TryGetValue(k, out var t) ? t.Right : 0.0).ToArray();
        }
        var caps = File.ReadAllLines(p, System.Text.Encoding.Latin1).Where(l => l.Trim().Length > 0)
            .Select(l => l.Length > 22 && double.TryParse(l.Substring(22, Math.Min(10, l.Length - 22)).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN)
            .Where(v => !double.IsNaN(v)).ToArray();
        return caps.Length > 0 ? caps : null;
    }

    /// <summary>WD01 storage-right fill counters (BRST) at the start of the water year: the "AF STORED" section of the year's Nov 1 reset
    /// file (SNKSYS ... 11-01-YYYY ....IND: reservoir evaporation lines, then one line per storage right, then system totals). Rights fill
    /// again from Sep 15, so on Nov 1 the counters already hold the late-season fill. Empty when no Nov 1 reset file is archived.</summary>
    public static Dictionary<int, double> LoadSnakeInitialFillCounters(string dataDir, int year, int rightCount)
    {
        var result = new Dictionary<int, double>();
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        if (!Directory.Exists(yf)) return result;
        // Note (2026-12-19): the Nov 1 start files of WY2007 (SNKSYS20061101.IND) and WY2008 (SNKSYSNov07Startup.IND) are not matched here,
        // and WY2005, 2006 and 2009 have none. Loading them (or the legacy report's first-day AF STORED) made WY2007-2009 worse by 50-85 kAF,
        // so how the engine uses the starting fill needs its own review before they are read. See notes section 12.
        var file = Directory.GetFiles(yf, "SNKSYS*.IND").FirstOrDefault(f => Regex.IsMatch(Path.GetFileName(f), @"(?<!\d)11-0?1-" + (year - 1) + @"(?!\d)"));
        if (file is null) return result;
        var lines = File.ReadAllLines(file, System.Text.Encoding.Latin1);
        int start = Array.FindIndex(lines, l => l.TrimStart().StartsWith("--RESERVOIR", StringComparison.OrdinalIgnoreCase));
        if (start < 0) return result;
        for (int k = 1; k <= rightCount && start + k < lines.Length; k++)
        {
            string l = lines[start + k];
            int bar = l.IndexOf('|');
            if (bar < 0 || l.TrimStart().StartsWith("--")) break;
            if (double.TryParse(l[(bar + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) result[k] = v;
        }
        return result;
    }

    /// <summary>The legacy report's first daily storage-right table (PRIORITY RESERVOIR AF RIGHT AF STORED), by right number. The
    /// stored values are end-of-day 1 Nov (they include that day's accrual).</summary>
    public static Dictionary<int, (double Right, double Stored)> ReadRptRightTable(string yearDir, int rightCount)
    {
        var result = new Dictionary<int, (double Right, double Stored)>();
        var rpt = Directory.GetFiles(yearDir, "*.RPT").Where(f => !Regex.IsMatch(Path.GetFileName(f), "PRELIM|SNKSTO", RegexOptions.IgnoreCase))
            .OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        if (rpt is null) return result;
        int found = 0;
        foreach (var l in File.ReadLines(rpt, System.Text.Encoding.Latin1))
        {
            if (found == 0) { if (l.Contains("AF RIGHT") && l.Contains("AF STORED")) found = 1; continue; }
            var m = Regex.Match(l, @"(\d+)\s{2,4}([A-Z][A-Z0-9 ]+?)\s+(\d+\.\d)\s+(\d+\.\d)\s*$");
            if (!m.Success) { if (result.Count > 0 && l.Contains("AF RIGHT")) break; continue; }
            int k = int.Parse(m.Groups[1].Value);
            if (k < 1 || k > rightCount || result.ContainsKey(k)) break;
            result[k] = (double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture));
            if (result.Count == rightCount) break;
        }
        return result;
    }
}
