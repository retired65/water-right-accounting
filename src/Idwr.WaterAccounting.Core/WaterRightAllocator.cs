namespace Idwr.WaterAccounting.Core;

public record NaturalFlowAllocationResult(
    Dictionary<int, double> AllocatedByStationAf,
    double ReservoirNaturalFlowAccrualAf,
    double PassThroughAtOutletAf,
    Dictionary<string, double>? BranchNaturalFlowRoutedAf = null
);

public static class WaterRightAllocator
{
    public static NaturalFlowAllocationResult AllocateDailyNaturalFlow(
        IEnumerable<WaterRight> rights,
        IEnumerable<DailyReachObservation> obsList,
        Dictionary<int, double> reachGains,
        int maxReach,
        RiverNetwork? network = null)
    {
        if (network is not null && network.Nodes.Count > 0)
            return AllocateAlongDirectedNetwork(rights, obsList, reachGains, network);

        double cumNat = 0.0;
        var remNat = new Dictionary<int, double>();
        for (int r = 1; r <= maxReach; r++) { cumNat += reachGains.GetValueOrDefault(r); remNat[r] = cumNat; }

        var nfAllocByStn = new Dictionary<int, double>();
        double reservoirAccrualAf = 0.0;

        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            foreach (var wr in grp)
            {
                int rStart = Math.Clamp(wr.ReachIndex, 1, maxReach);
                double avail = Enumerable.Range(rStart, maxReach - rStart + 1).Min(r => remNat.GetValueOrDefault(r));
                if (wr.IsStorageRight)
                {
                    double take = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, avail);
                    if (take > 0) { reservoirAccrualAf += take; for (int r = rStart; r <= maxReach; r++) remNat[r] -= take; }
                }
                else if (wr.OwnerName.StartsWith("STN_"))
                {
                    int stn = int.Parse(wr.OwnerName.Substring(4));
                    double req = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{stn}").Sum(kv => kv.Value);
                    double take = Math.Min(Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, Math.Max(0.0, req - nfAllocByStn.GetValueOrDefault(stn))), avail);
                    if (take > 0) { nfAllocByStn[stn] = nfAllocByStn.GetValueOrDefault(stn) + take; for (int r = rStart; r <= maxReach; r++) remNat[r] -= take; }
                }
            }
        }
        return new NaturalFlowAllocationResult(nfAllocByStn, reservoirAccrualAf, remNat.GetValueOrDefault(maxReach));
    }
    private static NaturalFlowAllocationResult AllocateAlongDirectedNetwork(
        IEnumerable<WaterRight> rights,
        IEnumerable<DailyReachObservation> obsList,
        Dictionary<int, double> reachGains,
        RiverNetwork network)
    {
        var topo = network.GetTopologicalOrder();
        var nodesByReach = topo.GroupBy(n => n.ReachIndex).ToDictionary(g => g.Key, g => g.ToList());
        var localGain = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (reachIdx, gainAf) in reachGains)
            if (nodesByReach.TryGetValue(reachIdx, out var rNodes) && rNodes.Count > 0)
                localGain[rNodes[0].NodeId] = localGain.GetValueOrDefault(rNodes[0].NodeId) + gainAf;

        var remNat = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo)
            remNat[node.NodeId] = node.IncomingEdges.Sum(e => remNat.GetValueOrDefault(e.FromNode.NodeId) * e.ConveyanceEfficiency) + localGain.GetValueOrDefault(node.NodeId);

        var divNodeByStn = topo.OfType<DiversionNode>().GroupBy(d => d.StationId).ToDictionary(g => g.Key, g => g.First());
        var stnNodeMap = divNodeByStn.ToDictionary(kv => kv.Key, kv => kv.Value.NodeId);
        var measuredByStn = obsList.SelectMany(o => o.MeasuredDiversionsAf)
            .Where(kv => kv.Key.StartsWith("STN_") && int.TryParse(kv.Key.AsSpan(4), out _))
            .GroupBy(kv => int.Parse(kv.Key.AsSpan(4)))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        var reachStartMap = nodesByReach.ToDictionary(kv => kv.Key, kv => kv.Value[0].NodeId);
        var downCache = new Dictionary<string, List<RiverNode>>(StringComparer.OrdinalIgnoreCase);
        var upCache = new Dictionary<string, List<RiverEdge>>(StringComparer.OrdinalIgnoreCase);

        List<RiverNode> GetDown(string id) => downCache.TryGetValue(id, out var p) ? p : (downCache[id] = network.GetDownstreamPathToOutlet(id));
        List<RiverEdge> GetUp(string id)
        {
            if (upCache.TryGetValue(id, out var list)) return list;
            list = new(); var vis = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var q = new Queue<RiverNode>();
            if (network.GetNode(id) is RiverNode st) q.Enqueue(st);
            while (q.Count > 0)
                foreach (var e in q.Dequeue().IncomingEdges) { list.Add(e); if (vis.Add(e.FromNode.NodeId)) q.Enqueue(e.FromNode); }
            return upCache[id] = list;
        }

        var nfAllocByStn = new Dictionary<int, double>();
        var branchRouted = network.Edges.ToDictionary(e => e.EdgeId, _ => 0.0, StringComparer.OrdinalIgnoreCase);
        double resAccrual = 0.0;

        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            foreach (var wr in grp)
            {
                int stn = 0; string? targetId = null;
                if (!wr.IsStorageRight && wr.OwnerName.StartsWith("STN_") && int.TryParse(wr.OwnerName.AsSpan(4), out stn))
                    stnNodeMap.TryGetValue(stn, out targetId);
                targetId ??= reachStartMap.GetValueOrDefault(wr.ReachIndex) ?? topo[0].NodeId;

                var downPath = GetDown(targetId);
                if (downPath.Count == 0) continue;
                var upEdges = GetUp(targetId);

                double availDown = downPath.Min(n => remNat.GetValueOrDefault(n.NodeId));
                double avail = upEdges.Count > 0 ? Math.Min(availDown, upEdges.Min(e => remNat.GetValueOrDefault(e.FromNode.NodeId))) : availDown;
                if (avail <= 0.0) continue;

                double take = 0.0;
                if (wr.IsStorageRight) { take = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, avail); resAccrual += take; }
                else if (stn > 0)
                {
                    double rightCapAf = wr.MaxRateCfs * LegacyFortranParser.CfsToAf;
                    double req = measuredByStn.GetValueOrDefault(stn, 0.0);
                    if (req <= 0.0 && divNodeByStn.TryGetValue(stn, out var dNode))
                    {
                        req = dNode.UnmeasuredMode switch
                        {
                            UnmeasuredDemandMode.FullDecreedRate => nfAllocByStn.GetValueOrDefault(stn) + rightCapAf,
                            UnmeasuredDemandMode.ProportionalToIndexStation when dNode.IndexStationId is int idxStn =>
                                measuredByStn.GetValueOrDefault(idxStn, 0.0) * dNode.IndexMultiplier,
                            _ => 0.0
                        };
                    }
                    take = Math.Min(Math.Min(rightCapAf, Math.Max(0.0, req - nfAllocByStn.GetValueOrDefault(stn))), avail);
                    if (take > 0) nfAllocByStn[stn] = nfAllocByStn.GetValueOrDefault(stn) + take;
                }

                if (take > 0)
                {
                    var debited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var n in downPath) if (debited.Add(n.NodeId)) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
                    foreach (var e in upEdges) { branchRouted[e.EdgeId] += take; if (debited.Add(e.FromNode.NodeId)) remNat[e.FromNode.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(e.FromNode.NodeId) - take); if (e.FromNode.OutgoingEdges.Count > 1) foreach (var sib in GetDown(e.FromNode.NodeId)) if (debited.Add(sib.NodeId)) remNat[sib.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(sib.NodeId) - take); }
                }
            }
        }
        var outletNodes = topo.Where(n => n is StreamGageNode { IsOutlet: true }).ToList(); if (outletNodes.Count == 0) outletNodes = topo.Where(n => n.OutgoingEdges.Count == 0 && n is not DiversionNode).ToList(); double outletPass = outletNodes.Sum(n => remNat.GetValueOrDefault(n.NodeId));
        return new NaturalFlowAllocationResult(nfAllocByStn, resAccrual, outletPass, branchRouted);
    }

    public static NaturalFlowAllocationResult AllocateIterative(
        IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> baseReachGains,
        ReturnFlowCalculator? returnCalc, int maxReach, double toleranceAf = 0.05, int maxIterations = 25, RiverNetwork? network = null)
    {
        var rList = rights.ToList(); var oArr = obsList.ToList();
        var latest = AllocateDailyNaturalFlow(rList, oArr, new Dictionary<int, double>(baseReachGains), maxReach, network);
        if (returnCalc is null) return latest;
        for (int iter = 1; iter < maxIterations; iter++)
        {
            var updRet = returnCalc.ComputeDailyReturnFlows(oArr);
            var nextGains = new Dictionary<int, double>(baseReachGains);
            foreach (var o in oArr)
                nextGains[o.ReachIndex] = Math.Max(0.0, baseReachGains.GetValueOrDefault(o.ReachIndex) + updRet.GetValueOrDefault(o.ReachIndex, o.ReturnFlowsAf) - o.ReturnFlowsAf);
            var next = AllocateDailyNaturalFlow(rList, oArr, nextGains, maxReach, network);
            double diff = next.AllocatedByStationAf.Keys.Union(latest.AllocatedByStationAf.Keys).Select(k => Math.Abs(next.AllocatedByStationAf.GetValueOrDefault(k) - latest.AllocatedByStationAf.GetValueOrDefault(k))).DefaultIfEmpty(0.0).Max();
            latest = next;
            if (diff <= toleranceAf) break;
        }
        return latest;
    }
}



