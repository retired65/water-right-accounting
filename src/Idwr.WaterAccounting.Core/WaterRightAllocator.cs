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
        var nodesByReach = topo.GroupBy(n => n.ReachIndex).ToDictionary(g => g.Key, g => g.ToList());
        var localGain = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (reachIdx, gainAf) in reachGains)
            if (nodesByReach.TryGetValue(reachIdx, out var rNodes) && rNodes.Count > 0) localGain[rNodes[0].NodeId] = localGain.GetValueOrDefault(rNodes[0].NodeId) + gainAf;

        var remNat = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo) remNat[node.NodeId] = node.IncomingEdges.Sum(e => remNat.GetValueOrDefault(e.FromNode.NodeId) * e.ConveyanceEfficiency) + localGain.GetValueOrDefault(node.NodeId);

        var divNodeByStn = topo.OfType<DiversionNode>().GroupBy(d => d.StationId).ToDictionary(g => g.Key, g => g.First());
        var stnNodeMap = divNodeByStn.ToDictionary(kv => kv.Key, kv => kv.Value.NodeId);
        var measuredByStn = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("STN_") && int.TryParse(kv.Key.AsSpan(4), out _)).GroupBy(kv => int.Parse(kv.Key.AsSpan(4))).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        var reachStartMap = nodesByReach.ToDictionary(kv => kv.Key, kv => kv.Value[0].NodeId);
        var downCache = new Dictionary<string, List<RiverNode>>(StringComparer.OrdinalIgnoreCase);
        var upCache = new Dictionary<string, List<RiverEdge>>(StringComparer.OrdinalIgnoreCase);

        List<RiverNode> GetDown(string id) => downCache.TryGetValue(id, out var p) ? p : (downCache[id] = network.GetDownstreamPathToOutlet(id));
        List<RiverEdge> GetUp(string id)
        {
            if (upCache.TryGetValue(id, out var list)) return list;
            list = new(); var vis = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var q = new Queue<RiverNode>();
            if (network.GetNode(id) is RiverNode st) q.Enqueue(st);
            while (q.Count > 0) foreach (var e in q.Dequeue().IncomingEdges) { list.Add(e); if (vis.Add(e.FromNode.NodeId)) q.Enqueue(e.FromNode); }
            return upCache[id] = list;
        }
        double GetPathAvail(string id) { var d = GetDown(id); if (d.Count == 0) return 0.0; var u = GetUp(id); double ad = d.Min(n => remNat.GetValueOrDefault(n.NodeId)); return u.Count > 0 ? Math.Min(ad, u.Min(e => remNat.GetValueOrDefault(e.FromNode.NodeId))) : ad; }
        void DebitPath(string id, double take, Dictionary<string, double> br)
        {
            var deb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in GetDown(id)) if (deb.Add(n.NodeId)) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
            foreach (var e in GetUp(id)) { br[e.EdgeId] += take; if (deb.Add(e.FromNode.NodeId)) remNat[e.FromNode.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(e.FromNode.NodeId) - take); if (e.FromNode.OutgoingEdges.Count > 1) foreach (var sib in GetDown(e.FromNode.NodeId)) if (deb.Add(sib.NodeId)) remNat[sib.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(sib.NodeId) - take); }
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
                    int storReach = resDef?.ReachIndex ?? wr.ReachIndex;
                    if (!reachStartMap.ContainsKey(storReach) || reachGains.GetValueOrDefault(storReach) <= 0.0)
                    {
                        int firstGainReach = reachGains.Where(kv => kv.Value > 0.0 && reachStartMap.ContainsKey(kv.Key)).Select(kv => kv.Key).DefaultIfEmpty(storReach).Min();
                        if (firstGainReach > 0) storReach = firstGainReach;
                    }
                    string targetId = reachStartMap.GetValueOrDefault(storReach)
                                   ?? topo.OfType<ReservoirNode>().FirstOrDefault(r => r.ReservoirTier == wr.RightTypeCode)?.NodeId
                                   ?? topo[0].NodeId;
                    double take = Math.Min(remRightAf, GetPathAvail(targetId));
                    if (take > 0) { resAccrual += take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf); DebitPath(targetId, take, branchRouted); }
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
        if (outletNodes.Count == 0) outletNodes = topo.OfType<StreamGageNode>().Where(n => n.OutgoingEdges.Count == 0).Cast<RiverNode>().ToList();
        if (outletNodes.Count == 0) outletNodes = topo.Where(n => n.OutgoingEdges.Count == 0 && n is not DiversionNode).ToList();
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





