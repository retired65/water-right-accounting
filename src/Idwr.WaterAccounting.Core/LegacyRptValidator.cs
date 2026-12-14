using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

/// <summary>One legacy BOIWRA .RPT reach row (cfs) for one day.</summary>
public record LegacyRptReachRow(DateOnly Date, int Reach, string Name, double NaturalCfs, double ActualCfs, double RemainingNatCfs, double OperationalCfs, double StoredCfs, double ReservoirEvapCfs, double NaturalDivCfs, double TotalDivCfs, double GainCfs);

/// <summary>One legacy .RPT diversion row for one day: diversion and storage portion (cfs), cumulative storage used and remaining (AF).</summary>
public record LegacyRptDiversionRow(DateOnly Date, int Index, int StationId, string Name, double DivCfs, double StorCfs, double UsedAf, double RemainingAf);

/// <summary>Season comparison for one diversion: volumes in AF.</summary>
public record DiversionSeasonComparison(int StationId, string Name, double LegacyDivAf, double EngineDivAf, double LegacyNatAf, double EngineNatAf, double LegacyStorAf, double EngineStorAf, double LegacyRptUsedAf, double? LegacyStouseAf);

/// <summary>Season comparison for one engine reach vs its legacy .RPT reach: mean absolute and mean signed daily differences (cfs).</summary>
public record ReachSeasonComparison(int EngineReach, int LegacyReach, string LegacyName, int Days, double MeanLegacyNaturalCfs, double MeanEngineNaturalCfs, double MeanAbsNaturalDiffCfs, double MeanLegacyActualCfs, double MeanEngineActualCfs, double MeanAbsActualDiffCfs);

/// <param name="MainOf">Secondary station -> main station of the legacy combined (common-right) canal groups, whose storage use the legacy
/// report shows under the main canal (WD01 SNKWRAPC 27-2); null when the year has no such grouping.</param>
public record RptValidationResult(int Year, List<ReachSeasonComparison> Reaches, List<DiversionSeasonComparison> Diversions, string ReachCsvPath, string DiversionCsvPath, Dictionary<int, int>? MainOf = null,
    List<InstreamDay>? Instream = null, Dictionary<int, string>? InstreamNames = null, string? InstreamCsvPath = null);

/// <summary>
/// Goal 1 / goal 2 validator: compares the engine's daily reach natural/actual flows and per-diversion natural/stored split against the
/// legacy BOIWRA daily report (.RPT), and season storage use against .RPT "AF USED" and .STOUSE.
/// </summary>
public static partial class LegacyRptValidator
{
    private const double CfsToAf = 1.9835;

    [GeneratedRegex(@"FLOW ACCOUNTING.*?-\s+([A-Z]{3})\s+(\d{1,2}),\s+(\d{4})")]
    private static partial Regex PageDateRegex();

    [GeneratedRegex(@"^\s*(\d{1,2})\s{2}(.+?)\s+\*?\s*[A-Z]{3}\s+\d{1,2}\s+((?:-?\d+\.\s+){8}-?\d+\.)")]
    private static partial Regex ReachRowRegex();

    private static readonly string[] Months = { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" };

    /// <summary>Parses every daily page of a BOIWRA .RPT. Diversion rows are fixed-width blocks FORMAT(I4,1X,A16,I5,I5,I6,I7), three per line
    /// (AF USED can abut the STOR column, so fields are cut by position); <paramref name="nameToStation"/> resolves the 16-character name.</summary>
    public static (List<LegacyRptReachRow> Reaches, List<LegacyRptDiversionRow> Diversions) ParseRpt(string content, IReadOnlyDictionary<string, int> nameToStation)
    {
        var reaches = new List<LegacyRptReachRow>();
        var divs = new List<LegacyRptDiversionRow>();
        DateOnly? cur = null;
        bool inDivTable = false;
        foreach (var raw in content.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            var pm = PageDateRegex().Match(line);
            if (pm.Success)
            {
                int mon = Array.IndexOf(Months, pm.Groups[1].Value) + 1;
                cur = mon > 0 ? new DateOnly(int.Parse(pm.Groups[3].Value), mon, int.Parse(pm.Groups[2].Value)) : null;
                inDivTable = false;
                continue;
            }
            if (cur is null) continue;
            if (line.Contains("DIVERSION") && line.Contains("DIVN")) { inDivTable = true; continue; }

            if (!inDivTable)
            {
                var rm = ReachRowRegex().Match(line);
                if (rm.Success)
                {
                    var v = rm.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s.TrimEnd('.'), CultureInfo.InvariantCulture)).ToArray();
                    reaches.Add(new LegacyRptReachRow(cur.Value, int.Parse(rm.Groups[1].Value), rm.Groups[2].Value.Trim(), v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8]));
                }
                continue;
            }

            for (int b = 0; b + 37 <= line.Length; b += 44)
            {
                string blk = line.Substring(b, Math.Min(44, line.Length - b));
                if (blk.Length < 37 || !int.TryParse(blk.AsSpan(0, 4).Trim(), out int k)) continue;
                double F(int s, int l) => blk.Length >= s + 1 && double.TryParse(blk.AsSpan(s, Math.Min(l, blk.Length - s)).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double x) ? x : 0.0;
                string nm = blk.Substring(5, 16).Trim();
                divs.Add(new LegacyRptDiversionRow(cur.Value, k, nameToStation.TryGetValue(nm, out int stn) ? stn : 0, nm, F(21, 5), F(26, 5), F(31, 6), F(37, 7)));
            }
        }
        return (reaches, divs);
    }

    /// <summary>Station lookup by .RPT diversion name: the .RPT prints the .DPL name (from column 26) truncated to 16 characters.
    /// The .DPL's third field is not JC (e.g. PENITENTIARY carries a 1), so rows are matched by name rather than position.</summary>
    public static Dictionary<string, int> BuildRptNameIndexFromDpl(string dplContent)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in dplContent.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length < 26 || !int.TryParse(line.AsSpan(0, 10).Trim(), out int stn)) continue;
            string nm = line[25..].Trim();
            if (nm.Length == 0) continue;
            map.TryAdd(nm.Length > 16 ? nm[..16].TrimEnd() : nm, stn);
        }
        return map;
    }

    public static RptValidationResult? ValidateAgainstRpt(BasinConfiguration basin, string dataDir, int year, string reportDir, IReadOnlyList<StorageChangeEvent>? storageChanges = null, IReadOnlyList<WatermasterTransaction>? adjustments = null, RiverNetwork? network = null)
    {
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        var rpt = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "rpt").Where(f => !f.Name.Contains("sto", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Content.Length).FirstOrDefault();
        var dpl = LegacyBasinBuilder.EnumerateLegacyFiles(yf, "dpl").FirstOrDefault();
        // Some years have no .DPL (WY2009); the diversion list changes little, so use the nearest year's (within 3 years) for name lookup.
        for (int off = 1; string.IsNullOrEmpty(dpl.Content) && off <= 3; off++)
            foreach (int y2 in new[] { year - off, year + off })
                if (string.IsNullOrEmpty(dpl.Content)) dpl = LegacyBasinBuilder.EnumerateLegacyFiles(Path.Combine(dataDir, y2.ToString("D4")), "dpl").FirstOrDefault();
        if (string.IsNullOrEmpty(rpt.Content) || string.IsNullOrEmpty(dpl.Content)) { Console.WriteLine($"[{basin.BasinId}] {year}: no .RPT/.DPL pair in {yf}"); return null; }

        var (legReaches, legDivs) = ParseRpt(rpt.Content, BuildRptNameIndexFromDpl(dpl.Content));
        // The .RPT prints diversion and storage flows as whole cfs (FORMAT I5), which adds up to several hundred AF a season over small
        // pumps. Where the legacy program's own allocation file is kept (WD01 SNKWRA.NAL: DIV and RD per diversion, F and AF per reach
        // at 0.1), use its values for the same days and stations instead.
        string nalPath = Path.Combine(yf, "SNKWRA.NAL");
        if (File.Exists(nalPath))
        {
            var nal = LegacySnkwraModel.LoadNal(nalPath);
            legDivs = legDivs.Select(x => x.StationId > 0 && nal.TryGetValue((x.StationId, 'D', x.Date), out var v) && v.Length >= 2 ? x with { DivCfs = v[0], StorCfs = v[1] } : x).ToList();
            legReaches = legReaches.Select(x => x.Reach < LegacySnkwraModel.JRN.Length && nal.TryGetValue((LegacySnkwraModel.JRN[x.Reach], 'F', x.Date), out var v) && v.Length >= 2 ? x with { NaturalCfs = v[0], ActualCfs = v[1] } : x).ToList();
            Console.WriteLine($"[{basin.BasinId}] {year}: legacy daily diversion and reach values from SNKWRA.NAL (unrounded)");
        }
        foreach (var nm in legDivs.Where(x => x.StationId == 0).Select(x => x.Name).Distinct()) Console.WriteLine($"[{basin.BasinId}] {year}: .RPT diversion '{nm}' has no .DPL station");
        var stouse = LegacySpaceholderLoader.LoadStouseUse(dataDir, year);

        bool isBoise = basin.BasinId.Contains("boise", StringComparison.OrdinalIgnoreCase);
        var instream = new List<InstreamDay>();
        if (basin.UseLegacyBoiseFillCounters) LegacySpaceholderLoader.ImportContractSpaceFromStorpt(basin, dataDir, year); // contract space varies by year
        var run = UnifiedAccountingEngine.RunYear(basin, dataDir, year, ReconciliationMode.StorageReport, 5, true, SlidingScaleConfig.BoiseDefault(isBoise), adjustments: adjustments?.Where(t => t.WaterYear == year).ToList(), storageChanges: storageChanges, network: network, instreamReportOut: instream);
        if (run is null) return null;
        var engByDate = run.Ledger.ToDictionary(e => e.Date);
        Directory.CreateDirectory(reportDir);

        // Reaches
        var reachCsv = new StringBuilder("Date,EngineReach,LegacyReach,LegacyName,LegacyNaturalCfs,EngineNaturalCfs,LegacyActualCfs,EngineActualCfs\n");
        var reachRows = new List<ReachSeasonComparison>();
        // Network mode on WD01: SNKWRAPC reports every reach in Milner time (the gage's flow LAG(L) days earlier, LAG <= 0), the engine in
        // gage time; compare the engine's reach on the legacy page date + LAG(L). Legacy mode runs the port, already in Milner time.
        var milnerLag = new Dictionary<int, int>();
        // an engine already in outlet time (graph reaches carrying OutletLagDays) is compared on the same date
        if (network is not null && File.Exists(Path.Combine(yf, "SNKWRA.IND")) && !basin.Reaches.Any(r => r.OutletLagDays > 0))
        {
            var ind = LegacySnkwraModel.LoadInputs(yf, null, File.Exists(Path.Combine(yf, "SNKWRA.RTS")) ? "SNKWRA.RTS" : Directory.GetFiles(yf, "*.RTS").Select(Path.GetFileName).FirstOrDefault() ?? "SNKWRA.RTS");
            for (int l = 1; l <= ind.NR; l++) milnerLag[l] = ind.LAG[l];
            Console.WriteLine($"[{basin.BasinId}] {year}: network-mode reach flows compared in Milner time (engine date = legacy date + legacy LAG)");
        }
        foreach (var (er, lr) in basin.LegacyRptReachMap.OrderBy(kv => kv.Key))
        {
            int shift = milnerLag.GetValueOrDefault(lr);
            if (milnerLag.Count > 0)
            {
                // best-fit shift for the record (diagnostic): the day offset that minimises the mean |natural flow difference|
                var legByDate = legReaches.Where(x => x.Reach == lr).ToDictionary(x => x.Date, x => x.NaturalCfs);
                var fits = Enumerable.Range(-8, 11).Select(k => (k, d: legByDate.Where(kv => engByDate.ContainsKey(kv.Key.AddDays(k)))
                    .Select(kv => Math.Abs((engByDate[kv.Key.AddDays(k)].ReachNaturalFlowAf?.GetValueOrDefault(er) ?? 0.0) / CfsToAf - kv.Value)).DefaultIfEmpty(double.NaN).Average())).Where(t => !double.IsNaN(t.d)).ToList();
                if (fits.Count > 0) { var best = fits.MinBy(t => t.d); if (best.k != shift) Console.WriteLine($"  reach {er,2} (legacy {lr,2}): legacy LAG {shift} d, best-fit shift {best.k} d (mean |dNat| {fits.First(t => t.k == shift).d:F0} -> {best.d:F0} cfs)"); }
            }
            var pairs = legReaches.Where(x => x.Reach == lr && engByDate.ContainsKey(x.Date.AddDays(shift))).Select(x =>
            {
                var e = engByDate[x.Date.AddDays(shift)];
                double en = (e.ReachNaturalFlowAf?.GetValueOrDefault(er) ?? 0.0) / CfsToAf, ea = (e.ReachStreamflowAf?.GetValueOrDefault(er) ?? 0.0) / CfsToAf;
                reachCsv.Append(CultureInfo.InvariantCulture, $"{x.Date:yyyy-MM-dd},{er},{lr},\"{x.Name}\",{x.NaturalCfs:F0},{en:F0},{x.ActualCfs:F0},{ea:F0}\n");
                return (x, en, ea);
            }).ToList();
            if (pairs.Count == 0) continue;
            reachRows.Add(new ReachSeasonComparison(er, lr, pairs[0].x.Name, pairs.Count,
                pairs.Average(p => p.x.NaturalCfs), pairs.Average(p => p.en), pairs.Average(p => Math.Abs(p.en - p.x.NaturalCfs)),
                pairs.Average(p => p.x.ActualCfs), pairs.Average(p => p.ea), pairs.Average(p => Math.Abs(p.ea - p.x.ActualCfs))));
        }

        // Diversions: legacy per-day DIVN/STOR (cfs) vs engine STN_ diversion and natural-flow award; storage = diversion - natural flow.
        var divCsv = new StringBuilder("Date,StationId,Name,LegacyDivCfs,LegacyNatCfs,LegacyStorCfs,EngineDivCfs,EngineNatCfs,EngineStorCfs\n");
        var divRows = new List<DiversionSeasonComparison>();
        foreach (var g in legDivs.Where(x => x.StationId > 0).GroupBy(x => x.StationId).OrderBy(g => g.Min(x => x.Index)))
        {
            int stn = g.Key;
            double lDiv = 0, lStor = 0, eDiv = 0, eNat = 0, eStor = 0;
            foreach (var x in g.Where(x => engByDate.ContainsKey(x.Date)).OrderBy(x => x.Date))
            {
                var e = engByDate[x.Date];
                double ed = (e.StationDiversionsAf?.GetValueOrDefault(stn) ?? 0.0) / CfsToAf, en = (e.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0) / CfsToAf;
                if (stn is 13201990 or 13201991) ed = x.DivCfs; // instream: measured use is not a canal diversion in the engine
                double es = Math.Max(0.0, ed - en);
                lDiv += x.DivCfs; lStor += x.StorCfs; eDiv += ed; eNat += en; eStor += es;
                divCsv.Append(CultureInfo.InvariantCulture, $"{x.Date:yyyy-MM-dd},{stn},\"{x.Name}\",{x.DivCfs:F0},{x.DivCfs - x.StorCfs:F0},{x.StorCfs:F0},{ed:F1},{en:F1},{es:F1}\n");
            }
            var last = g.MaxBy(x => x.Date)!;
            divRows.Add(new DiversionSeasonComparison(stn, last.Name, lDiv * CfsToAf, eDiv * CfsToAf, (lDiv - lStor) * CfsToAf, eNat * CfsToAf, lStor * CfsToAf, eStor * CfsToAf, last.UsedAf, stouse.TryGetValue(stn, out double su2) ? su2 : null));
        }

        string reachPath = Path.Combine(reportDir, $"{basin.BasinId}_{year}_rpt_reach_compare.csv");
        string divPath = Path.Combine(reportDir, $"{basin.BasinId}_{year}_rpt_diversion_compare.csv");
        File.WriteAllText(reachPath, reachCsv.ToString());
        File.WriteAllText(divPath, divCsv.ToString());
        // WD01: legacy combined canal groups, to compare storage use the way the report shows it (secondaries under the main canal)
        Dictionary<int, int>? mainOf = null;
        if (File.Exists(Path.Combine(yf, "SNKWRA.IND")) && File.Exists(Path.Combine(yf, "SNKWRA.DPL")))
        {
            var sx = LegacySnkwraModel.LoadInputs(yf, null, File.Exists(Path.Combine(yf, "SNKWRA.RTS")) ? "SNKWRA.RTS" : Directory.GetFiles(yf, "*.RTS").Select(Path.GetFileName).FirstOrDefault() ?? "SNKWRA.RTS");
            mainOf = new Dictionary<int, int>();
            foreach (var (m, others) in sx.V.Combines)
                foreach (int o in others)
                    if (sx.I[o] <= sx.ND && sx.I[m] <= sx.ND) mainOf[sx.IDN[sx.I[o]]] = sx.IDN[sx.I[m]];
        }
        var insNames = legDivs.Where(x => x.StationId > 0).GroupBy(x => x.StationId).ToDictionary(g => g.Key, g => g.First().Name);
        foreach (var (nm, st) in BuildRptNameIndexFromDpl(dpl.Content)) insNames.TryAdd(st, nm);
        string? insPath = instream.Count > 0 ? InstreamFlowReport.WriteCsv(Path.Combine(reportDir, $"{basin.BasinId}_{year}_instream.csv"), instream, insNames) : null;
        return new RptValidationResult(year, reachRows, divRows, reachPath, divPath, mainOf, instream, insNames, insPath);
    }

    public static void PrintSummary(RptValidationResult r)
    {
        Console.WriteLine($"\n=== {r.Year} REACH FLOWS (mean daily cfs; |d| = mean absolute daily difference) ===");
        Console.WriteLine($"  {"eng",3} {"leg",3} {"legacy reach",-26}{"days",5} {"legNat",8}{"engNat",8}{"|dNat|",8}  {"legAct",8}{"engAct",8}{"|dAct|",8}");
        foreach (var x in r.Reaches)
            Console.WriteLine($"  {x.EngineReach,3} {x.LegacyReach,3} {x.LegacyName,-26}{x.Days,5} {x.MeanLegacyNaturalCfs,8:F0}{x.MeanEngineNaturalCfs,8:F0}{x.MeanAbsNaturalDiffCfs,8:F0}  {x.MeanLegacyActualCfs,8:F0}{x.MeanEngineActualCfs,8:F0}{x.MeanAbsActualDiffCfs,8:F0}");

        Console.WriteLine($"\n=== {r.Year} DIVERSIONS (season AF; stor = diversion - natural flow) ===");
        Console.WriteLine($"  {"stn",-9}{"name",-17}{"legDiv",10}{"engDiv",10}{"legNat",10}{"engNat",10}{"legStor",10}{"engStor",10}{"dStor",9}{"rptUsed",10}{"stouse",10}");
        foreach (var x in r.Diversions.Where(x => x.LegacyDivAf > 0.5 || x.EngineDivAf > 0.5 || x.LegacyRptUsedAf > 0.5))
            Console.WriteLine($"  {x.StationId,-9}{x.Name,-17}{x.LegacyDivAf,10:F0}{x.EngineDivAf,10:F0}{x.LegacyNatAf,10:F0}{x.EngineNatAf,10:F0}{x.LegacyStorAf,10:F0}{x.EngineStorAf,10:F0}{x.EngineStorAf - x.LegacyStorAf,9:F0}{x.LegacyRptUsedAf,10:F0}{(x.LegacyStouseAf is double s ? s.ToString("F0") : "-"),10}");
        double tl = r.Diversions.Sum(x => x.LegacyStorAf), te = r.Diversions.Sum(x => x.EngineStorAf);
        Console.WriteLine($"  TOTAL storage: legacy {tl:N0} AF, engine {te:N0} AF, diff {te - tl:+#,0;-#,0} AF | div legacy {r.Diversions.Sum(x => x.LegacyDivAf):N0} engine {r.Diversions.Sum(x => x.EngineDivAf):N0}");
        if (r.MainOf is { Count: > 0 })
        {
            // grouped as the legacy report shows storage use: combined canals under their main canal
            var g = r.Diversions.GroupBy(x => r.MainOf.GetValueOrDefault(x.StationId, x.StationId))
                .Select(grp => (Main: grp.Key, Name: grp.FirstOrDefault(x => x.StationId == grp.Key)?.Name ?? grp.First().Name, Members: grp.Count(),
                                Leg: grp.Sum(x => x.LegacyStorAf), Eng: grp.Sum(x => x.EngineStorAf))).ToList();
            int close = g.Count(x => Math.Abs(x.Eng - x.Leg) <= Math.Max(100.0, 0.10 * x.Leg));
            Console.WriteLine($"\n  STORAGE USE BY LEGACY CANAL GROUP (combined canals under the main): {close} of {g.Count} within 10% or 100 AF; largest differences:");
            foreach (var x in g.OrderByDescending(x => Math.Abs(x.Eng - x.Leg)).Take(15))
                Console.WriteLine($"    {x.Main,-9}{x.Name,-17}{(x.Members > 1 ? $"({x.Members} canals)" : ""),-12}{x.Leg,10:F0}{x.Eng,10:F0}{x.Eng - x.Leg,10:+0;-0;0}");
        }
        if (r.Instream is { Count: > 0 }) InstreamFlowReport.PrintSummary(r.Instream, r.InstreamNames);
        Console.WriteLine($"  CSVs: {r.ReachCsvPath}\n        {r.DiversionCsvPath}{(r.InstreamCsvPath is null ? "" : "\n        " + r.InstreamCsvPath)}");
    }
}
