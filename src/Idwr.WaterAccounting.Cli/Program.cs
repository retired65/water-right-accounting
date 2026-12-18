using Idwr.WaterAccounting.Core.Reporting;
using System.Text.Json;
using System.Text.Json.Serialization;
using Idwr.WaterAccounting.Core;
using Idwr.WaterAccounting.Core.Accounting;

string dir = args.SkipWhile(a => a != "--dir").Skip(1).FirstOrDefault() ?? (args.FirstOrDefault() is string f && !f.StartsWith("--") ? f : @"D:\Data\BoiseRiver");
string? explicitBasin = args.SkipWhile(a => a != "--basin").Skip(1).FirstOrDefault();
string basinId = explicitBasin ?? Path.GetFileName(dir.TrimEnd('\\', '/')).ToLowerInvariant();
string? connStr = args.SkipWhile(a => a != "--sql").Skip(1).FirstOrDefault();
bool useLags = !args.Contains("--no-lags");
bool? slidingScaleOverride = args.Contains("--no-sliding-scale") ? false : args.Contains("--sliding-scale") ? true : null;
var solverMode = args.Contains("--iterative") ? SolverMode.Iterative : SolverMode.DirectPass; var reachLossMode = args.SkipWhile(a => a != "--reach-loss-mode").Skip(1).FirstOrDefault()?.ToLowerInvariant() is "proportional" or "prop" ? ReachLossAllocationMode.Proportional : ReachLossAllocationMode.NaturalFlowWriteOff; var recMode = args.Contains("--nested-downstream") ? ReconciliationMode.NestedDownstream : ReconciliationMode.StorageReport;   // the validated storage path (as --verify-rpt / --verify-storpt); --storage-report-mode kept for compatibility
string? rtsOverride = args.SkipWhile(a => a != "--rts-file").Skip(1).FirstOrDefault();
string? rentalLeases = args.SkipWhile(a => a != "--rental-leases").Skip(1).FirstOrDefault();
string? adjustmentsPath = args.SkipWhile(a => a != "--adjustments").Skip(1).FirstOrDefault();
var wmTransactions = !string.IsNullOrWhiteSpace(adjustmentsPath) ? WatermasterLedgerEngine.LoadTransactions(adjustmentsPath) : null;
var wmAuditLog = new List<WatermasterAuditEntry>();
string basinJsonPath = Path.Combine("basins", basinId, "basin.json");
var jsonOpts = new JsonSerializerOptions { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

if (args.Contains("--export-graphml"))
{
    string wrpodDbf = args.SkipWhile(a => a != "--wrpod-dbf").Skip(1).FirstOrDefault() ?? @"D:\Data\wrpod\wrpod.dbf";
    var targetBasins = explicitBasin is not null
        ? new[] { explicitBasin }
        : Directory.GetDirectories("basins").Select(Path.GetFileName).Where(b => File.Exists(Path.Combine("basins", b!, "basin.json"))).ToArray();

    // the network the model runs on: GIS graph with each node's graph-derived gain reach (network mode, --use-gis-network --year Y)
    if (args.Contains("--use-gis-network") && explicitBasin is not null)
    {
        int gYr = int.TryParse(args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault(), out int gy) ? gy : 2011;
        var gCfg = BasinConfiguration.LoadFromFile(Path.Combine("basins", explicitBasin, "basin.json"));
        var gNet = RiverNetwork.LoadFromGisCsvs(Path.Combine("basins", "gis_export"), explicitBasin);
        var (dBasin, dNet, dRep) = gCfg.ReachTopology == "graph" ? NetworkReachDeriver.ForYear(gCfg, gNet, dir, gYr) : (gCfg, gNet, null);
        var endReach = dBasin.Reaches.SelectMany(r => new[] { r.DownstreamGageStn }.Concat(r.CoOutflowStns ?? new List<int>()).Select(g => (g, r.ReachIndex)))
            .GroupBy(t => t.g).ToDictionary(g => g.Key, g => g.First().ReachIndex);
        static int StnOf(RiverNode n) => n switch { DiversionNode d => d.StationId, StreamGageNode s => s.GageId, HeadwaterInflowNode h => h.GageId, ConfluenceNode c => c.StationId, ReturnFlowInflowNode r => r.StationId, ReservoirNode rv when rv.NodeId.StartsWith("RES_") && int.TryParse(rv.NodeId.AsSpan(4), out int rvs) => rvs, _ => 0 };
        var memo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int ReachOf(RiverNode n)
        {
            if (memo.TryGetValue(n.NodeId, out int m)) return m;
            memo[n.NodeId] = 0;
            int s = StnOf(n);
            // a reach-end gage belongs to its reach; any station to its derived reach; otherwise the reach of the first river node below
            int r = s > 0 && endReach.TryGetValue(s, out int er) ? er : s > 0 && dBasin.StationToReach.TryGetValue(s, out int sr) ? sr
                  : n.OutgoingEdges.OrderBy(e => e.ReachSubtype is 1 or 2 ? 0 : 1).Select(e => ReachOf(e.ToNode)).FirstOrDefault(x => x > 0);
            return memo[n.NodeId] = r;
        }
        string gOut = Path.Combine("basins", explicitBasin, $"{explicitBasin}_gis_network_{gYr}.graphml");
        // basin.json rules that touch each station
        var rules = new Dictionary<int, List<string>>();
        void Rule(int st, string what) { if (st > 0) (rules.TryGetValue(st, out var l) ? l : rules[st] = new List<string>()).Add(what); }
        foreach (var c in dBasin.CanalDeliveries)
        {
            Rule(c.HeadStation, $"CanalDelivery {c.Mode} head");
            foreach (int s0 in c.DeliveredAt) Rule(s0, "CanalDelivery delivered-at gage");
            if (c.BranchedAboveGage is int bg) Rule(bg, "CanalDelivery branched-above gage");
            foreach (int s0 in c.Receivers) Rule(s0, "CanalDelivery receiver");
        }
        foreach (var d0 in dBasin.DiversionDerivations)
        {
            Rule(d0.ParentStn, $"DiversionDerivation parent of {d0.ChildStn}"); Rule(d0.ChildStn, $"DiversionDerivation child of {d0.ParentStn}");
            if (d0.ParentLessGage is int lg) Rule(lg, $"DiversionDerivation gage for {d0.ChildStn}");
            foreach (int s0 in d0.PlusGageExcess ?? Array.Empty<int>()) Rule(s0, $"DiversionDerivation excess gage for {d0.ChildStn}");
        }
        foreach (var c in dBasin.CanalChannels) Rule(c.HeadGage, $"CanalChannel head gage ({c.HeadNode})");
        foreach (var m0 in dBasin.ReachGainModels) { Rule(m0.DownstreamGage, "ReachGainModel reach end"); Rule(m0.IndexStation, $"ReachGainModel index for {m0.DownstreamGage}"); }
        foreach (var rs0 in dBasin.RightRateSchedules) Rule(rs0.Station, $"RightRateSchedule code {rs0.SpecialRuleCode}");
        foreach (var t0 in dBasin.RightTransfers) { Rule(t0.FromStn, $"RightTransfer code {t0.SpecialRuleCode} to {t0.ToStn}"); Rule(t0.ToStn, $"RightTransfer from {t0.FromStn}"); }
        foreach (int s0 in dBasin.UnmeasuredInstreamRightsKeptAt ?? new List<int>()) Rule(s0, "instream right kept (unmeasured)");
        foreach (int s0 in dBasin.MeasuredInstreamStationSet) Rule(s0, "measured instream release");
        foreach (var (a0, t0) in dBasin.GageAliases) { Rule(a0, $"GageAlias -> {t0}"); Rule(t0, $"GageAlias <- {a0}"); }
        foreach (var g0 in dBasin.CombinedGroups) Rule(g0.StationId, $"CombinedGroup {g0.GroupNum} ({g0.Tag})");
        foreach (var r0 in dBasin.Reaches)
        {
            foreach (int s0 in r0.CanalInflowStns ?? new List<int>()) Rule(s0, $"canal/exchange inflow to reach {r0.ReachIndex}");
            foreach (int s0 in r0.CanalOutflowStns ?? new List<int>()) Rule(s0, $"canal return counted leaving reach {r0.ReachIndex}");
            foreach (int s0 in r0.CoOutflowStns ?? new List<int>()) Rule(s0, $"second outlet of reach {r0.ReachIndex}");
        }
        string? RulesOf(RiverNode n) => StnOf(n) is int rsn && rsn > 0 && rules.TryGetValue(rsn, out var rl) ? string.Join("; ", rl.Distinct()) : null;
        // reach definitions
        var reachesJson = JsonSerializer.Serialize(dBasin.Reaches.Select(r0 => new
        {
            reach = r0.ReachIndex, name = r0.Name, outlet = r0.DownstreamGageStn, secondOutlets = r0.CoOutflowStns, inflow = r0.UpstreamGageStn,
            tributaryInflows = r0.TributaryInflowStns, canalInflows = r0.CanalInflowStns, canalOutflows = r0.CanalOutflowStns, reservoir = r0.ReservoirStn,
            lagDays = r0.LagDays, outletLagDays = r0.OutletLagDays, gainAveragingDays = dBasin.GainAveragingDays.GetValueOrDefault(r0.ReachIndex, 1)
        }), new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        // allocator main path at every node
        var primaryIds = WaterRightAllocator.PrimaryOutEdges(dNet.GetTopologicalOrder()).Values.Select(e => e.EdgeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // stations without a node, placed by their legacy reach
        var onGraph = dNet.Nodes.Select(StnOf).Where(x => x > 0).ToHashSet();
        var dplNames = new Dictionary<int, string>();
        string yDir = Path.Combine(dir, gYr.ToString("D4"));
        foreach (var dplPath in Directory.Exists(yDir) ? Directory.GetFiles(yDir, "*.DPL") : Array.Empty<string>())
            foreach (var (nm0, st0) in LegacyRptValidator.BuildRptNameIndexFromDpl(File.ReadAllText(dplPath, System.Text.Encoding.Latin1))) dplNames.TryAdd(st0, nm0);
        var offGraph = dBasin.StationToReach.Where(kv => !onGraph.Contains(kv.Key))
            .Select(kv => ($"OFF_{kv.Key}", dplNames.GetValueOrDefault(kv.Key, kv.Key.ToString()), kv.Value, kv.Key, rules.TryGetValue(kv.Key, out var rl) ? string.Join("; ", rl.Distinct()) : null)).ToList();
        // legacy reach and NHD stream per node/edge (scripts/node_legacy_reaches.py), when that table exists for the year
        var nodeLeg = new Dictionary<string, (int, string, string)>(StringComparer.OrdinalIgnoreCase);
        var edgeLeg = new Dictionary<string, (int, string, string)>(StringComparer.OrdinalIgnoreCase);
        string legCsv = Path.Combine("basins", explicitBasin, $"node_legacy_reaches_{gYr}.csv");
        if (File.Exists(legCsv))
            foreach (var line in File.ReadLines(legCsv).Skip(1))
            {
                var cols = ParseCsvLine(line);
                if (cols.Count < 6) continue;
                var v = (int.TryParse(cols[2], out int lrv) ? lrv : 0, cols[3], cols[5]);
                (cols[0] == "edge" ? edgeLeg : nodeLeg)[cols[1]] = v;
            }
        dNet.ExportToGraphMl(gOut, new RiverNetwork.GraphMlExtras(ReachOf, RulesOf, primaryIds, reachesJson, offGraph, nodeLeg, edgeLeg));
        if (nodeLeg.Count > 0) Console.WriteLine($"[{explicitBasin}] {gYr}: legacy reach / NHD stream names from {legCsv} ({nodeLeg.Count} nodes, {edgeLeg.Count} edges)");
        Console.WriteLine($"[{explicitBasin}] {gYr}: graphml extras: {dBasin.Reaches.Count} reach definitions, {primaryIds.Count} main-path edges, {dNet.Nodes.Count(n => RulesOf(n) is not null)} nodes with basin.json rules, {offGraph.Count} off-graph stations");
        var byType = dNet.Edges.GroupBy(e => e.IsReturnFlowPath || e.ReachSubtype == 4 ? "return" : e.ReachSubtype switch { 2 => "tributary", 3 => "canal", _ => "river" }).ToDictionary(g => g.Key, g => g.Count());
        int splits = dNet.Nodes.Count(n => n.OutgoingEdges.Count > 1), joins = dNet.Nodes.Count(n => n.IncomingEdges.Count > 1);
        Console.WriteLine($"[{explicitBasin}] {gYr}: GIS network {dNet.Nodes.Count} nodes, {dNet.Edges.Count} edges ({string.Join(", ", byType.OrderBy(kv => kv.Key).Select(kv => $"{kv.Value} {kv.Key}"))}); {splits} splits, {joins} joins; {dBasin.Reaches.Count} gain reaches; {memo.Count(kv => kv.Value > 0)} nodes in a reach -> {gOut}");
        return;
    }
    foreach (var b in targetBasins)
    {
        string bJson = Path.Combine("basins", b!, "basin.json");
        var bCfg = BasinConfiguration.LoadFromFile(bJson);
        var net = RiverNetwork.FromBasinConfiguration(bCfg);
        string gmlOut = Path.Combine("basins", b!, $"{b}_network.graphml");
        string uJsonGml = Path.Combine("basins", b!, "unified_rights.json");

        int utmHits = IdwrDbfVerifier.AttachUtmCoordinatesToNetwork(net, wrpodDbf, uJsonGml);
        net.ExportToGraphMl(gmlOut); if (args.Contains("--export-gis")) net.ExportToGisCsvs(Path.Combine("basins", "gis_export"), b!);
        Console.WriteLine($"[{b}] Exported {net.Nodes.Count} nodes ({utmHits} .SHP UTM matches) and {net.Edges.Count} edges -> {gmlOut}");
    }
    return;
}

if (args.Contains("--import-storpt-space"))
{
    var bCfg = BasinConfiguration.LoadFromFile(basinJsonPath);
    int cnt = LegacySpaceholderLoader.ImportContractSpaceFromStorpt(bCfg, dir, 2005);
    bCfg.SaveToFile(basinJsonPath);
    Console.WriteLine($"[{basinId}] Imported {cnt} contract spaceholders from STORPT -> {basinJsonPath}");
    return;
}

if (args.Contains("--replay-storage"))
{
    // Replays the BOISTO storage-accounting steps from each year's published storage report (legacy STORPT or the original PDF text).
    string? yrArg = args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault();
    int sYr = int.TryParse(yrArg, out int yP) ? yP : 1986, eYr = int.TryParse(yrArg, out yP) ? yP : 2026;
    for (int y = sYr; y <= eYr; y++)
        if (LegacyBoistoReplay.Load(dir, y) is { Users.Count: > 0 } rep)
        {
            Console.Write(LegacyBoistoReplay.Format(LegacyBoistoReplay.Replay(rep)));
            var dpl = LegacyBasinBuilder.EnumerateLegacyFiles(Path.Combine(dir, y.ToString("D4")), "dpl").FirstOrDefault();
            var dplNames = string.IsNullOrEmpty(dpl.Content) ? null : LegacyRptValidator.BuildRptNameIndexFromDpl(dpl.Content);
            var rollups = File.Exists(basinJsonPath) ? BasinConfiguration.LoadFromFile(basinJsonPath).CanalRollups : null;
            Console.Write(LegacyBoistoReplay.CompareUseWithWra(rep, dir, dplNames, rollups));
        }
    return;
}

if (args.Contains("--snkwra"))
{
    // Port of the WD01 Upper Snake legacy program SNKWRAPC, run from the year folder's own inputs and compared with its SNKWRA.NAL.
    int yr = int.TryParse(args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault(), out int yS) ? yS : 2011;
    string yDir = Path.Combine(dir, yr.ToString("D4"));
    var specs = LegacySnkwraModel.LoadRunSpecs(Path.Combine("basins", "snake_wd01", "snkwra_runs.json"));
    if (!specs.TryGetValue(yr, out var ySpec)) { Console.WriteLine($"no SNKWRAPC run description for {yr} in basins/snake_wd01/snkwra_runs.json (have {string.Join(", ", specs.Keys)})"); return; }
    var sNal = LegacySnkwraModel.LoadNal(Path.Combine(yDir, "SNKWRA.NAL"));
    var (sx, sDays, sNotes) = LegacySnkwraModel.RunWaterYear(yDir, yr, ySpec, sNal);
    sNotes.ForEach(Console.WriteLine);
    Console.Write(LegacySnkwraModel.Compare(sx, sDays, sNal));
    foreach (var s in (args.SkipWhile(a => a != "--detail").Skip(1).FirstOrDefault() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        Console.Write(int.Parse(s) < 100 ? LegacySnkwraModel.DetailReach(sx, sDays, sNal, int.Parse(s)) : LegacySnkwraModel.DetailDiversion(sx, sDays, sNal, int.Parse(s)));
    return;
}

if (args.Contains("--snksto"))
{
    // Port of the WD01 storage program SNKSTO, run on the final storage report's input files and compared with its report and outputs.
    int yr = int.TryParse(args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault(), out int yS) ? yS : 2011;
    var all = JsonSerializer.Deserialize<Dictionary<int, JsonElement>>(File.ReadAllText(Path.Combine("basins", "snake_wd01", "snksto_runs.json")),
        new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip })!;
    if (!all.TryGetValue(yr, out var spec)) { Console.WriteLine($"no SNKSTO run description for {yr} in basins/snake_wd01/snksto_runs.json"); return; }
    string Str(string k) => spec.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
    string sDir = Path.Combine(dir, yr.ToString("D4"), Str("dir"));
    var ans = new SnkstoAnswers(spec.TryGetProperty("totalEvaporation", out var te) ? te.GetDouble() : 0.0,
        spec.TryGetProperty("floodAccounts", out var fa) ? fa.EnumerateArray().Select(e => e.GetInt32()).ToArray() : null);
    var log = new System.Text.StringBuilder();
    var res = LegacySnkstoModel.Run(sDir, ans, log);
    Console.WriteLine($"=== SNKSTO port {yr}: {res.JE} storage users, {sDir} ===");
    Console.Write(log);
    Console.Write(LegacySnkstoModel.Compare(res, Path.Combine(sDir, Str("report")), Str("snkcan") is { Length: > 0 } c ? Path.Combine(sDir, c) : null,
        Str("cry") is { Length: > 0 } cr ? Path.Combine(sDir, cr) : null));

    // Storage use in USEIN.DAT vs the SNKWRA port's season storage use (goal 2: legacy per-diversion storage use)
    var wSpecs = LegacySnkwraModel.LoadRunSpecs(Path.Combine("basins", "snake_wd01", "snkwra_runs.json"));
    if (wSpecs.TryGetValue(yr, out var wSpec))
    {
        string yDir = Path.Combine(dir, yr.ToString("D4"));
        var (wx, wDays, _) = LegacySnkwraModel.RunWaterYear(yDir, yr, wSpec, LegacySnkwraModel.LoadNal(Path.Combine(yDir, "SNKWRA.NAL")));
        var last = wDays[^1];
        // SNKWRA reports a combined (common-right) canal's storage use under its main canal; total USEIN the same way
        var mainOf = new Dictionary<int, int>();
        foreach (var (m, others) in wx.V.Combines) foreach (int o in others) if (wx.I[o] <= wx.ND && wx.I[m] <= wx.ND) mainOf[wx.IDN[wx.I[o]]] = wx.IDN[wx.I[m]];
        var useBy = new Dictionary<int, double>();
        for (int i = 1; i <= res.JE; i++) { int st = mainOf.GetValueOrDefault(res.ID[i], res.ID[i]); useBy[st] = useBy.GetValueOrDefault(st) + res.Used[i]; }
        int n = 0, ok = 0; var off = new List<string>();
        foreach (var (st, used) in useBy)
        {
            int l = Array.IndexOf(wx.IDN, st);
            if (l <= 0 || (used == 0 && last.STOR[l] == 0)) continue;
            n++;
            if (Math.Abs(used - last.STOR[l]) <= 1.0) ok++; else off.Add($"{st} {wx.DivNames[l],-16} USEIN {used,10:F1}  SNKWRA port {last.STOR[l],10:F1}");
        }
        Console.WriteLine($"  USEIN.DAT storage use vs SNKWRA port season use (STOR on {last.Date:yyyy-MM-dd}, combined canals under the main): {ok} of {n} within 1 AF");
        off.Take(20).ToList().ForEach(s => Console.WriteLine("    " + s));
    }
    return;
}

if (args.Contains("--verify-rpt"))
{
    string? yrArg = args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault();
    int sYr = int.TryParse(yrArg, out int yP) ? yP : 1986, eYr = int.TryParse(yrArg, out yP) ? yP : 2015;
    var bCfg = BasinConfiguration.LoadFromFile(basinJsonPath);
    if (args.Contains("--signed-reach-gains")) bCfg.SignedReachGains = true; // experiment: carry losing reaches as negative gains
    var stoChanges = StorageHistoryTracker.BuildContinuousStorageEvents(bCfg, dir);
    // network mode: route on the GIS export instead of the legacy reach order (legacy mode when absent)
    var vNet = args.Contains("--use-gis-network") ? RiverNetwork.LoadFromGisCsvs(Path.Combine("basins", "gis_export"), basinId) : null;
    if (vNet is not null) Console.WriteLine($"[network mode: GIS export {vNet.Nodes.Count} nodes, {vNet.Edges.Count} edges]");
    for (int y = sYr; y <= eYr; y++)
    {
        var (yCfg, yNet) = (bCfg, vNet);
        if (vNet is not null)
        {
            // network mode: gain reaches from the graph when the basin asks for it (ReachTopology = "graph")
            var (dBasin, dNet, dRep) = NetworkReachDeriver.ForYear(bCfg, vNet, dir, y);
            if (dRep is not null) Console.Write($"[{basinId}] {y}: graph-derived gain reaches\n{dRep}");
            (yCfg, yNet) = (dBasin, dNet);
        }
        if (LegacyRptValidator.ValidateAgainstRpt(yCfg, dir, y, Path.Combine("basins", "reports"), stoChanges, wmTransactions, yNet) is { } res)
            LegacyRptValidator.PrintSummary(res);
    }
    return;
}

if (args.Contains("--verify-storpt"))
{
    string? yrArg = args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault();
    int sYr = int.TryParse(yrArg, out int yParsed) ? yParsed : 1986;
    int eYr = int.TryParse(yrArg, out yParsed) ? yParsed : 2015;
    var bCfg = BasinConfiguration.LoadFromFile(basinJsonPath);
    var rows = LegacyStorptValidator.ValidateAgainstStorpt(bCfg, dir, sYr, eYr, wmTransactions, wmAuditLog, storageChanges: StorageHistoryTracker.BuildContinuousStorageEvents(bCfg, dir), printAllotmentUseSplit: args.Contains("--allotment-split"));
    if (wmAuditLog.Count > 0) { string aCsv = Path.Combine("basins", "reports", $"{basinId}_adjustment_audit.csv"); WatermasterLedgerEngine.ExportAuditCsv(aCsv, wmAuditLog); Console.WriteLine($"Exported {wmAuditLog.Count} Watermaster audit entries -> {aCsv}"); }
    var displayRows = int.TryParse(yrArg, out _) ? rows : rows.Take(40);
    foreach (var r in displayRows)
        Console.WriteLine($"  {r.Year} | {r.SpaceholderName,-26} | STORPT={r.LegacyStorptEndAf,10:N1} AF | Engine={r.EngineEndAf,10:N1} AF | Diff={r.VarianceAf,+9:N1} AF");
    return;
}

if (args.Contains("--forensic-audit"))
{
    string dataRoot = args.SkipWhile(a => a != "--data-root").Skip(1).FirstOrDefault() ?? @"D:\Data";
    var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["boise_wd63"]="BoiseRiver", ["payette_wd65"]="PayetteRiver", ["snake_wd01"]="SnakeRiver", ["bear_wd11"]="BearRiver", ["biglost_wd34"]="BigLostRiver" };
    var allBasins = new List<(BasinConfiguration, string)>();
    foreach (var bDir in Directory.GetDirectories("basins").OrderBy(d => d))
    {
        string bId = Path.GetFileName(bDir), bJson = Path.Combine(bDir, "basin.json");
        if (!File.Exists(bJson)) continue;
        var bCfg = BasinConfiguration.LoadFromFile(bJson);
        string dDir = Directory.EnumerateDirectories(bDir, "19*").Concat(Directory.EnumerateDirectories(bDir, "20*")).Any() ? bDir : Path.Combine(dataRoot, aliases.GetValueOrDefault(bId, bId));
        if (Directory.Exists(dDir)) LegacySpaceholderLoader.ImportContractSpaceFromStorpt(bCfg, dDir, 2005);
        allBasins.Add((bCfg, dDir));
    }
    ForensicAuditEngine.RunAllBasins(allBasins, 1985, 2025, 1.0);
    return;
}

if (args.Contains("--benchmark-rts"))
{
    var bCfg = BasinConfiguration.LoadFromFile(basinJsonPath);
    var rows = LegacyStorptValidator.CompareLegacyVsCleanRts(bCfg, dir, Path.Combine("basins", basinId, "clean_unified.rts"));
    foreach (var r in rows)
        Console.WriteLine($"  {r.Year} | PassThru Legacy={r.LegacyPassThroughAf,10:N1} vs Clean={r.CleanPassThroughAf,10:N1} (Delta={r.PassThroughDeltaAf,+9:N1} AF) | End={r.CleanEndStorageAf,9:N1} AF");
    return;
}

if (args.Contains("--detect-rts-errors"))
{
    var rtsSample = LegacyBasinBuilder.EnumerateLegacyFiles(dir, "rts").OrderByDescending(x => x.Content.Length).FirstOrDefault();
    if (!string.IsNullOrEmpty(rtsSample.Content))
    {
        var errs = SlidingScaleWaterRightSplitter.DetectLegacyRtsSlidingScaleErrors(LegacyFortranParser.ParseRts(rtsSample.Content));
        foreach (var e in errs)
            Console.WriteLine($"  {FormatStn(basinJsonPath, e.StationId),-38} | {e.PriorityDate} | {e.ErrorType,-22} | {e.Details}");
    }
    return;
}

if (args.Contains("--export-storage-changes")) { var bCfg = File.Exists(basinJsonPath) ? BasinConfiguration.LoadFromFile(basinJsonPath) : LegacyBasinBuilder.BuildFromFolder(dir, basinId); string outStc = Path.Combine("basins", basinId, $"{basinId}_storage_changes.json"); int cnt = StorageHistoryTracker.ExportStorageEventsJson(bCfg, dir, outStc); Console.WriteLine($"Exported {cnt} historical storage change/transfer events -> {outStc}"); return; }
if (args.Contains("--export-wr-changes")) { var bCfg = File.Exists(basinJsonPath) ? BasinConfiguration.LoadFromFile(basinJsonPath) : LegacyBasinBuilder.BuildFromFolder(dir, basinId); string outWrc = Path.Combine("basins", basinId, $"{basinId}_water_right_changes.json"); int cnt = RtsHistoryTracker.ExportChangeEventsJson(bCfg, dir, outWrc, slidingScaleOverride ?? bCfg.DefaultSlidingScale); Console.WriteLine($"Exported {cnt} historical water-right change events -> {outWrc}"); return; }
if (args.Contains("--audit-rts"))
{
    Console.WriteLine($"=== ANNUAL .RTS WATER RIGHT CHANGE AUDIT ({dir}) ===");
    var changes = RtsHistoryTracker.AnalyzeAnnualChanges(dir);
    Console.WriteLine($"Detected {changes.Count} water-right change events across archive years:\n");
    foreach (var c in changes)
        Console.WriteLine($"  {c.Year} | {c.EventType,-17} | {FormatStationsInText(basinJsonPath, c.Details)}");
    return;
}

if (args.Contains("--export-clean-rts"))
{
    string uJson = Path.Combine("basins", basinId, "unified_rights.json");
    if (File.Exists(uJson))
    {
        var unified = JsonSerializer.Deserialize<List<WaterRight>>(File.ReadAllText(uJson), jsonOpts)!;
        SlidingScaleWaterRightSplitter.GenerateCleanRtsFile(unified, Path.Combine("basins", basinId, "clean_unified.rts"), false);
        SlidingScaleWaterRightSplitter.GenerateCleanRtsFile(unified, Path.Combine("basins", basinId, "clean_presplit_60_15_25.rts"), true);
        Console.WriteLine($"Exported clean .RTS files to basins\\{basinId}\\");
    }
    return;
}

BasinConfiguration basin = (args.Contains("--build-from") || !File.Exists(basinJsonPath))
    ? LegacyBasinBuilder.BuildFromFolder(dir, basinId)
    : BasinConfiguration.LoadFromFile(basinJsonPath);
if (args.Contains("--build-from") || !File.Exists(basinJsonPath)) basin.SaveToFile(basinJsonPath);
bool useSlidingScale = slidingScaleOverride ?? basin.DefaultSlidingScale;
int ftIdx = Array.IndexOf(args, "--flood-threshold");
if (ftIdx >= 0 && ftIdx + 1 < args.Length && double.TryParse(args[ftIdx + 1], out double ftPct))
    basin.FloodControlStorageThresholdRatio = Math.Clamp(ftPct / 100.0, 0.0, 1.0);
int fcIdx = Array.IndexOf(args, "--flood-cutoff");
if (fcIdx >= 0 && fcIdx + 1 < args.Length) {
    var a = args[fcIdx + 1].Trim();
    if (a.Equals("peak", StringComparison.OrdinalIgnoreCase)) basin.UseAllocationPeakCutoff = true;
    else if (a.Contains(':')) {
        var p = a.Split(':'); var s = p[0].Split('-', '/'); var e = p[1].Split('-', '/');
        if (s.Length == 2 && e.Length == 2) {
            basin.UseAllocationPeakCutoff = false;
            basin.FloodControlStartMonth = int.Parse(s[0]); basin.FloodControlStartDay = int.Parse(s[1]);
            basin.FloodControlEndMonth = int.Parse(e[0]); basin.FloodControlEndDay = int.Parse(e[1]);
        }
    }
}

Console.WriteLine($"=== IDWR UNIFIED RUNNER [{basin.BasinName}] (Lags: {useLags} | SlidingScale 60/15/25: {useSlidingScale} | Solver: {solverMode} | ReachLoss: {reachLossMode}) ===");
if (!string.IsNullOrWhiteSpace(connStr)) SqlRepository.EnsureSchema(connStr);

bool exportTs = args.Contains("--export-timeseries"); bool isContinuous = args.Contains("--continuous"); Dictionary<(int StationId, int Tier), double>? continuousCarryover = null; List<WaterRight>? continuousRights = null; List<SpaceholderAccount>? continuousAccounts = null; int stcIdx = Array.IndexOf(args, "--storage-changes"); var stChanges = (stcIdx >= 0 && stcIdx + 1 < args.Length) ? StorageHistoryTracker.LoadFromFile(args[stcIdx + 1]) : (recMode == ReconciliationMode.StorageReport ? StorageHistoryTracker.BuildContinuousStorageEvents(basin, dir) : null); int wrcIdx = Array.IndexOf(args, "--water-right-changes"); var wrChanges = (wrcIdx >= 0 && wrcIdx + 1 < args.Length) ? WaterRightChangeEngine.LoadFromFile(args[wrcIdx + 1]) : null; bool exportRep = args.Contains("--export-report");
bool writeLegacyReports = args.Contains("--write-legacy-reports");
string? storeRptPath = args.SkipWhile(a => a != "--write-store-rpt").Skip(1).FirstOrDefault();
string? wraRptPath = args.SkipWhile(a => a != "--write-wra-rpt").Skip(1).FirstOrDefault();
int wraIntervalDays = int.TryParse(args.SkipWhile(a => a != "--wra-interval").Skip(1).FirstOrDefault(), out int wInt) ? Math.Max(1, wInt) : 1;
if (writeLegacyReports)
{
    storeRptPath ??= Path.Combine("basins", "reports", $"{basinId}_STORE.RPT");
    wraRptPath ??= Path.Combine("basins", "reports", $"{basinId}_WRA.RPT");
} var runSummaries = new List<YearlyRunSummary>();
bool watchOnly = args.Contains("--watch-only");
string? watchNodesArg = args.SkipWhile(a => a != "--watch-nodes").Skip(1).FirstOrDefault();
var watchSet = !string.IsNullOrWhiteSpace(watchNodesArg)
    ? new HashSet<string>(watchNodesArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase)
    : null;
bool writeFullTs = exportTs && !watchOnly;
Directory.CreateDirectory(Path.Combine("basins", "gis_export"));
string storOut = Path.Combine("basins", "gis_export", $"{basinId}_storage_timeseries.csv");
using var storFs = new FileStream(storOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
using var storWriter = new StreamWriter(storFs, System.Text.Encoding.UTF8) { AutoFlush = true };
int storRowCount = 0;
if (exportTs) storWriter.WriteLine("SimDate,BasinId,PhysStorageAf,PassThroughAf,FloodReleaseAf,AccountName,BalanceAf");
string stnOut = Path.Combine("basins", "gis_export", $"{basinId}_station_timeseries.csv");
using var stnFs = new FileStream(stnOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
using var stnWriter = new StreamWriter(stnFs, System.Text.Encoding.UTF8) { AutoFlush = true };
int stnRowCount = 0;
if (exportTs) stnWriter.WriteLine("SimDate,BasinId,NodeId,StationOrGageId,MeasuredDiversionAf,NaturalFlowAllocAf,StorageDrawAf,StreamflowAf");
string edgeOut = Path.Combine("basins", "gis_export", $"{basinId}_edge_timeseries.csv");
using var edgeFs = new FileStream(edgeOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
using var edgeWriter = new StreamWriter(edgeFs, System.Text.Encoding.UTF8) { AutoFlush = true };
int edgeRowCount = 0;
if (exportTs) edgeWriter.WriteLine("SimDate,BasinId,EdgeId,NaturalFlowRoutedAf,NaturalFlowLossAf,StoredFlowLossAf,BranchRightConveyedAf");
string resOut = Path.Combine("basins", "gis_export", $"{basinId}_reservoir_timeseries.csv");
using var resFs = new FileStream(resOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
using var resWriter = new StreamWriter(resFs, System.Text.Encoding.UTF8) { AutoFlush = true };
int resRowCount = 0;
var resPrevContents = new Dictionary<int, double>();
if (exportTs) resWriter.WriteLine("SimDate,BasinId,ReservoirStn,FillTier,ContentsAf,ChangeAf,NaturalAccrualAf,AccountTotalAf");
string mbOut = Path.Combine("basins", "gis_export", $"{basinId}_mass_balance_timeseries.csv");
using var mbFs = new FileStream(mbOut, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
using var mbWriter = new StreamWriter(mbFs, System.Text.Encoding.UTF8) { AutoFlush = true };
if (exportTs) mbWriter.WriteLine("SimDate,BasinId,HeadwaterInflowAf,NaturalGainAf,ReturnFlowAf,MeasuredDiversionAf,AllocatedDiversionAf,OutletPassThroughAf,FloodReleaseAf,ConveyanceLossAf,DeltaStorageAf,ObservedResidualAf,AccountingResidualAf,ReachGainNetAf,PaperMinusPhysicalAf,WaterYear");
var reachGageMap = basin.Reaches.ToDictionary(r => r.ReachIndex, r => r.DownstreamGageStn);   // replaced per year by the year's (graph-derived) reaches

RiverNetwork? activeNetwork = null;
if (args.Contains("--use-gis-network"))
{
    activeNetwork = RiverNetwork.LoadFromGisCsvs(Path.Combine("basins", "gis_export"), basinId);
    if (activeNetwork is not null)
        Console.WriteLine($"[Directed GIS Network Routing: {activeNetwork.Nodes.Count} nodes, {activeNetwork.Edges.Count} edges]");
}
else if (args.Contains("--node-routing"))
{
    activeNetwork = RiverNetwork.FromBasinConfiguration(basin);
    Console.WriteLine($"[Directed Basin Network Routing: {activeNetwork.Nodes.Count} nodes, {activeNetwork.Edges.Count} edges]");
}

string? singleYrArg = args.SkipWhile(a => a != "--year").Skip(1).FirstOrDefault();
string? startYrArg  = args.SkipWhile(a => a != "--start-year").Skip(1).FirstOrDefault();
string? endYrArg    = args.SkipWhile(a => a != "--end-year").Skip(1).FirstOrDefault();
int runStartYr = int.TryParse(singleYrArg, out int parsedSingleYr) ? parsedSingleYr
               : int.TryParse(startYrArg, out int parsedStartYr) ? parsedStartYr : 1986;
int runEndYr   = int.TryParse(singleYrArg, out parsedSingleYr) ? parsedSingleYr
               : int.TryParse(endYrArg, out int parsedEndYr) ? parsedEndYr : 2025;
for (int yr = runStartYr; yr <= runEndYr; yr++)
{
    // network mode: per-year gain reaches from the graph when the basin asks for it (ReachTopology = "graph")
    var (yrBasin, yrNet, yrRep) = activeNetwork is not null && args.Contains("--use-gis-network") ? NetworkReachDeriver.ForYear(basin, activeNetwork, dir, yr) : (basin, activeNetwork, null);
    if (yrRep is not null) Console.Write($"[{basinId}] {yr}: graph-derived gain reaches\n{yrRep}");
    var yrIns = new List<InstreamDay>();
    reachGageMap = yrBasin.Reaches.ToDictionary(r => r.ReachIndex, r => r.DownstreamGageStn);
    if (watchOnly && watchSet is not null)
    {
        // a watched gage gets daily values only when it ends an accounting reach; say so once instead of leaving the chart waiting
        var endGages = reachGageMap.Values.Select(g => $"GAGE_{g}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tok in watchSet.Where(t => t.StartsWith("GAGE_", StringComparison.OrdinalIgnoreCase) && !endGages.Contains(t)))
            Console.WriteLine($"[{basinId}] {yr}: {tok} has no flow record at a reach outlet: plotted with its calculated (routed) flow");
    }
    var res =UnifiedAccountingEngine.RunYear(yrBasin, dir, yr, recMode, 5, useLags, SlidingScaleConfig.BoiseDefault(useSlidingScale), rtsOverride, solverMode, rentalLeases, network: yrNet, instreamReportOut: yrIns, adjustments: wmTransactions?.Where(t => t.WaterYear == yr).ToList(), adjustmentAuditOut: wmAuditLog, carryForwardFromPreviousYear: isContinuous ? continuousCarryover : null, waterRightChanges: wrChanges, carryForwardRights: isContinuous ? continuousRights : null, endingRightsOut: isContinuous ? (continuousRights ??= new List<WaterRight>()) : null, storageChanges: stChanges, carryForwardAccounts: isContinuous ? continuousAccounts : null, endingAccountsOut: isContinuous ? (continuousAccounts ??= new List<SpaceholderAccount>()) : null, reachLossMode: reachLossMode, onDaySolved: entry => {
        if (!exportTs) return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        // per reservoir: measured contents (HST R records), daily change, natural-flow accrual of its tier, total of its tier's accounts
        foreach (var rv in yrBasin.Reservoirs.Where(r => r.StationId > 0))
        {
            double? cont = entry.ReservoirContentsAf is { } rc && rc.TryGetValue(rv.StationId, out double cv) ? cv : null;
            double chg = cont is double c1 && resPrevContents.TryGetValue(rv.StationId, out double p1) ? c1 - p1 : 0.0;
            if (cont is double c2) resPrevContents[rv.StationId] = c2;
            double acc = entry.ReservoirAccrualByTierAf?.GetValueOrDefault(rv.PriorityTier) ?? 0.0;
            var sfxs = yrBasin.AccountTiersOfReservoir(rv.StationId, rv.PriorityTier).Select(t => $"__T{t}").ToList();
            double tot = entry.Balances.Where(kv => sfxs.Any(x => kv.Key.EndsWith(x, StringComparison.Ordinal))).Sum(kv => kv.Value);
            resWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{rv.StationId},{rv.PriorityTier},{(cont ?? 0.0).ToString("F1", inv)},{chg.ToString("F1", inv)},{acc.ToString("F1", inv)},{tot.ToString("F1", inv)}");
            resRowCount++;
        }
        if (!watchOnly) {
            foreach (var (acct, bal) in entry.Balances) {
                storWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{entry.PhysStorageAf.ToString("F1", inv)},{entry.PassThroughAf.ToString("F1", inv)},{entry.FloodReleaseAf.ToString("F1", inv)},\"{acct.Replace("\"", "\"\"")}\",{bal.ToString("F1", inv)}");
                storRowCount++;
            }
        } else {
            storWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{entry.PhysStorageAf.ToString("F1", inv)},{entry.PassThroughAf.ToString("F1", inv)},{entry.FloodReleaseAf.ToString("F1", inv)},\"TOTAL\",0.0");
            storRowCount++;
            // watched reservoirs and diversions: also their storage accounts (the accounts held in a watched reservoir; a watched diversion's own accounts)
            if (watchSet is not null)
            {
                var sfx = yrBasin.Reservoirs.Where(r => watchSet.Contains($"RES_{r.StationId}") || watchSet.Contains(r.StationId.ToString()))
                    .SelectMany(r => yrBasin.AccountTiersOfReservoir(r.StationId, r.PriorityTier)).Select(t => $"__T{t}").ToHashSet();
                foreach (var (acct, bal) in entry.Balances)
                {
                    string owner = acct.Split("__")[0];
                    bool own = owner.StartsWith("USER_") && (watchSet.Contains(owner[5..]) || watchSet.Contains($"DIV_{owner[5..]}"));
                    if (!own && !sfx.Any(x => acct.EndsWith(x, StringComparison.Ordinal))) continue;
                    storWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{entry.PhysStorageAf.ToString("F1", inv)},{entry.PassThroughAf.ToString("F1", inv)},{entry.FloodReleaseAf.ToString("F1", inv)},\"{acct.Replace("\"", "\"\"")}\",{bal.ToString("F1", inv)}");
                    storRowCount++;
                }
            }
        }
        if (entry.StationDiversionsAf is not null)
            foreach (var (stn, divAf) in entry.StationDiversionsAf) {
                string nid = $"DIV_{stn}";
                if (watchOnly && (watchSet is null || (!watchSet.Contains(nid) && !watchSet.Contains(stn.ToString())))) continue;
                double nfAf = entry.StationNaturalFlowAf?.GetValueOrDefault(stn) ?? 0.0;
                double qDiv = entry.NodeFlowAf?.GetValueOrDefault(nid) ?? 0.0;
                stnWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{nid},{stn},{divAf.ToString("F1", inv)},{nfAf.ToString("F1", inv)},{Math.Max(0.0, divAf - nfAf).ToString("F1", inv)},{qDiv.ToString("F1", inv)}");
                stnRowCount++;
            }
        if (watchOnly && watchSet is not null)
            foreach (var tok in watchSet)
                if (tok.StartsWith("DIV_", StringComparison.OrdinalIgnoreCase) && int.TryParse(tok.AsSpan(4), out int wStn) && !(entry.StationDiversionsAf?.ContainsKey(wStn) ?? false)) {
                    stnWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},DIV_{wStn},{wStn},0.0,0.0,0.0,0.0");
                    stnRowCount++;
                }
        // calculated (routed) flow at nodes with no measured row: any watched node in live-plot mode; gage and reservoir nodes in the full export
        if (entry.NodeFlowAf is not null) {
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (entry.StationDiversionsAf is not null) foreach (var st0 in entry.StationDiversionsAf.Keys) written.Add($"DIV_{st0}");
            if (entry.ReachStreamflowAf is not null) foreach (var r0 in entry.ReachStreamflowAf.Keys) if (reachGageMap.GetValueOrDefault(r0) > 0) written.Add($"GAGE_{reachGageMap[r0]}");
            foreach (var (nid0, qAf) in entry.NodeFlowAf) {
                if (written.Contains(nid0)) continue;
                if (watchOnly ? (watchSet is null || !watchSet.Contains(nid0)) : !(nid0.StartsWith("GAGE_") || nid0.StartsWith("RES"))) continue;
                stnWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{nid0},,0.0,0.0,0.0,{qAf.ToString("F1", inv)}");
                stnRowCount++;
            }
        }
        if (entry.ReachStreamflowAf is not null)
            foreach (var (rIdx, qAf) in entry.ReachStreamflowAf) {
                int gage = reachGageMap.GetValueOrDefault(rIdx);
                if (gage <= 0) continue;
                string nid = $"GAGE_{gage}";
                if (watchOnly && (watchSet is null || (!watchSet.Contains(nid) && !watchSet.Contains(gage.ToString())))) continue;
                stnWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{nid},{gage},0.0,0.0,0.0,{qAf.ToString("F1", inv)}");
                stnRowCount++;
            }
        if (entry.EdgeNaturalFlowAf is not null)
            foreach (var (eid, nfRouted) in entry.EdgeNaturalFlowAf) {
                if (watchOnly && (watchSet is null || !watchSet.Contains(eid))) continue;
                double nfL = entry.EdgeNaturalFlowLossAf?.GetValueOrDefault(eid) ?? 0.0;
                double stL = entry.EdgeStoredFlowLossAf?.GetValueOrDefault(eid) ?? 0.0;
                double conv = entry.EdgeBranchRightConveyedAf?.GetValueOrDefault(eid) ?? 0.0;
                edgeWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{eid},{nfRouted.ToString("F1", inv)},{nfL.ToString("F1", inv)},{stL.ToString("F1", inv)},{conv.ToString("F1", inv)}");
                edgeRowCount++;
            }
        if (entry.MassBalance is { } mb)
            mbWriter.WriteLine($"{entry.Date:yyyy-MM-dd},{basinId},{mb.HeadwaterInflowAf.ToString("F1", inv)},{mb.NaturalGainAf.ToString("F1", inv)},{mb.ReturnFlowAf.ToString("F1", inv)},{mb.MeasuredDiversionAf.ToString("F1", inv)},{mb.AllocatedDiversionAf.ToString("F1", inv)},{mb.OutletPassThroughAf.ToString("F1", inv)},{mb.FloodReleaseAf.ToString("F1", inv)},{mb.ConveyanceLossAf.ToString("F1", inv)},{mb.DeltaStorageAf.ToString("F1", inv)},{mb.ObservedResidualAf.ToString("F1", inv)},{mb.AccountingResidualAf.ToString("F1", inv)},{mb.ReachGainNetAf.ToString("F1", inv)},{mb.PaperMinusPhysicalAf.ToString("F1", inv)},{yr}");
    }); if (res is not null && isContinuous) continuousCarryover = UnifiedAccountingEngine.ExtractCarryoverMap(res);
    if (res is null) continue; runSummaries.Add(res);
    if (yrIns.Count > 0) Console.WriteLine($"[{basinId}] {yr}: instream flows -> {InstreamFlowReport.WriteCsv(Path.Combine("basins", "reports", $"{basinId}_{yr}_instream.csv"), yrIns)}");
    if (!string.IsNullOrWhiteSpace(connStr)) SqlRepository.SaveRun(connStr, res, ReconciliationMode.NestedDownstream);
    if (exportTs)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var entry in res.Ledger)
        {



 
        }
    }
    double yrNfDiv = res.Ledger.Sum(e => e.StationNaturalFlowAf?.Values.Sum() ?? 0.0); Console.WriteLine($"  {yr} | Days: {res.DaysSimulated,3} | NF_Div: {yrNfDiv,9:N1} AF | ResNF: {res.TotalResNfAccrualAf,9:N1} AF | PassThru: {res.TotalPassThroughAf,9:N1} AF | EndStor: {res.EndingPhysStorageAf,9:N1} AF");
}
if (exportRep && runSummaries.Count > 0) { string repPath = Path.Combine("basins", "reports", $"{basinId}_watermaster_report.md"); WatermasterReportWriter.WriteMarkdownReport(basin, runSummaries, repPath, activeNetwork is not null, dir); Console.WriteLine($"Exported Watermaster Markdown report -> {repPath}"); }
if (!string.IsNullOrWhiteSpace(storeRptPath) && runSummaries.Count > 0) { LegacyStoreReportWriter.WriteStoreReport(basin, runSummaries, storeRptPath); Console.WriteLine($"Exported legacy STORE.RPT -> {storeRptPath}"); }
if (!string.IsNullOrWhiteSpace(wraRptPath) && runSummaries.Count > 0) { LegacyWraReportWriter.WriteWraReport(basin, runSummaries, wraRptPath, wraIntervalDays); Console.WriteLine($"Exported legacy WRA.RPT -> {wraRptPath}"); }
if (!string.IsNullOrWhiteSpace(wraRptPath) && runSummaries.Count > 0) { LegacyWraReportWriter.WriteWraReport(basin, runSummaries, wraRptPath, wraIntervalDays); Console.WriteLine($"Exported legacy WRA.RPT -> {wraRptPath}"); }
if (exportRep && runSummaries.Count > 0) { string repPath = Path.Combine("basins", "reports", $"{basinId}_watermaster_report.md"); WatermasterReportWriter.WriteMarkdownReport(basin, runSummaries, repPath, activeNetwork is not null, dir); Console.WriteLine($"Exported Watermaster Markdown report -> {repPath}"); }
if (!string.IsNullOrWhiteSpace(storeRptPath) && runSummaries.Count > 0) { LegacyStoreReportWriter.WriteStoreReport(basin, runSummaries, storeRptPath); Console.WriteLine($"Exported legacy STORE.RPT -> {storeRptPath}"); }
if (!string.IsNullOrWhiteSpace(wraRptPath) && runSummaries.Count > 0) { LegacyWraReportWriter.WriteWraReport(basin, runSummaries, wraRptPath, wraIntervalDays); Console.WriteLine($"Exported legacy WRA.RPT -> {wraRptPath}"); }
{
    Directory.CreateDirectory(Path.Combine("basins", "gis_export"));
    storWriter.Flush();
    stnWriter.Flush();
    edgeWriter.Flush(); mbWriter.Flush();
    Console.WriteLine($"Exported {storRowCount:N0} storage rows -> {storOut}");
    Console.WriteLine($"Exported {stnRowCount:N0} station/gage flow rows -> {stnOut}");
    Console.WriteLine($"Exported {edgeRowCount:N0} edge natural-flow rows -> {edgeOut}");
    resWriter.Flush(); Console.WriteLine($"Exported {resRowCount:N0} reservoir rows -> {resOut}");
}

static string FormatStn(string bJsonPath, string stnToken)
{
    if (!File.Exists(bJsonPath)) return stnToken;
    var cfg = BasinConfiguration.LoadFromFile(bJsonPath);
    return int.TryParse(stnToken.Replace("STN_", ""), out int id) ? cfg.GetStationDisplayName(id) : stnToken;
}

static string FormatStationsInText(string bJsonPath, string text)
{
    if (!File.Exists(bJsonPath)) return text;
    var cfg = BasinConfiguration.LoadFromFile(bJsonPath);
    foreach (var kv in cfg.StationNames)
        text = text.Replace($"STN_{kv.Key}", $"{kv.Value} ({kv.Key})");
    return text;
}
















if (wmAuditLog.Count > 0) { string aCsv = Path.Combine("basins", "reports", $"{basinId}_adjustment_audit.csv"); WatermasterLedgerEngine.ExportAuditCsv(aCsv, wmAuditLog); Console.WriteLine($"Exported {wmAuditLog.Count} Watermaster audit entries -> {aCsv}"); }

// minimal CSV field splitter (quoted fields with embedded commas)
static List<string> ParseCsvLine(string line)
{
    var fields = new List<string>(); var cur = new System.Text.StringBuilder(); bool q = false;
    for (int i = 0; i < line.Length; i++)
    {
        char c = line[i];
        if (q) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; } else q = false; } else cur.Append(c); }
        else if (c == '"') q = true;
        else if (c == ',') { fields.Add(cur.ToString()); cur.Clear(); }
        else cur.Append(c);
    }
    fields.Add(cur.ToString());
    return fields;
}
