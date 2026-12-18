using Idwr.WaterAccounting.Core.Accounting;
namespace Idwr.WaterAccounting.Core;

/// <summary>Captures daily natural-flow allocations by diversion station, reservoir accrual, outlet pass-through, instream flow satisfaction, and reach conveyance losses.</summary>
public record NaturalFlowAllocationResult(Dictionary<int, double> AllocatedByStationAf, double ReservoirNaturalFlowAccrualAf, double PassThroughAtOutletAf, Dictionary<string, double>? BranchNaturalFlowRoutedAf = null, Dictionary<int, double>? InstreamFlowSatisfiedAf = null, Dictionary<string, double>? EdgeNaturalFlowLossAf = null, Dictionary<string, double>? EdgeStoredFlowLossAf = null, Dictionary<int, double>? ReservoirAccrualByRightCodeAf = null, Dictionary<string, double>? BranchRightConveyedAf = null);

/// <summary>Allocates daily natural flow in priority-date order across legacy reach models and directed GIS river networks, supporting both NaturalFlowWriteOff and Proportional reach-loss modes.</summary>
public static class WaterRightAllocator
{
    /// <summary>Routes and allocates daily natural flow across water rights in ascending priority-date order.</summary>
    /// <param name="rights">Decreed water rights eligible for allocation.</param>
    /// <param name="obsList">Daily reach observations containing gage flows, reservoir storage changes, and measured diversions.</param>
    /// <param name="reachGains">Net daily natural-flow gains (AF) indexed by reach.</param>
    /// <param name="maxReach">Maximum reach index for legacy tabular routing.</param>
    /// <param name="network">Optional directed GIS river network for node/edge routing and immediate canal/power loop returns.</param>
    /// <param name="currentDate">Current simulation date used to filter seasonal water-right activation windows.</param>
    /// <param name="cumulativeRightVolumeAf">Optional running seasonal volume tracker (AF) keyed by RightId.</param>
    /// <param name="basin">Optional basin configuration providing station-to-reach mappings, combined groups, and reservoir metadata.</param>
    /// <param name="reachLossMode">Conveyance-loss accounting mode (NaturalFlowWriteOff vs. Proportional).</param>
    /// <returns>A <see cref="NaturalFlowAllocationResult"/> detailing station natural-flow awards, reservoir accruals, and edge losses.</returns>
    public static NaturalFlowAllocationResult AllocateDailyNaturalFlow(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> reachGains, int maxReach, RiverNetwork? network = null, DateOnly? currentDate = null, Dictionary<string, double>? cumulativeRightVolumeAf = null, BasinConfiguration? basin = null, ReachLossAllocationMode reachLossMode = ReachLossAllocationMode.NaturalFlowWriteOff)
    {
        if (reachLossMode == ReachLossAllocationMode.Proportional) return (network is not null && network.Nodes.Count > 0) ? AllocateProportionalGisNetwork(rights, obsList, reachGains, network, currentDate, cumulativeRightVolumeAf, basin) : AllocateProportionalReachLoss(rights, obsList, reachGains, maxReach, currentDate, cumulativeRightVolumeAf, basin);
        if (network is not null && network.Nodes.Count > 0)
            return AllocateAlongDirectedNetwork(rights, obsList, reachGains, network, currentDate, cumulativeRightVolumeAf, basin);

        double cumNat = 0.0;
        var remNat = new Dictionary<int, double>();
        // With signed gains, BOIWRA carries a negative cumulative natural flow downstream (a losing reach above can zero out natural flow below).
        for (int r = 1; r <= maxReach; r++) { cumNat = basin?.SignedReachGains == true ? cumNat + reachGains.GetValueOrDefault(r) : Math.Max(0.0, cumNat + reachGains.GetValueOrDefault(r)); remNat[r] = cumNat; }
        var nfAllocByStn = new Dictionary<int, double>();
        var instreamByStn = new Dictionary<int, double>();
        double reservoirAccrualAf = 0.0; var resAccrualByCode = new Dictionary<int, double>();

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
                    if (take > 0) { reservoirAccrualAf += take; resAccrualByCode[wr.RightTypeCode] = resAccrualByCode.GetValueOrDefault(wr.RightTypeCode) + take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf); for (int r = rStart; r <= maxReach; r++) remNat[r] -= take; }
                }
                else if (wr.IsInstreamFlowRight)
                {
                    int stn = ParseStationFromOwner(wr.OwnerName);
                    double insTarget = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"INSTREAM_{stn}").Sum(kv => kv.Value);
                    int insReach = Math.Clamp(basin?.StationToReach.GetValueOrDefault(stn, rStart) ?? rStart, 1, maxReach);
                    double sat = insTarget > 0 ? Math.Min(maxRightAf, Math.Max(0.0, insTarget - instreamByStn.GetValueOrDefault(stn))) : maxRightAf;
                    if (basin?.LegacyFlowRightLimits == true)
                    {
                        // BOIWRA labels 160/98/144: a flow right (JJ<0) is limited by its own reach's remaining natural flow RF(IR) only, and by
                        // the reach's actual flow less what this station already received today (CHK = AF(IR) + RD(IC)). At the operational-flow
                        // station (I13) the fish-flow release (F&G + USBR, stored water) is also deducted.
                        double actualAf = obsList.Where(o => o.ReachIndex == insReach).Sum(o => o.DownstreamGageAf);
                        double chk = actualAf - instreamByStn.GetValueOrDefault(stn);
                        if (stn == basin.FishFlowReducedOperationalStn)
                            chk -= obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("INSTREAM_")).Sum(kv => kv.Value);
                        sat = Math.Min(sat, Math.Min(remNat.GetValueOrDefault(insReach), Math.Max(0.0, chk)));
                    }
                    else sat = Math.Min(sat, avail);
                    if (sat > 0 && stn > 0) { instreamByStn[stn] = instreamByStn.GetValueOrDefault(stn) + sat; RecordSeasonalUsage(wr, sat, cumulativeRightVolumeAf); remNat[insReach] = Math.Max(0.0, remNat[insReach] - sat); } // BOIWRA label 162: instream (JJ<0) reduces only its own reach's RF; upstream juniors see it via min over downstream reaches
                }
                else if (wr.OwnerName.StartsWith("STN_"))
                {
                    int primaryStn = ParseStationFromOwner(wr.OwnerName);
                    double remRightAf = Math.Min(maxRightAf, avail);
                    foreach (int stn in CombinedWaterRightResolver.ResolveAuthorizedStations(primaryStn, (IReadOnlyList<CombinedGroupMember>?)basin?.CombinedGroups ?? Array.Empty<CombinedGroupMember>()))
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
        return new NaturalFlowAllocationResult(nfAllocByStn, reservoirAccrualAf, remNat.GetValueOrDefault(maxReach), null, instreamByStn, ReservoirAccrualByRightCodeAf: resAccrualByCode);
    }
    /// <summary>Allocates natural flow along the directed GIS river spine with immediate loop-return crediting (GetImmediateLoopReturns) and reach-start / UpstreamGageStn fallbacks for un-gaged tributary headwaters.</summary>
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

        // Infer effective ReachIndex for every node from basin.StationToReach and ReachDefinitions
        var stnToReach = basin?.StationToReach ?? new Dictionary<int, int>();
        var effReach = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in topo)
        {
            int stn = n switch { DiversionNode d => d.StationId, StreamGageNode sg => sg.GageId, HeadwaterInflowNode hw => hw.GageId, ReservoirNode rn when rn.NodeId.StartsWith("RES_") && int.TryParse(rn.NodeId.AsSpan(4), out int rs) => rs, _ => 0 };
            if (stn > 0 && stnToReach.TryGetValue(stn, out int rIdx) && rIdx > 0) effReach[n.NodeId] = rIdx;
            else if (n.ReachIndex > 1) effReach[n.NodeId] = n.ReachIndex;
        }
        if (basin is not null)
        {
            foreach (var rDef in basin.Reaches)
            {
                if (gageNodeByStn.TryGetValue(rDef.UpstreamGageStn, out var uId) && !effReach.ContainsKey(uId)) effReach[uId] = rDef.ReachIndex;
                if (rDef.ReservoirStn is int resStn)
                {
                    var resNode = topo.OfType<ReservoirNode>().FirstOrDefault(r => r.NodeId == $"RES_{resStn}");
                    if (resNode is not null && !effReach.ContainsKey(resNode.NodeId)) effReach[resNode.NodeId] = rDef.ReachIndex;
                }
            }
        }
        // Propagate ReachIndex monotonically along edges so unmapped junction/WRA nodes inherit their reach
        for (int pass = 0; pass < 3; pass++)
            foreach (var n in topo)
                if (effReach.TryGetValue(n.NodeId, out int curR))
                    foreach (var e in n.OutgoingEdges)
                        if (!effReach.TryGetValue(e.ToNode.NodeId, out int nxtR) || curR > nxtR)
                            effReach[e.ToNode.NodeId] = curR;

        var nodesByReach = topo.GroupBy(n => effReach.GetValueOrDefault(n.NodeId, n.ReachIndex)).ToDictionary(g => g.Key, g => g.ToList());
        var upGageByReach = obsList.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.Sum(x => x.UpstreamGageAf));
        var gainEntryBelow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var localGain = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var localGainUnGaged = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (reachIdx, gainAf) in reachGains)
        {
            bool unGagedUpstream = reachIdx > 1 && upGageByReach.GetValueOrDefault(reachIdx) <= 0.0;
            string? injectNodeId = null;
            if (reachDefByIdx.TryGetValue(reachIdx, out var rDef))
            {
                if (gageNodeByStn.TryGetValue(rDef.UpstreamGageStn, out var upId))
                {
                    // the reach's gain enters just below its upstream gage: the gage node itself is the end of the reach above (the legacy
                    // RF of that reach), so a reservation there (e.g. Boise's 250 cfs operational flow above Middleton) is not met with the
                    // next reach's gain (the Middleton-Parma drains)
                    injectNodeId = upId;
                    // only at a boundary between reaches (the gage also ends a reach above); a reach's own top gage with ungaged water
                    // above it keeps the gain at the gage so diversions above it can use it
                    bool reachBoundary = basin?.Reaches.Any(r0 => r0.ReachIndex != reachIdx && r0.DownstreamGageStn == rDef.UpstreamGageStn) == true;
                    if (reachBoundary && network.GetNode(upId) is RiverNode upNode && upNode.IncomingEdges.Count > 0
                        && PrimaryOutEdges(topo).TryGetValue(upId, out var upOut))
                    {
                        injectNodeId = upOut.ToNode.NodeId;
                        gainEntryBelow[upId] = injectNodeId;   // headgates branching off the gage belong to the reach below
                    }
                }
                else if (rDef.ReservoirStn is int resStn && topo.OfType<ReservoirNode>().FirstOrDefault(r => r.NodeId == $"RES_{resStn}") is { } rn) injectNodeId = rn.NodeId;
                else if (gageNodeByStn.TryGetValue(rDef.DownstreamGageStn, out var dnId)) injectNodeId = dnId;
            }
            if (injectNodeId is null)
            {
                for (int rSearch = reachIdx; rSearch >= 1; rSearch--)
                {
                    if (nodesByReach.TryGetValue(rSearch, out var rNodes) && rNodes.Count > 0)
                    {
                        injectNodeId = rNodes.FirstOrDefault(n => !IsSinkOrCanalLabel(n))?.NodeId ?? rNodes[0].NodeId;
                        break;
                    }
                }
            }
            if (injectNodeId is not null)
            {
                if (unGagedUpstream) localGainUnGaged[injectNodeId] = localGainUnGaged.GetValueOrDefault(injectNodeId) + gainAf;
                else localGain[injectNodeId] = localGain.GetValueOrDefault(injectNodeId) + gainAf;
            }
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

        // ONE primary mainstem outgoing edge at every bifurcation (shared with the GraphML export so its flags are the allocator's)
        var primaryOutEdge = PrimaryOutEdges(topo);

        // Propagate river flow ONLY along primaryOutEdge chains; any DiversionNode off the primary spine
        // (whether dead-end or reconnecting spillback like Great Western / Eagle Rock / Idaho Canal) is demand-driven
        var onPrimarySpine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var spineQ = new Queue<string>();
        foreach (var node in topo)
            if ((node is HeadwaterInflowNode || localGain.ContainsKey(node.NodeId)) && onPrimarySpine.Add(node.NodeId))
                spineQ.Enqueue(node.NodeId);
        while (spineQ.Count > 0)
            if (primaryOutEdge.TryGetValue(spineQ.Dequeue(), out var pe) && onPrimarySpine.Add(pe.ToNode.NodeId))
                spineQ.Enqueue(pe.ToNode.NodeId);
        bool IsCanalNode(RiverNode n) => IsTerminalSpur(n) || !onPrimarySpine.Contains(n.NodeId);

        var remNat = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo)
        {
            if (IsCanalNode(node)) { remNat[node.NodeId] = 0.0; continue; }
            double riverIn = node.IncomingEdges
                .Where(e => !IsCanalNode(e.FromNode) && primaryOutEdge.TryGetValue(e.FromNode.NodeId, out var pe) && ReferenceEquals(pe, e))
                .Sum(e => remNat.GetValueOrDefault(e.FromNode.NodeId) * e.ConveyanceEfficiency);
            double unGagedAdd = Math.Max(0.0, localGainUnGaged.GetValueOrDefault(node.NodeId) - riverIn);
            remNat[node.NodeId] = riverIn + localGain.GetValueOrDefault(node.NodeId) + unGagedAdd;
        }

        var divNodeByStn = topo.OfType<DiversionNode>().GroupBy(d => d.StationId).ToDictionary(g => g.Key, g => g.First());
        var stnNodeMap = divNodeByStn.ToDictionary(kv => kv.Key, kv => kv.Value.NodeId);
        var measuredByStn = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("STN_") && int.TryParse(kv.Key.AsSpan(4), out _)).GroupBy(kv => int.Parse(kv.Key.AsSpan(4))).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        var branchRules = basin?.CanalStreamReturns.Select(c => c.BranchRights).Where(b => b is not null).Select(b => b!).ToList() ?? new List<BranchRightDelivery>();
        if (branchRules.Count > 0) { basin!.BranchDeliveredAf = new Dictionary<int, double>(); basin.BranchOriginUnallocatedAf = new Dictionary<int, double>(); }
                var reachStartMap = nodesByReach.ToDictionary(kv => kv.Key, kv => kv.Value.FirstOrDefault(n => !IsCanalNode(n))?.NodeId ?? kv.Value[0].NodeId);
        if (basin is not null)
        {
            foreach (var rDef in basin.Reaches)
            {
                if (!gageNodeByStn.ContainsKey(rDef.UpstreamGageStn) && gageNodeByStn.TryGetValue(rDef.DownstreamGageStn, out var dnGageId))
                    reachStartMap[rDef.ReachIndex] = dnGageId;
                else if (divNodeByStn.TryGetValue(rDef.UpstreamGageStn, out var upDiv) && IsCanalNode(upDiv))
                {
                    var ret = GetImmediateLoopReturns(upDiv.NodeId).FirstOrDefault();
                    if (!string.IsNullOrEmpty(ret.ReconnectNodeId)) reachStartMap[rDef.ReachIndex] = ret.ReconnectNodeId;
                }
            }
        }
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
        string ResolveSourceRiverNode(string id)
        {
            if (network.GetNode(id) is not RiverNode n || !IsCanalNode(n)) return id;
            string src = GetBranchUpEdges(id).FirstOrDefault(e => !IsCanalNode(e.FromNode))?.FromNode.NodeId ?? id;
            // a headgate off a reach's upstream gage draws on that reach (its gain enters just below the gage)
            return gainEntryBelow.TryGetValue(src, out var below) ? below : src;
        }
        string ReachEndNode(int reach)
        {
            var rDef = basin?.Reaches.FirstOrDefault(r => r.ReachIndex == reach);
            if (rDef is not null && gageNodeByStn.TryGetValue(rDef.DownstreamGageStn, out var dn)) return dn;
            return nodesByReach.TryGetValue(reach, out var ns) && ns.LastOrDefault(n => !IsCanalNode(n)) is RiverNode last ? last.NodeId
                 : reachStartMap.GetValueOrDefault(reach) ?? topo[0].NodeId;
        }
        double GetPathAvail(string id)
        {
            var d = GetDown(ResolveSourceRiverNode(id)).Where(n => !IsCanalNode(n)).ToList();
            if (d.Count == 0) return 0.0;
            // canal efficiency is a loss between the river withdrawal and the measurement; measured diversions are grossed up to the
            // withdrawal (MeasuredDiversionEfficiency), so availability is the river's
            return d.Min(n => remNat.GetValueOrDefault(n.NodeId));
        }
        List<(string ReconnectNodeId, double ReturnRatio, RiverEdge ReturnEdge)> GetImmediateLoopReturns(string startNodeId)
        {
            var results = new List<(string, double, RiverEdge)>();
            var startNode = network.GetNode(startNodeId);
            if (startNode is null || !IsCanalNode(startNode)) return results;

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { startNode.NodeId };
            var queue = new Queue<(RiverNode Node, double CumEff)>();
            queue.Enqueue((startNode, 1.0));

            while (queue.Count > 0)
            {
                var (cur, cumEff) = queue.Dequeue();
                foreach (var edge in cur.OutgoingEdges)
                {
                    if (edge.LagDays > 0) continue;
                    double edgeEff = Math.Clamp(edge.ConveyanceEfficiency, 0.0, 1.0);

                    if (edge.IsReturnFlowPath || !IsCanalNode(edge.ToNode))
                    {
                        double retFrac = edge.ReturnFraction > 0.0 ? Math.Clamp(edge.ReturnFraction, 0.0, 1.0) : 1.0;
                        double totalRatio = cumEff * edgeEff * retFrac;
                        if (!IsCanalNode(edge.ToNode) && totalRatio > 0.0)
                            results.Add((edge.ToNode.NodeId, totalRatio, edge));
                    }
                    else if (IsCanalNode(edge.ToNode) && visited.Add(edge.ToNode.NodeId))
                    {
                        queue.Enqueue((edge.ToNode, cumEff * edgeEff));
                    }
                }
            }
            return results;
        }
        void DebitPath(string id, double take, Dictionary<string, double> br)
        {
            foreach (var e in GetBranchUpEdges(id)) br[e.EdgeId] += take;
            var deb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in GetDown(ResolveSourceRiverNode(id))) if (!IsCanalNode(n) && deb.Add(n.NodeId)) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);

            foreach (var (reconnectId, returnRatio, retEdge) in GetImmediateLoopReturns(id))
            {
                double returnedAf = take * returnRatio;
                if (returnedAf <= 0.0) continue;
                if (br.ContainsKey(retEdge.EdgeId)) br[retEdge.EdgeId] += returnedAf;
                var cred = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var n in GetDown(reconnectId)) if (!IsCanalNode(n) && cred.Add(n.NodeId)) remNat[n.NodeId] = remNat.GetValueOrDefault(n.NodeId) + returnedAf;
            }
        }
        var nfAllocByStn = new Dictionary<int, double>();
        var instreamByStn = new Dictionary<int, double>();
        var measuredInstreamSet = new HashSet<int>(basin?.MeasuredInstreamStationSet ?? BasinConfiguration.DefaultMeasuredInstreamStations);
        var branchRouted = network.Edges.Select(e => e.EdgeId).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, _ => 0.0, StringComparer.OrdinalIgnoreCase);
        // record (only) of natural flow conveyed for branch rights from the origin head through the canal, its spill and the stream to each
        // receiver. The right is checked and debited at the origin river (e.g. the Snake below the Eagle Rock head); the natural flow of the
        // channels it passes is not changed (user, 2026-12-17), so this is kept apart from the edges' natural flow.
        var conveyedAf = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var pathCache = new Dictionary<(string, string), List<string>?>();
        List<string>? DownPathEdges(string fromId, string toId)
        {
            if (pathCache.TryGetValue((fromId, toId), out var cached)) return cached;
            var prev = new Dictionary<string, (string Node, string Edge)>(StringComparer.OrdinalIgnoreCase);
            var q = new Queue<string>(); q.Enqueue(fromId); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fromId };
            while (q.Count > 0 && !seen.Contains(toId))
            {
                var cur = q.Dequeue();
                if (network.GetNode(cur) is not RiverNode cn) continue;
                foreach (var e in cn.OutgoingEdges)
                    if (seen.Add(e.ToNode.NodeId)) { prev[e.ToNode.NodeId] = (cur, e.EdgeId); q.Enqueue(e.ToNode.NodeId); }
            }
            List<string>? path = null;
            if (seen.Contains(toId) && fromId != toId)
            {
                path = new List<string>();
                for (var n = toId; n != fromId; n = prev[n].Node) path.Add(prev[n].Edge);
            }
            pathCache[(fromId, toId)] = path;
            return path;
        }
        double resAccrual = 0.0; var gisResAccrualByCode = new Dictionary<int, double>();

        // Rights with the same priority share the water in proportion to their requests (SNKWRAPC 31-1, BOIWRA): a group of several
        // active rights is allocated in rounds, each right taking up to its share of its rate per round, measured from the running totals.
        double TotalTaken() => resAccrual + nfAllocByStn.Values.Sum() + instreamByStn.Values.Sum();
        // outlet (Milner) time: a diversion's water on outlet day d was diverted on d - its reach's travel time, so its season of use is
        // checked on that day (late-October diversions reach Nov 1-3 in Milner time and are still in season, as in SNKWRAPC)
        var lagByReach = basin?.Reaches.ToDictionary(r => r.ReachIndex, r => r.OutletLagDays) ?? new Dictionary<int, int>();
        bool Active(WaterRight w)
        {
            if (w.IsStorageRight || currentDate is not DateOnly cd || lagByReach.Count == 0) return w.IsActiveOnDate(currentDate);
            int s = ParseStationFromOwner(w.OwnerName);
            int r = s > 0 && stnToReach.TryGetValue(s, out int rr) ? rr : w.ReachIndex;
            return w.IsActiveOnDate(cd.AddDays(-lagByReach.GetValueOrDefault(r)));
        }
        var rightsList = rights as IList<WaterRight> ?? rights.ToList();
        var combinedTakenToday = new Dictionary<WaterRight, double>(ReferenceEqualityComparer.Instance);   // today's take per right, across priorities
        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            var grpList = grp.ToList();
            int rounds = grpList.Count(Active) > 1 ? 8 : 1;
            var takenToday = new Dictionary<WaterRight, double>(ReferenceEqualityComparer.Instance);
            CombinedRateRight? CombinedOf(WaterRight w) => basin?.CombinedRateRights.FirstOrDefault(c => c.Members.Any(m => BasinConfiguration.MatchesRightSpec(w, m)));
            for (int round = 1; round <= rounds; round++)
            foreach (var wr in grpList)
            {
              double takenBefore = TotalTaken();
              try
              {
                if (!Active(wr)) continue;
                double remCap = GetRemainingSeasonalCapAf(wr, cumulativeRightVolumeAf);
                if (remCap <= 0.0) continue;
                int primaryStn = ParseStationFromOwner(wr.OwnerName);
                double rateCfs = wr.MaxRateCfs;
                if (currentDate is DateOnly cd && basin?.RightRateSchedules is { Count: > 0 } rsched
                    && rsched.FirstOrDefault(x => x.Station == primaryStn && x.SpecialRuleCode == wr.SpecialRuleCode) is { } sch)
                {
                    int ld = cd.DayOfYear - (DateTime.IsLeapYear(cd.Year) && cd.DayOfYear > 59 ? 1 : 0);
                    if (sch.Steps.Where(st => st.FromDoy <= ld).OrderBy(st => st.FromDoy).LastOrDefault() is { } step) rateCfs = step.Cfs;
                }
                double remRightAf = Math.Min(rateCfs * LegacyFortranParser.CfsToAf * round / rounds - takenToday.GetValueOrDefault(wr), remCap);
                if (CombinedOf(wr) is { } crr)
                {
                    // rights sharing one rate / volume: what the others took today and this season counts against this one
                    var others = rightsList.Where(o => !ReferenceEquals(o, wr) && crr.Members.Any(m => BasinConfiguration.MatchesRightSpec(o, m))).ToList();
                    if (crr.RateCfs is double cr) remRightAf = Math.Min(remRightAf, cr * LegacyFortranParser.CfsToAf - takenToday.GetValueOrDefault(wr) - others.Sum(o => combinedTakenToday.GetValueOrDefault(o)));
                    if (crr.VolumeAf is double cv) remRightAf = Math.Min(remRightAf, cv - (cumulativeRightVolumeAf?.GetValueOrDefault(wr.RightId) ?? 0.0) - others.Sum(o => cumulativeRightVolumeAf?.GetValueOrDefault(o.RightId) ?? 0.0));
                    if (remRightAf <= 0.0) continue;
                }
                if (remRightAf <= 0.0) continue;
                // a transferred right: checked at its original point of diversion and carried down the river to the receiving canal
                string? originId = null;
                if (!wr.IsStorageRight && basin?.RightTransfers is { Count: > 0 } rtr
                    && rtr.FirstOrDefault(x => x.FromStn == primaryStn && x.SpecialRuleCode == wr.SpecialRuleCode) is { } tr)
                {
                    originId = stnNodeMap.TryGetValue(tr.FromStn, out var oId) ? oId : null;
                    primaryStn = tr.ToStn;
                }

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
                    // a reservoir right placed at its reach's start gage uses that reach's gain, which enters just below the gage
                    if (gainEntryBelow.TryGetValue(targetId, out var resBelow)) targetId = resBelow;
                    var downPath = GetDown(targetId);
                    double downAvail = downPath.Count > 0 ? downPath.Min(n => remNat.GetValueOrDefault(n.NodeId)) : 0.0;
                    double take = Math.Min(remRightAf, downAvail);
                    if (take > 0)
                    {
                        resAccrual += take;
                        gisResAccrualByCode[wr.RightTypeCode] = gisResAccrualByCode.GetValueOrDefault(wr.RightTypeCode) + take;
                        RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf);
                        foreach (var n in downPath) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
                    }
                }
                else if (wr.IsInstreamFlowRight)
                {
                    // Instream and power rights are non-consumptive: limited by the natural flow at their own node (and the actual flow of that
                    // reach), and reserved only there, so junior rights upstream see the reservation while users downstream keep the water.
                    bool measured = primaryStn > 0 && measuredInstreamSet.Contains(primaryStn);
                    if (!measured && basin?.UnmeasuredInstreamRightsKeptAt is { } keptAt && !keptAt.Contains(primaryStn)) continue;
                    // a right whose station is not on the graph sits at its reach's downstream end (e.g. Boise 13210049 just above the Middleton
                    // gage), so every diverter in the reach sees the reservation, as the legacy reach accounting does
                    // the right's own node: a diversion node, or a gage-typed node carrying the station (WD01 power plants are typed StreamGage)
                    string targetId = primaryStn > 0 && stnNodeMap.TryGetValue(primaryStn, out var nId) ? nId
                                    : primaryStn > 0 && gageNodeByStn.TryGetValue(primaryStn, out var gId) ? gId : ReachEndNode(wr.ReachIndex);
                    string srcId = ResolveSourceRiverNode(targetId);
                    double already = instreamByStn.GetValueOrDefault(primaryStn);
                    double sat = Math.Min(remRightAf, remNat.GetValueOrDefault(srcId));
                    if (measured)
                    {
                        // measured use caps the right on days with a record
                        var recs = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"INSTREAM_{primaryStn}").ToList();
                        if (recs.Count > 0) sat = Math.Min(sat, Math.Max(0.0, recs.Sum(kv => kv.Value) - already));
                    }
                    // the reach whose downstream gage measures the flow at the right's point (the basin's station map; graph node ReachIndex is the GIS value)
                    int nodeReach = primaryStn > 0 && stnToReach.TryGetValue(primaryStn, out int sr) ? sr : effReach.GetValueOrDefault(srcId, wr.ReachIndex);
                    var reachObs = obsList.Where(o => o.ReachIndex == nodeReach).ToList();
                    if (reachObs.Count > 0) sat = Math.Min(sat, Math.Max(0.0, reachObs.Sum(o => o.DownstreamGageAf) - already));
                    if (sat > 0 && primaryStn > 0)
                    {
                        instreamByStn[primaryStn] = already + sat; RecordSeasonalUsage(wr, sat, cumulativeRightVolumeAf);
                        remNat[srcId] = Math.Max(0.0, remNat.GetValueOrDefault(srcId) - sat);
                    }
                }
                else if (primaryStn > 0 && originId is null && branchRules.FirstOrDefault(b => b.FromStation == primaryStn) is { } br)
                {
                    // branch right (user, 2026-12-16): held by the owner's diversions, checked against river natural flow at the origin head in
                    // its own priority, routed through the canal (and spill) to the receiver. The river is debited from the head down; the
                    // stream the spill enters is not (the water rides in the spill, set aside from that stream's natural flow).
                    if (br.ExcludePriorityDates.Contains(wr.PriorityDate.ToString("yyyy-MM-dd"))) continue;
                    if (!stnNodeMap.TryGetValue(br.OriginStation, out var brOrigin)) continue;
                    var (resAf, spillOwnAf) = basin!.BranchDemandAf?.GetValueOrDefault(br.FromStation) ?? (0.0, 0.0);
                    var delivered = basin.BranchDeliveredAf!;
                    double toReceivers = br.AllReceivers.Sum(r => delivered.GetValueOrDefault(r));
                    // the owner of this right among the heads' users: its own receiving diversions, then the heads' calculated canal use
                    IEnumerable<int> recv = br.Users.Count > 0 ? (br.UserOf(wr.PriorityDate)?.Receivers ?? new List<int>())
                        : br.ResidualOnlyPriorityDates.Contains(wr.PriorityDate.ToString("yyyy-MM-dd")) ? Enumerable.Empty<int>() : br.Receivers;
                    if (br.Users.Count > 0 && br.UserOf(wr.PriorityDate) is null) continue;   // a right of no listed user is not used here
                    foreach (int stn in recv.Append(br.FromStation))
                    {
                        if (remRightAf <= 0.0) break;
                        double avail = GetPathAvail(brOrigin);
                        if (avail <= 0.0) break;
                        double need = stn == br.FromStation
                            ? resAf - delivered.GetValueOrDefault(stn)
                            : Math.Min(measuredByStn.GetValueOrDefault(stn) - nfAllocByStn.GetValueOrDefault(stn), spillOwnAf - toReceivers);
                        double take = Math.Min(Math.Min(remRightAf, Math.Max(0.0, need)), avail);
                        if (take <= 0.0) continue;
                        if (stn != br.FromStation)
                        {
                            nfAllocByStn[stn] = nfAllocByStn.GetValueOrDefault(stn) + take; toReceivers += take;
                            // record the conveyance: origin head -> canal end (spill gage) -> stream -> receiving headgate
                            var csr = basin.CanalStreamReturns.FirstOrDefault(c => ReferenceEquals(c.BranchRights, br));
                            string? endId = csr is null ? null : stnNodeMap.TryGetValue(csr.CanalEnd, out var en) ? en : gageNodeByStn.TryGetValue(csr.CanalEnd, out var eg) ? eg
                                          : network.Nodes.FirstOrDefault(n => n is ConfluenceNode cf && cf.StationId == csr.CanalEnd)?.NodeId;
                            if (endId is not null && stnNodeMap.TryGetValue(stn, out var recvId))
                                foreach (var eid in (DownPathEdges(brOrigin, endId) ?? new List<string>()).Concat(DownPathEdges(endId, recvId) ?? new List<string>()))
                                    conveyedAf[eid] = conveyedAf.GetValueOrDefault(eid) + take;
                        }
                        delivered[stn] = delivered.GetValueOrDefault(stn) + take;
                        remRightAf -= take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf);
                        foreach (var e in GetBranchUpEdges(brOrigin)) branchRouted[e.EdgeId] += take;
                        var deb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var n in GetDown(ResolveSourceRiverNode(brOrigin))) if (!IsCanalNode(n) && deb.Add(n.NodeId)) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
                    }
                }
                else if (primaryStn > 0)
                {
                    // a headgate's placement (its node, else its reach's start, else its reach's upstream gage), availability there and unmet demand
                    (string Target, double Avail, double Need) Resolve(int stn)
                    {
                        int stnReach = stnToReach.GetValueOrDefault(stn, wr.ReachIndex);
                        string reachFallbackId = Enumerable.Range(1, Math.Max(1, stnReach)).Reverse().Select(r => reachStartMap.GetValueOrDefault(r)).FirstOrDefault(id => id is not null) ?? topo[0].NodeId;
                        if (gainEntryBelow.TryGetValue(reachFallbackId, out var fbBelow)) reachFallbackId = fbBelow;   // a reach-start placement draws on that reach
                        string targetId = stnNodeMap.TryGetValue(stn, out var mappedId) ? mappedId : reachFallbackId;
                        double avail = GetPathAvail(targetId);
                        if (avail <= 0.0 && targetId != reachFallbackId)
                        {
                            targetId = reachFallbackId;
                            avail = GetPathAvail(targetId);
                        }
                        if (avail <= 0.0 && reachDefByIdx.TryGetValue(stnReach, out var stnRDef) && gageNodeByStn.TryGetValue(stnRDef.UpstreamGageStn, out var upGageId) && targetId != upGageId)
                        {
                            targetId = gainEntryBelow.TryGetValue(upGageId, out var ugBelow) ? ugBelow : upGageId;
                            avail = GetPathAvail(targetId);
                        }
                        if (originId is not null) avail = Math.Min(avail, GetPathAvail(originId));
                        double req = measuredByStn.GetValueOrDefault(stn, 0.0);
                        if (req <= 0.0 && divNodeByStn.TryGetValue(stn, out var dNode))
                            req = dNode.UnmeasuredMode switch { UnmeasuredDemandMode.FullDecreedRate => nfAllocByStn.GetValueOrDefault(stn) + remRightAf, UnmeasuredDemandMode.ProportionalToIndexStation when dNode.IndexStationId is int idxStn => measuredByStn.GetValueOrDefault(idxStn, 0.0) * dNode.IndexMultiplier, _ => 0.0 };
                        return (targetId, avail, Math.Max(0.0, req - nfAllocByStn.GetValueOrDefault(stn)));
                    }
                    void Apply(int stn, string targetId, double take)
                    {
                        nfAllocByStn[stn] = nfAllocByStn.GetValueOrDefault(stn) + take; remRightAf -= take; RecordSeasonalUsage(wr, take, cumulativeRightVolumeAf); DebitPath(targetId, take, branchRouted);
                        if (originId is not null)
                        {
                            // the water passes down the river from the original headgate: juniors in between can't take it
                            var below = GetDown(ResolveSourceRiverNode(targetId)).Select(n => n.NodeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                            foreach (var n in GetDown(ResolveSourceRiverNode(originId)))
                                if (!IsCanalNode(n) && !below.Contains(n.NodeId)) remNat[n.NodeId] = Math.Max(0.0, remNat.GetValueOrDefault(n.NodeId) - take);
                        }
                    }
                    var stations = basin is not null && basin.CombinedRightsNotShared.Any(sp => BasinConfiguration.MatchesRightSpec(wr, sp)) ? new List<int> { primaryStn }
                        : CombinedWaterRightResolver.ResolveAuthorizedStations(primaryStn, (IReadOnlyList<CombinedGroupMember>?)basin?.CombinedGroups ?? Array.Empty<CombinedGroupMember>()).ToList();
                    if (stations.Count > 1 && basin?.CombinedRightsSplit == "Proportional")
                    {
                        // one owner's right at several measured headgates (water users): offered to them in proportion to their unmet demand, each
                        // limited by the natural flow at its own node; what one cannot use is offered again to the others (a few passes)
                        for (int pass = 0; pass < 6 && remRightAf > 1e-6; pass++)
                        {
                            var cand = stations.Select(st => (Stn: st, R: Resolve(st))).Where(c => c.R.Need > 1e-9 && c.R.Avail > 1e-9).ToList();
                            if (cand.Count == 0) break;
                            double pool = remRightAf, totNeed = cand.Sum(c => c.R.Need), placed = 0.0;
                            foreach (var c in cand)
                            {
                                var now = Resolve(c.Stn);   // earlier takes this pass may have lowered the flow at shared nodes
                                double take = Math.Min(Math.Min(pool * c.R.Need / totNeed, now.Need), Math.Min(now.Avail, remRightAf));
                                if (take <= 0.0) continue;
                                Apply(c.Stn, now.Target, take); placed += take;
                            }
                            if (placed <= 1e-9) break;
                        }
                    }
                    else
                    foreach (int stn in stations)
                    {
                        if (remRightAf <= 0.0) break;
                        var (targetId, avail, need) = Resolve(stn);
                        if (avail <= 0.0) continue;
                        double take = Math.Min(Math.Min(remRightAf, need), avail);
                        if (take > 0) Apply(stn, targetId, take);
                    }
                }
              }
              finally { double tk = TotalTaken() - takenBefore; takenToday[wr] = takenToday.GetValueOrDefault(wr) + tk; combinedTakenToday[wr] = combinedTakenToday.GetValueOrDefault(wr) + tk; }
            }
        }
        foreach (var (nodeId, pe) in primaryOutEdge)
            if (onPrimarySpine.Contains(nodeId))
                branchRouted[pe.EdgeId] = Math.Max(0.0, remNat.GetValueOrDefault(nodeId));
        var mainstemOutlets = topo.Where(n => n is StreamGageNode { IsOutlet: true } && onPrimarySpine.Contains(n.NodeId)).ToList();
        var rawOutlets = mainstemOutlets.Count > 0 ? mainstemOutlets : topo.Where(n => n is StreamGageNode { IsOutlet: true }).ToList();
        var rawOutletIds = rawOutlets.Select(n => n.NodeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outletNodes = rawOutlets.Where(n =>
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { n.NodeId };
            var cur = primaryOutEdge.TryGetValue(n.NodeId, out var pe) ? pe.ToNode : null;
            while (cur is not null && seen.Add(cur.NodeId))
            {
                if (rawOutletIds.Contains(cur.NodeId)) return false;
                cur = primaryOutEdge.TryGetValue(cur.NodeId, out var nx) ? nx.ToNode : null;
            }
            return true;
        }).ToList();
        if (outletNodes.Count == 0)
        {
            var lastGage = topo.OfType<StreamGageNode>().OrderByDescending(g => g.ReachIndex).FirstOrDefault();
            if (lastGage is not null) outletNodes.Add(lastGage);
            else if (topo.Count > 0) outletNodes.Add(topo[^1]);
        }
        foreach (var br in branchRules)
            if (stnNodeMap.TryGetValue(br.OriginStation, out var oN)) basin!.BranchOriginUnallocatedAf![br.FromStation] = GetPathAvail(oN);
        return new NaturalFlowAllocationResult(nfAllocByStn, resAccrual, outletNodes.Sum(n => remNat.GetValueOrDefault(n.NodeId)), branchRouted, instreamByStn, ReservoirAccrualByRightCodeAf: gisResAccrualByCode, BranchRightConveyedAf: conveyedAf);
    }

    /// <summary>Allocates natural flow along the GIS spine while partitioning reach conveyance losses proportionally between natural flow and stored water.</summary>
    private static NaturalFlowAllocationResult AllocateProportionalGisNetwork(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> reachGains, RiverNetwork network, DateOnly? currentDate, Dictionary<string, double>? cumulativeRightVolumeAf, BasinConfiguration? basin)
    {
        var topo = network.GetTopologicalOrder();
        bool IsSink(RiverNode n) => n.Name.Contains("Sink", StringComparison.OrdinalIgnoreCase) || n.Name.StartsWith("Diversion", StringComparison.OrdinalIgnoreCase);
        bool IsGage(RiverNode n) => n is StreamGageNode && !IsSink(n);
        var canReach = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var revQ = new Queue<RiverNode>(topo.Where(IsGage));
        foreach (var g in topo.Where(IsGage)) canReach.Add(g.NodeId);
        while (revQ.Count > 0) foreach (var e in revQ.Dequeue().IncomingEdges) if (canReach.Add(e.FromNode.NodeId)) revQ.Enqueue(e.FromNode);
        bool IsSpur(RiverNode n) => (n is DiversionNode || IsSink(n)) && !canReach.Contains(n.NodeId);

        var primaryOut = new Dictionary<string, RiverEdge>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in topo) { var mo = n.OutgoingEdges.Where(e => !IsSpur(e.ToNode)).OrderBy(e => e.IsReturnFlowPath ? 2 : (e.ReachSubtype == 1 ? 0 : 1)).ThenBy(e => e.EdgeId, StringComparer.OrdinalIgnoreCase).FirstOrDefault(); if (mo is not null) primaryOut[n.NodeId] = mo; }
        var onSpine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sq = new Queue<string>(topo.Where(n => n is HeadwaterInflowNode || n is StreamGageNode || n is ReservoirNode).Select(n => n.NodeId));
        foreach (var id in sq) onSpine.Add(id);
        while (sq.Count > 0) if (primaryOut.TryGetValue(sq.Dequeue(), out var pe) && onSpine.Add(pe.ToNode.NodeId)) sq.Enqueue(pe.ToNode.NodeId);
        bool IsCanal(RiverNode n) => IsSpur(n) || !onSpine.Contains(n.NodeId);

        var spineEdges = primaryOut.Values.Where(e => !IsCanal(e.FromNode) && !IsCanal(e.ToNode)).ToList();
        var edgeIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < spineEdges.Count; i++) edgeIdx[spineEdges[i].EdgeId] = i;

        var gageNodeByStn = new Dictionary<int, string>();
        foreach (var n in topo) { int gid = n switch { HeadwaterInflowNode hw => hw.GageId, StreamGageNode sg when IsGage(sg) => sg.GageId, _ => 0 }; if (gid > 0 && !gageNodeByStn.ContainsKey(gid)) gageNodeByStn[gid] = n.NodeId; }
        var obsByReach = obsList.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.First());
        var reachHeadEdgeIdx = new Dictionary<int, int>(); var edgeToReachIdx = new Dictionary<int, int>();
        if (basin is not null)
            foreach (var rDef in basin.Reaches.OrderBy(r => r.ReachIndex))
            {
                string? nId = gageNodeByStn.GetValueOrDefault(rDef.UpstreamGageStn) ?? (rDef.ReservoirStn is int resStn ? topo.OfType<ReservoirNode>().FirstOrDefault(r => r.NodeId == $"RES_{resStn}")?.NodeId : null) ?? gageNodeByStn.GetValueOrDefault(rDef.DownstreamGageStn);
                if (nId is not null && primaryOut.TryGetValue(nId, out var pe) && edgeIdx.TryGetValue(pe.EdgeId, out int eIdx) && !edgeToReachIdx.ContainsKey(eIdx)) { reachHeadEdgeIdx[rDef.ReachIndex] = eIdx; edgeToReachIdx[eIdx] = rDef.ReachIndex; }
            }
        if (reachHeadEdgeIdx.Count == 0 && spineEdges.Count > 0) { reachHeadEdgeIdx[1] = 0; edgeToReachIdx[0] = 1; }

        var lossNodes = new List<ReachLossNode>(spineEdges.Count);
        for (int i = 0; i < spineEdges.Count; i++)
        {
            var e = spineEdges[i];
            int dn = primaryOut.TryGetValue(e.ToNode.NodeId, out var de) && edgeIdx.TryGetValue(de.EdgeId, out int dIdx) ? dIdx : -1;
            bool isHead = edgeToReachIdx.TryGetValue(i, out int rNum);
            double gAf = isHead ? reachGains.GetValueOrDefault(rNum) : 0.0;
            DailyReachObservation? obs = isHead ? obsByReach.GetValueOrDefault(rNum) : null;
            lossNodes.Add(new ReachLossNode { ReachId = e.EdgeId, Index = i, DownstreamReachIndex = dn, TotalInflowCfs = obs is not null ? Math.Max(obs.UpstreamGageAf + obs.ReturnFlowsAf, Math.Max(0.0, gAf)) : 0.0, TotalOutflowCfs = obs is not null ? obs.DownstreamGageAf : 0.0, NetGainLossCfs = gAf, InitialNaturalInflowCfs = 0.0 });
        }

        var nodeNatIn = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var nodeTotIn = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < spineEdges.Count; i++)
        {
            var e = spineEdges[i];
            double upNat = nodeNatIn.GetValueOrDefault(e.FromNode.NodeId), upTot = nodeTotIn.GetValueOrDefault(e.FromNode.NodeId);
            if (edgeToReachIdx.TryGetValue(i, out int rNum) && obsByReach.TryGetValue(rNum, out var obsR))
            {
                double obsIn = obsR.UpstreamGageAf + obsR.ReturnFlowsAf;
                upTot = obsIn;
                if (rNum == 1) upNat = Math.Max(upNat, obsIn);
            }
            lossNodes[i].InitialNaturalInflowCfs = upNat + Math.Max(0.0, lossNodes[i].NetGainLossCfs);
            lossNodes[i].TotalInflowCfs = Math.Max(upTot, lossNodes[i].InitialNaturalInflowCfs);
            if (lossNodes[i].TotalOutflowCfs <= 0.0) lossNodes[i].TotalOutflowCfs = Math.Max(0.0, lossNodes[i].TotalInflowCfs + lossNodes[i].NetGainLossCfs);
            lossNodes[i].Initialize();
            nodeNatIn[e.ToNode.NodeId] = nodeNatIn.GetValueOrDefault(e.ToNode.NodeId) + lossNodes[i].RemainingNaturalOutflowCfs;
            nodeTotIn[e.ToNode.NodeId] = nodeTotIn.GetValueOrDefault(e.ToNode.NodeId) + lossNodes[i].TotalOutflowCfs;
        }

        var alloc = new ProportionalReachLossAllocator();
        var divByStn = topo.OfType<DiversionNode>().GroupBy(d => d.StationId).ToDictionary(g => g.Key, g => g.First());
        var measByStn = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key.StartsWith("STN_") && int.TryParse(kv.Key.AsSpan(4), out _)).GroupBy(kv => int.Parse(kv.Key.AsSpan(4))).ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        var nfByStn = new Dictionary<int, double>(); var insByStn = new Dictionary<int, double>();
        var brRouted = network.Edges.Select(e => e.EdgeId).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, _ => 0.0, StringComparer.OrdinalIgnoreCase);
        double resAcc = 0.0;

        int ResolveIdx(string nodeId, int fbReach)
        {
            var cur = network.GetNode(nodeId);
            while (cur is not null && IsCanal(cur)) { var up = cur.IncomingEdges.FirstOrDefault()?.FromNode; if (up is null || ReferenceEquals(up, cur)) break; cur = up; }
            if (cur is not null && primaryOut.TryGetValue(cur.NodeId, out var pe) && edgeIdx.TryGetValue(pe.EdgeId, out int idx)) return (lossNodes[idx].RemainingNaturalInflowCfs > 0.0 || !reachHeadEdgeIdx.TryGetValue(fbReach, out int fbIdx)) ? idx : fbIdx;
            return reachHeadEdgeIdx.TryGetValue(fbReach, out int rIdx) ? rIdx : (lossNodes.Count > 0 ? 0 : -1);
        }

        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            foreach (var wr in grp)
            {
                if (!wr.IsActiveOnDate(currentDate)) continue;
                double cap = GetRemainingSeasonalCapAf(wr, cumulativeRightVolumeAf); if (cap <= 0.0 || lossNodes.Count == 0) continue;
                int pStn = ParseStationFromOwner(wr.OwnerName); double remR = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, cap);
                if (wr.IsStorageRight) { var resDef = basin?.Reservoirs.FirstOrDefault(r => r.PriorityTier == wr.RightTypeCode) ?? basin?.Reservoirs.FirstOrDefault(); int storReach = reachHeadEdgeIdx.ContainsKey(wr.ReachIndex) ? wr.ReachIndex : (resDef?.ReachIndex ?? wr.ReachIndex); string resNodeId = topo.OfType<ReservoirNode>().FirstOrDefault(r => r.ReservoirTier == wr.RightTypeCode)?.NodeId ?? ""; int idx = ResolveIdx(resNodeId, storReach); if (idx >= 0) { double t = alloc.AllocatePriorityDiversion(lossNodes, idx, remR); if (t > 0) { resAcc += t; RecordSeasonalUsage(wr, t, cumulativeRightVolumeAf); } } }
                else if (wr.IsInstreamFlowRight && pStn > 0) { int idx = ResolveIdx(divByStn.TryGetValue(pStn, out var dn) ? dn.NodeId : "", wr.ReachIndex); if (idx >= 0) { double sat = Math.Min(remR, alloc.GetMaxAllocatableNaturalFlow(lossNodes, idx)); if (sat > 0) { insByStn[pStn] = insByStn.GetValueOrDefault(pStn) + sat; RecordSeasonalUsage(wr, sat, cumulativeRightVolumeAf); } } }
                else if (pStn > 0)
                {
                    foreach (int s in CombinedWaterRightResolver.ResolveAuthorizedStations(pStn, (IReadOnlyList<CombinedGroupMember>?)basin?.CombinedGroups ?? Array.Empty<CombinedGroupMember>()))
                    {
                        if (remR <= 0.0) break;
                        int idx = ResolveIdx(divByStn.TryGetValue(s, out var dn) ? dn.NodeId : "", wr.ReachIndex); if (idx < 0) continue;
                        double t = alloc.AllocatePriorityDiversion(lossNodes, idx, Math.Min(remR, Math.Max(0.0, measByStn.GetValueOrDefault(s, 0.0) - nfByStn.GetValueOrDefault(s))));
                        if (t > 0) { nfByStn[s] = nfByStn.GetValueOrDefault(s) + t; remR -= t; RecordSeasonalUsage(wr, t, cumulativeRightVolumeAf); if (divByStn.TryGetValue(s, out var dNode)) { var vis = new HashSet<string> { dNode.NodeId }; var q = new Queue<RiverNode>(); q.Enqueue(dNode); while (q.Count > 0) { var c = q.Dequeue(); foreach (var inc in c.IncomingEdges) { if (brRouted.ContainsKey(inc.EdgeId)) brRouted[inc.EdgeId] += t; if (IsCanal(inc.FromNode) && vis.Add(inc.FromNode.NodeId)) q.Enqueue(inc.FromNode); } } var rVis = new HashSet<string> { dNode.NodeId }; var rq = new Queue<(RiverNode N, double Eff)>(); rq.Enqueue((dNode, 1.0)); while (rq.Count > 0) { var (c, ef) = rq.Dequeue(); foreach (var outE in c.OutgoingEdges) { if (outE.LagDays > 0) continue; double ne = ef * Math.Clamp(outE.ConveyanceEfficiency, 0.0, 1.0); if (outE.IsReturnFlowPath || !IsCanal(outE.ToNode)) { double rf = outE.ReturnFraction > 0.0 ? Math.Clamp(outE.ReturnFraction, 0.0, 1.0) : 1.0; double retAf = t * ne * rf; if (!IsCanal(outE.ToNode) && retAf > 0.0) { if (brRouted.ContainsKey(outE.EdgeId)) brRouted[outE.EdgeId] += retAf; int rIdx = ResolveIdx(outE.ToNode.NodeId, wr.ReachIndex); if (rIdx >= 0) alloc.CreditReturnFlow(lossNodes, rIdx, retAf); } } else if (IsCanal(outE.ToNode) && rVis.Add(outE.ToNode.NodeId)) rq.Enqueue((outE.ToNode, ne)); } } } }
                    }
                }
            }
        }

        var nfLoss = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var stLoss = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var ln in lossNodes) { brRouted[ln.ReachId] = ln.RemainingNaturalOutflowCfs; nfLoss[ln.ReachId] = ln.NaturalFlowLossCfs; stLoss[ln.ReachId] = ln.StoredFlowLossCfs; }
        return new NaturalFlowAllocationResult(nfByStn, resAcc, lossNodes.Count > 0 ? lossNodes[^1].RemainingNaturalOutflowCfs : 0.0, brRouted, insByStn, nfLoss, stLoss);
    }
    /// <summary>Allocates natural flow across legacy numbered reaches while partitioning conveyance losses proportionally between natural and stored water.</summary>
    private static NaturalFlowAllocationResult AllocateProportionalReachLoss(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> reachGains, int maxReach, DateOnly? currentDate, Dictionary<string, double>? cumulativeRightVolumeAf, BasinConfiguration? basin)
    {
        var obsByReach = obsList.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.First());
        var nodes = new List<ReachLossNode>(maxReach);
        double runNat = 0.0;
        for (int r = 1; r <= maxReach; r++)
        {
            double g = reachGains.GetValueOrDefault(r);
            obsByReach.TryGetValue(r, out var obs);
            double inAf = obs is not null ? Math.Max(obs.UpstreamGageAf + obs.ReturnFlowsAf, Math.Max(0.0, runNat + Math.Max(0.0, g))) : Math.Max(0.0, runNat + Math.Max(0.0, g));
            double outAf = obs is not null ? obs.DownstreamGageAf : Math.Max(0.0, inAf + g);
            var n = new ReachLossNode { ReachId = $"R{r}", Index = r - 1, DownstreamReachIndex = r < maxReach ? r : -1, TotalInflowCfs = inAf, TotalOutflowCfs = outAf, NetGainLossCfs = g, InitialNaturalInflowCfs = runNat + Math.Max(0.0, g) };
            n.Initialize(); nodes.Add(n); runNat = n.RemainingNaturalOutflowCfs;
        }
        var alloc = new ProportionalReachLossAllocator();
        var nfByStn = new Dictionary<int, double>(); var insByStn = new Dictionary<int, double>(); double resAcc = 0.0;
        foreach (var grp in rights.GroupBy(r => r.PriorityDate).OrderBy(g => g.Key))
        {
            foreach (var wr in grp)
            {
                if (!wr.IsActiveOnDate(currentDate)) continue;
                double cap = GetRemainingSeasonalCapAf(wr, cumulativeRightVolumeAf); if (cap <= 0.0) continue;
                int idx = Math.Clamp(wr.ReachIndex, 1, maxReach) - 1;
                double maxAf = Math.Min(wr.MaxRateCfs * LegacyFortranParser.CfsToAf, cap);
                if (wr.IsStorageRight) { double t = alloc.AllocatePriorityDiversion(nodes, idx, maxAf); if (t > 0) { resAcc += t; RecordSeasonalUsage(wr, t, cumulativeRightVolumeAf); } }
                else if (wr.IsInstreamFlowRight) { int s = ParseStationFromOwner(wr.OwnerName); double sat = Math.Min(maxAf, alloc.GetMaxAllocatableNaturalFlow(nodes, idx)); if (sat > 0 && s > 0) { insByStn[s] = insByStn.GetValueOrDefault(s) + sat; RecordSeasonalUsage(wr, sat, cumulativeRightVolumeAf); } }
                else if (wr.OwnerName.StartsWith("STN_"))
                {
                    int pStn = ParseStationFromOwner(wr.OwnerName); double rem = maxAf;
                    foreach (int s in CombinedWaterRightResolver.ResolveAuthorizedStations(pStn, (IReadOnlyList<CombinedGroupMember>?)basin?.CombinedGroups ?? Array.Empty<CombinedGroupMember>()))
                    {
                        if (rem <= 0.0) break;
                        double req = obsList.SelectMany(o => o.MeasuredDiversionsAf).Where(kv => kv.Key == $"STN_{s}").Sum(kv => kv.Value);
                        int sIdx = Math.Clamp(basin?.StationToReach.GetValueOrDefault(s, wr.ReachIndex) ?? wr.ReachIndex, 1, maxReach) - 1;
                        double t = alloc.AllocatePriorityDiversion(nodes, sIdx, Math.Min(rem, Math.Max(0.0, req - nfByStn.GetValueOrDefault(s))));
                        if (t > 0) { nfByStn[s] = nfByStn.GetValueOrDefault(s) + t; rem -= t; RecordSeasonalUsage(wr, t, cumulativeRightVolumeAf); }
                    }
                }
            }
        }
        return new NaturalFlowAllocationResult(nfByStn, resAcc, nodes.Count > 0 ? nodes[^1].RemainingNaturalOutflowCfs : 0.0, null, insByStn, nodes.ToDictionary(n => n.ReachId, n => n.NaturalFlowLossCfs), nodes.ToDictionary(n => n.ReachId, n => n.StoredFlowLossCfs));
    }
    internal static int ParseStationFromOwner(string ownerName) => (ownerName.StartsWith("STN_") && int.TryParse(ownerName.AsSpan(4), out int stn)) ? stn : 0;
    /// <summary>Seasonal volume cap: the right's SVL, further limited by MaxVolumeAf only for reservoir storage rights (RST). Diversion rights
    /// treat MaxVolumeAf &lt;= 0 as "no volume limit", so it must not cap them.</summary>
    private static double SeasonalCapAf(WaterRight wr) => wr.IsStorageRight && wr.MaxVolumeAf > 0.0 ? Math.Min(wr.SeasonalVolumeLimitAf, wr.MaxVolumeAf) : wr.SeasonalVolumeLimitAf;
    internal static double RemainingSeasonalCapAf(WaterRight wr, IReadOnlyDictionary<string, double>? cum) => GetRemainingSeasonalCapAf(wr, cum is null ? null : new Dictionary<string, double>(cum));
    internal static string? SeasonalCapKey(WaterRight wr) => double.IsPositiveInfinity(SeasonalCapAf(wr)) ? null : (wr.IsStorageRight && wr.RightTypeCode > 0) ? $"RES_JR_{wr.RightTypeCode}" : wr.RightId;
    private static double GetRemainingSeasonalCapAf(WaterRight wr, Dictionary<string, double>? cum) { double cap = SeasonalCapAf(wr); string key = (wr.IsStorageRight && wr.RightTypeCode > 0) ? $"RES_JR_{wr.RightTypeCode}" : wr.RightId; return double.IsPositiveInfinity(cap) ? double.PositiveInfinity : Math.Max(0.0, cap - (cum?.GetValueOrDefault(key, 0.0) ?? 0.0)); }
    private static void RecordSeasonalUsage(WaterRight wr, double takeAf, Dictionary<string, double>? cum) { if (cum is null) return; double cap = SeasonalCapAf(wr); if (!double.IsPositiveInfinity(cap)) { string key = (wr.IsStorageRight && wr.RightTypeCode > 0) ? $"RES_JR_{wr.RightTypeCode}" : wr.RightId; cum[key] = cum.GetValueOrDefault(key) + takeAf; } }

    /// <summary>The allocator's main river path out of every node: the outflow that does not end in a dead-end spur, preferring mainstem
    /// (subtype 1) over other edges, then an outflow that still reaches a real (non-sink) gage, then name and edge id. Water routes along
    /// these edges; a branch that is not on them is handled like a canal (demand-driven).</summary>
    public static Dictionary<string, RiverEdge> PrimaryOutEdges(IReadOnlyList<RiverNode> topo)
    {
        static bool IsSinkOrCanalLabel(RiverNode n) => n.Name.Contains("Sink", StringComparison.OrdinalIgnoreCase) || n.Name.StartsWith("Diversion", StringComparison.OrdinalIgnoreCase);
        var canReachGage = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var q = new Queue<RiverNode>();
        foreach (var g in topo.Where(n => n is StreamGageNode && !IsSinkOrCanalLabel(n))) { canReachGage.Add(g.NodeId); q.Enqueue(g); }
        while (q.Count > 0) foreach (var e in q.Dequeue().IncomingEdges) if (canReachGage.Add(e.FromNode.NodeId)) q.Enqueue(e.FromNode);
        bool IsTerminalSpur(RiverNode n) => (n is DiversionNode || IsSinkOrCanalLabel(n)) && !canReachGage.Contains(n.NodeId);
        var primary = new Dictionary<string, RiverEdge>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topo)
        {
            // the main channel is the outflow that still reaches a real (non-sink) gage; a canal path typed as mainstem that ends in a
            // sink must not win the tie (Boise: Riverside/Dixie below Middleton took the river from Notus and Parma by edge-id order)
            var mainOut = node.OutgoingEdges
                .Where(e => !IsTerminalSpur(e.ToNode))
                .OrderBy(e => e.IsReturnFlowPath ? 2 : (e.ReachSubtype == 1 ? 0 : 1)).ThenBy(e => canReachGage.Contains(e.ToNode.NodeId) ? 0 : 1)
                .ThenBy(e => e.ToNode.Name.StartsWith("BranchDiversion", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(e => e.EdgeId, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (mainOut is not null) primary[node.NodeId] = mainOut;
        }
        return primary;
    }

    /// <summary>Iteratively solves daily natural-flow allocation and lagged return-flow feedback until station allocations converge within <paramref name="toleranceAf"/>.</summary>
    public static NaturalFlowAllocationResult AllocateIterative(IEnumerable<WaterRight> rights, IEnumerable<DailyReachObservation> obsList, Dictionary<int, double> baseReachGains, ReturnFlowCalculator? returnCalc, int maxReach, double toleranceAf = 0.05, int maxIterations = 25, RiverNetwork? network = null, DateOnly? currentDate = null, Dictionary<string, double>? cumulativeRightVolumeAf = null, BasinConfiguration? basin = null, ReachLossAllocationMode reachLossMode = ReachLossAllocationMode.NaturalFlowWriteOff)
    {
        var rList = rights.ToList(); var oArr = obsList.ToList();
        var baseSnap = cumulativeRightVolumeAf is not null ? new Dictionary<string, double>(cumulativeRightVolumeAf) : null;
        var iterCum = baseSnap is not null ? new Dictionary<string, double>(baseSnap) : null;
        var latest = AllocateDailyNaturalFlow(rList, oArr, new Dictionary<int, double>(baseReachGains), maxReach, network, currentDate, iterCum, basin, reachLossMode);
        if (returnCalc is null) { if (cumulativeRightVolumeAf is not null && iterCum is not null) foreach (var (k, v) in iterCum) cumulativeRightVolumeAf[k] = v; return latest; }
        for (int iter = 1; iter < maxIterations; iter++)
        {
            iterCum = baseSnap is not null ? new Dictionary<string, double>(baseSnap) : null;
            var updRet = returnCalc.ComputeDailyReturnFlows(oArr);
            var nextGains = new Dictionary<int, double>(baseReachGains);
            foreach (var o in oArr) nextGains[o.ReachIndex] = Math.Max(0.0, baseReachGains.GetValueOrDefault(o.ReachIndex) + updRet.GetValueOrDefault(o.ReachIndex, o.ReturnFlowsAf) - o.ReturnFlowsAf);
            var next = AllocateDailyNaturalFlow(rList, oArr, nextGains, maxReach, network, currentDate, iterCum, basin, reachLossMode);
            if (next.AllocatedByStationAf.Keys.Union(latest.AllocatedByStationAf.Keys).Select(k => Math.Abs(next.AllocatedByStationAf.GetValueOrDefault(k) - latest.AllocatedByStationAf.GetValueOrDefault(k))).DefaultIfEmpty(0.0).Max() <= toleranceAf) { latest = next; break; }
            latest = next;
        }
        if (cumulativeRightVolumeAf is not null && iterCum is not null) foreach (var (k, v) in iterCum) cumulativeRightVolumeAf[k] = v;
        return latest;
    }
}


























