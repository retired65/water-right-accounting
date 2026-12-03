namespace Idwr.WaterAccounting.Core;

public record NaturalFlowAllocationResult(Dictionary<int, double> AllocatedByStationAf, double ReservoirNaturalFlowAccrualAf, double PassThroughAtOutletAf, Dictionary<string, double>? BranchNaturalFlowRoutedAf = null, Dictionary<int, double>? InstreamFlowSatisfiedAf = null);

public static class WaterRightAllocator
{
    public static NaturalFlowAllocationResult AllocateDailyNaturalFlow(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> reachGains, int maxReach, RiverNetwork? network = null, DateOnly? currentDate = null, Dictionary<string, double>? cumulativeRightVolumeAf = null, BasinConfiguration? basin = null)
    {
        if (network is not null && network.Nodes.Count > 0)
            return AllocateAlongDirectedNetwork(rights, obsList, reachGains, network, currentDate, cumulativeRightVolumeAf, basin);

        double cumNat = 0.0;
        var remNat = new Dictionary<int, double>();
        for (int r = 1; r <= maxReach; r++) { cumNat += reachGains.GetValueOrDefault(r); remNat[r] = cumNat; }
        var nfAllocByStn = new Dictionary<int, double>();
        var instreamByStn = new Dictionary<int, double>();
        double reservoirAccrualAf = 0.0;

        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            foreach (var wr in grp)
            {
                if (!wr.IsActiveOnDate(currentDate)) continue;
                double remCap = GetRemainingSeasonalCapAf(wr, cumulativeRightVolumeAf);
                if (remCap <= 0.0) continue;
                int rStart = Math.Clamp(wr.ReachIndex, 1, maxReach);
                double avail = Enumerable.Range(rStart, maxReach - rStart + 1).Min(r => remNat.GetValueOrDefault(r));
                double maxRightAf = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, remCap);

                if (wr.IsStorageRight)
                {
                    double take = Math.Min(maxRightAf, avail);
                    if (take > 0) { reservoirAccrualAf += take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf); for (int r = rStart; r <= maxReach; r++) remNat[r] -= take; }
                }
                else if (wr.IsInstreamFlowRight)
                {
                    int stn = ParseStationFromOwner(wr.OwnerName);
                    double sat = Math.Min(maxRightAf, avail);
                    if (sat > 0 && stn > 0) { instreamByStn[stn] = instreamByStn.GetValueOrDefault(stn) + sat; RecordSeasonalUsage(wr, sat, cumulativeRightVolumeAf); }
                }
                else if (wr.OwnerName.StartsWith("STN_"))
                {
                    int primaryStn = ParseStationFromOwner(wr.OwnerName);
                    double remRightAf = Math.Min(maxRightAf, avail);
                    foreach (int stn in basin?.GetCombinedGroupStations(primaryStn) ?? new[] { primaryStn })
                    {
                        if (remRightAf <= 0.0) break;
                        double req = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{stn}").Sum(kv => kv.Value);
                        int stnReach = Math.Clamp(basin?.StationToReach.GetValueOrDefault(stn, rStart) ?? rStart, 1, maxReach);
                        double stnAvail = Enumerable.Range(stnReach, maxReach - stnReach + 1).Min(r => remNat.GetValueOrDefault(r));
                        double take = Math.Min(Math.Min(remRightAf, Math.Max(0.0, req - nfAllocByStn.GetValueOrDefault(stn))), stnAvail);
                        if (take > 0) { nfAllocByStn[stn] = nfAllocByStn.GetValueOrDefault(stn) + take; remRightAf -= take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf); for (int r = stnReach; r <= maxReach; r++) remNat[r] -= take; }
                    }
                }
            }
        }
        return new NaturalFlowAllocationResult(nfAllocByStn, reservoirAccrualAf, remNat.GetValueOrDefault(maxReach), null, instreamByStn);
    }
    private static NaturalFlowAllocationResult AllocateAlongDirectedNetwork(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> reachGains, RiverNetwork network, DateOnly? currentDate, Dictionary<string, double>? cumulativeRightVolumeAf, BasinConfiguration? basin)
    {
        var topo = network.GetTopologicalOrder();
        bool IsSinkOrCanalLabel(RiverNode n) =>
            n.Name.Contains("Sink", StringComparison.OrdinalIgnoreCase) ||
            n.Name.StartsWith("Diversion", StringComparison.OrdinalIgnoreCase);
        bool IsMainstemGage(RiverNode n) => n is StreamGageNode && !IsSinkOrCanalLabel(n);

        // Map GageId -> NodeId so reach gains inject at the true UpstreamGageStn node even when GIS ReachIndex is 1
        var gageNodeByStn = new Dictionary<int, string>();
        foreach (var n in topo)
        {
            int gid = n switch { HeadwaterInflowNode hw => hw.GageId, StreamGageNode sg when IsMainstemGage(sg) => sg.GageId, _ => 0 };
            if (gid > 0 && !gageNodeByStn.ContainsKey(gid)) gageNodeByStn[gid] = n.NodeId;
        }
        var reachDefByIdx = basin?.Reaches.ToDictionary(r => r.ReachIndex) ?? new Dictionary<int, ReachDefinition>();

        var nodesByReach = topo.GroupBy(n => n.ReachIndex).ToDictionary(g => g.Key, g => g.ToList());
        var localGain = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (reachIdx, gainAf) in reachGains)
        {
            string? injectNodeId = null;
            if (reachDefByIdx.TryGetValue(reachIdx, out var rDef))
            {
                if (gageNodeByStn.TryGetValue(rDef.UpstreamGageStn, out var upId)) injectNodeId = upId;
                else if (gageNodeByStn.TryGetValue(rDef.DownstreamGageStn, out var dnId)) injectNodeId = dnId;
            }
            if (injectNodeId is null && nodesByReach.TryGetValue(reachIdx, out var rNodes) && rNodes.Count > 0)
                injectNodeId = rNodes.FirstOrDefault(n => !IsSinkOrCanalLabel(n))?.NodeId ?? rNodes[0].NodeId;
            if (injectNodeId is not null)
                localGain[injectNodeId] = localGain.GetValueOrDefault(injectNodeId) + gainAf;
        }

        var canReachGage = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var revQ = new Queue<RiverNode>(topo.Where(IsMainstemGage));
        foreach (var g in topo.Where(IsMainstemGage)) canReachGage.Add(g.NodeId);
        while (revQ.Count > 0)
        {
            var cur = revQ.Dequeue();
            foreach (var e in cur.IncomingEdges)
                if (canReachGage.Add(e.FromNode.NodeId)) revQ.Enqueue(e.FromNode);
        }
        bool IsTerminalSpur(RiverNode n) => (n is DiversionNode || IsSinkOrCanalLabel(n)) && !canReachGage.Contains(n.NodeId);

        // Designate ONE primary mainstem outgoing edge at every bifurcation
        var primaryOutEdge = new Dictionary<string, RiverEdge>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo)
        {
            var mainOut = node.OutgoingEdges
                .Where(e => !IsTerminalSpur(e.ToNode))
                .OrderBy(e => e.IsReturnFlowPath ? 1 : 0)
                .ThenBy(e => e.ToNode.Name.StartsWith("BranchDiversion", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(e => e.EdgeId, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (mainOut is not null) primaryOutEdge[node.NodeId] = mainOut;
        }

        // Propagate river flow ONLY along primaryOutEdge chains; any DiversionNode off the primary spine
        // (whether dead-end or reconnecting spillback like Great Western / Eagle Rock / Idaho Canal) is demand-driven
        var onPrimarySpine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo)
        {
            if (node is HeadwaterInflowNode || localGain.ContainsKey(node.NodeId)) onPrimarySpine.Add(node.NodeId);
            if (onPrimarySpine.Contains(node.NodeId) && primaryOutEdge.TryGetValue(node.NodeId, out var pe))
                onPrimarySpine.Add(pe.ToNode.NodeId);
        }
        bool IsCanalNode(RiverNode n) => IsTerminalSpur(n) || (n is DiversionNode && !onPrimarySpine.Contains(n.NodeId));

        var remNat = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo)
        {
            if (IsCanalNode(node)) { remNat[node.NodeId] = 0.0; continue; }
            double riverIn = node.IncomingEdges
                .Where(e => !IsCanalNode(e.FromNode) && primaryOutEdge.TryGetValue(e.FromNode.NodeId, out var pe) && ReferenceEquals(pe, e))
                .Sum(e => remNat.GetValueOrDefault(e.FromNode.NodeId) * e.ConveyanceEfficiency);
            remNat[node.NodeId] = riverIn + localGain.GetValueOrDefault(node.NodeId);
        }

        var divNodeByStn = topo.OfType<DiversionNode>().GroupBy(d => d.StationId).ToDictionary(g => g.Key, g => g.First());
        var stnNodeMap = divNodeByStn.ToDictionary(kv => kv.Key, kv => kv.Value.NodeId);
        var measuredByStn = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("STN_") && int.TryParse(kv.Key.AsSpan(4), out _)).GroupBy(kv => int.Parse(kv.Key.AsSpan(4))).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        var reachStartMap = nodesByReach.ToDictionary(kv => kv.Key, kv => kv.Value.FirstOrDefault(n => !IsCanalNode(n))?.NodeId ?? kv.Value[0].NodeId);
        var downCache = new Dictionary<string, List<RiverNode>>(StringComparer.OrdinalIgnoreCase);
        var upCache = new Dictionary<string, List<RiverEdge>>(StringComparer.OrdinalIgnoreCase);

        List<RiverNode> GetDown(string id)
        {
            if (downCache.TryGetValue(id, out var cached)) return cached;
            var path = new List<RiverNode>(); var vis = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var cur = network.GetNode(id);
            while (cur is not null && vis.Add(cur.NodeId))
            {
                path.Add(cur);
                if (cur is StreamGageNode { IsOutlet: true }) break;
                cur = primaryOutEdge.TryGetValue(cur.NodeId, out var pEdge)
                    ? pEdge.ToNode
                    : cur.OutgoingEdges.OrderBy(e => e.IsReturnFlowPath ? 2 : (IsCanalNode(e.ToNode) ? 1 : 0)).FirstOrDefault()?.ToNode;
            }
            return downCache[id] = path;
        }
        List<RiverEdge> GetBranchUpEdges(string id)
        {
            if (upCache.TryGetValue(id, out var list)) return list;
            list = new(); var vis = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var q = new Queue<RiverNode>();
            if (network.GetNode(id) is RiverNode st && IsCanalNode(st)) q.Enqueue(st);
            while (q.Count > 0) foreach (var e in q.Dequeue().IncomingEdges) { list.Add(e); if (IsCanalNode(e.FromNode) && vis.Add(e.FromNode.NodeId)) q.Enqueue(e.FromNode); }
            return upCache[id] = list;
        }
        string ResolveSourceRiverNode(string id) => (network.GetNode(id) is RiverNode n && IsCanalNode(n)) ? (GetBranchUpEdges(id).FirstOrDefault(e => !IsCanalNode(e.FromNode))?.FromNode.NodeId ?? id) : id;
        double GetPathAvail(string id)
        {
            var d = GetDown(ResolveSourceRiverNode(id)).Where(n => !IsCanalNode(n)).ToList();
            if (d.Count == 0) return 0.0;
            double eff = GetBranchUpEdges(id).Aggregate(1.0, (acc, e) => acc * Math.Max(0.01, e.ConveyanceEfficiency));
            return d.Min(n => remNat.GetValueOrDefault(n.NodeId)) * eff;
        }
        void DebitPath(string id, double take, Dictionary<string, double> br)
        {
            foreach (var e in GetBranchUpEdges(id)) br[e.EdgeId] += take;
            var deb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in GetDown(ResolveSourceRiverNode(id))) if (!IsCanalNode(n) && deb.Add(n.NodeId)) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
        }
        var nfAllocByStn = new Dictionary<int, double>();
        var instreamByStn = new Dictionary<int, double>();
        var branchRouted = network.Edges.Select(e => e.EdgeId).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, _ => 0.0, StringComparer.OrdinalIgnoreCase);
        double resAccrual = 0.0;

        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            foreach (var wr in grp)
            {
                if (!wr.IsActiveOnDate(currentDate)) continue;
                double remCap = GetRemainingSeasonalCapAf(wr, cumulativeRightVolumeAf);
                if (remCap <= 0.0) continue;
                int primaryStn = ParseStationFromOwner(wr.OwnerName);
                double remRightAf = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, remCap);

                if (wr.IsStorageRight)
                {
                    var resDef = basin?.Reservoirs.FirstOrDefault(r => r.PriorityTier == wr.RightTypeCode)
                              ?? basin?.Reservoirs.FirstOrDefault();
                    int storReach = reachStartMap.ContainsKey(wr.ReachIndex)
                        ? wr.ReachIndex
                        : (resDef?.ReachIndex ?? wr.ReachIndex);
                    string targetId = reachStartMap.GetValueOrDefault(storReach)
                                   ?? topo.OfType<ReservoirNode>().FirstOrDefault(r => r.ReservoirTier == wr.RightTypeCode)?.NodeId
                                   ?? topo[0].NodeId;
                    var downPath = GetDown(targetId);
                    double downAvail = downPath.Count > 0 ? downPath.Min(n => remNat.GetValueOrDefault(n.NodeId)) : 0.0;
                    double take = Math.Min(remRightAf, downAvail);
                    if (take > 0)
                    {
                        resAccrual += take;
                        RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf);
                        foreach (var n in downPath) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
                    }
                }
                else if (wr.IsInstreamFlowRight)
                {
                    string targetId = (primaryStn > 0 && stnNodeMap.TryGetValue(primaryStn, out var nId)) ? nId : (reachStartMap.GetValueOrDefault(wr.ReachIndex) ?? topo[0].NodeId);
                    double sat = Math.Min(remRightAf, GetPathAvail(targetId));
                    if (sat > 0 && primaryStn > 0) { instreamByStn[primaryStn] = instreamByStn.GetValueOrDefault(primaryStn) + sat; RecordSeasonalUsage(wr, sat, cumulativeRightVolumeAf); }
                }
                else if (primaryStn > 0)
                {
                    foreach (int stn in basin?.GetCombinedGroupStations(primaryStn) ?? new[] { primaryStn })
                    {
                        if (remRightAf <= 0.0) break;
                        string targetId = stnNodeMap.TryGetValue(stn, out var mappedId) ? mappedId : (reachStartMap.GetValueOrDefault(wr.ReachIndex) ?? topo[0].NodeId);
                        double avail = GetPathAvail(targetId);
                        if (avail <= 0.0) continue;
                        double req = measuredByStn.GetValueOrDefault(stn, 0.0);
                        if (req <= 0.0 && divNodeByStn.TryGetValue(stn, out var dNode))
                            req = dNode.UnmeasuredMode switch { UnmeasuredDemandMode.FullDecreedRate => nfAllocByStn.GetValueOrDefault(stn) + remRightAf, UnmeasuredDemandMode.ProportionalToIndexStation when dNode.IndexStationId is int idxStn => measuredByStn.GetValueOrDefault(idxStn, 0.0) * dNode.IndexMultiplier, _ => 0.0 };
                        double take = Math.Min(Math.Min(remRightAf, Math.Max(0.0, req - nfAllocByStn.GetValueOrDefault(stn))), avail);
                        if (take > 0) { nfAllocByStn[stn] = nfAllocByStn.GetValueOrDefault(stn) + take; remRightAf -= take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf); DebitPath(targetId, take, branchRouted); }
                    }
                }
            }
        }
        var outletNodes = topo.Where(n => n is StreamGageNode { IsOutlet: true }).ToList();
        if (outletNodes.Count == 0)
        {
            var lastGage = topo.OfType<StreamGageNode>().OrderByDescending(g => g.ReachIndex).FirstOrDefault();
            if (lastGage is not null) outletNodes.Add(lastGage);
            else if (topo.Count > 0) outletNodes.Add(topo[^1]);
        }
        return new NaturalFlowAllocationResult(nfAllocByStn, resAccrual, outletNodes.Sum(n => remNat.GetValueOrDefault(n.NodeId)), branchRouted, instreamByStn);
    }

    private static int ParseStationFromOwner(string ownerName) => (ownerName.StartsWith("STN_") && int.TryParse(ownerName.AsSpan(4), out int stn)) ? stn : 0;
    private static double GetRemainingSeasonalCapAf(WaterRight wr, Dictionary<string, double>? cum) => double.IsPositiveInfinity(wr.SeasonalVolumeLimitAf) ? double.PositiveInfinity : Math.Max(0.0, wr.SeasonalVolumeLimitAf - (cum?.GetValueOrDefault(wr.RightId, 0.0) ?? 0.0));
    private static void RecordSeasonalUsage(WaterRight wr, double takeAf, Dictionary<string, double>? cum) { if (cum is not null && !double.IsPositiveInfinity(wr.SeasonalVolumeLimitAf)) cum[wr.RightId] = cum.GetValueOrDefault(wr.RightId) + takeAf; }

    public static NaturalFlowAllocationResult AllocateIterative(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> baseReachGains, ReturnFlowCalculator? returnCalc, int maxReach, double toleranceAf = 0.05, int maxIterations = 25, RiverNetwork? network = null, DateOnly? currentDate = null, Dictionary<string, double>? cumulativeRightVolumeAf = null, BasinConfiguration? basin = null)
    {
        var rList = rights.ToList(); var oArr = obsList.ToList();
        var baseSnap = cumulativeRightVolumeAf is not null ? new Dictionary<string, double>(cumulativeRightVolumeAf) : null;
        var iterCum = baseSnap is not null ? new Dictionary<string, double>(baseSnap) : null;
        var latest = AllocateDailyNaturalFlow(rList, oArr, new Dictionary<int, double>(baseReachGains), maxReach, network, currentDate, iterCum, basin);
        if (returnCalc is null) { if (cumulativeRightVolumeAf is not null && iterCum is not null) foreach (var (k, v) in iterCum) cumulativeRightVolumeAf[k] = v; return latest; }
        for (int iter = 1; iter < maxIterations; iter++)
        {
            iterCum = baseSnap is not null ? new Dictionary<string, double>(baseSnap) : null;
            var updRet = returnCalc.ComputeDailyReturnFlows(oArr);
            var nextGains = new Dictionary<int, double>(baseReachGains);
            foreach (var o in oArr) nextGains[o.ReachIndex] = Math.Max(0.0, baseReachGains.GetValueOrDefault(o.ReachIndex) + updRet.GetValueOrDefault(o.ReachIndex, o.ReturnFlowsAf) - o.ReturnFlowsAf);
            var next = AllocateDailyNaturalFlow(rList, oArr, nextGains, maxReach, network, currentDate, iterCum, basin);
            if (next.AllocatedByStationAf.Keys.Union(latest.AllocatedByStationAf.Keys).Select(k => Math.Abs(next.AllocatedByStationAf.GetValueOrDefault(k) - latest.AllocatedByStationAf.GetValueOrDefault(k))).DefaultIfEmpty(0.0).Max() <= toleranceAf) { latest = next; break; }
            latest = next;
        }
        if (cumulativeRightVolumeAf is not null && iterCum is not null) foreach (var (k, v) in iterCum) cumulativeRightVolumeAf[k] = v;
        return latest;
    }
}

















