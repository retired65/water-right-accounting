namespace Idwr.WaterAccounting.Core;

/// <summary>
/// Calculated total flow at every network node for one day (network mode, outlet time), for charts and reports. Allocation does not
/// need it: rights are allocated from reach gains and natural flow on the graph. This fills in flow at unmeasured points by mass balance:
/// <list type="bullet">
/// <item>a reach-end gage takes its measured flow (anchor); a headwater inflow gage takes the reach's measured inflow;</item>
/// <item>each reach's gain or loss (outflow - inflow + diversions - returns + storage change) enters at its upstream gage, as the
/// allocator places it, so the routed flow arriving at the reach-end gage equals the measurement;</item>
/// <item>a diversion removes its measured amount; a diversion with a canal edge sends it down the canal;</item>
/// <item>a headgate stub or canal carries the diversions below it, and so does a branch that never reaches a reach outlet (e.g. Sand
/// Creek, which ends in sinks: GAGE_13053510 = DIV_13058510 + DIV_13058515); true river forks split the rest evenly;</item>
/// <item>a reservoir node passes its inflow less the reach's storage change.</item>
/// <item>a branch (canal edges) draws its measured flow where it has a gage (e.g. Dry Bed 13038000), else the diversions on the branch
/// itself, stopping where it rejoins a stream; the gain along a branch is zero between measured points and closes at each gage
/// (user, 2026-12-17). Physical flows add up at every split; the allocation never changes them.</item>
/// </list>
/// The value reported for a node is the flow arriving at it (before its own diversion), or the measurement at an anchored gage.
/// </summary>
public static class NodeFlowRouter
{
    public static Dictionary<string, double> Route(BasinConfiguration basin, RiverNetwork net, IReadOnlyList<DailyReachObservation> obs)
    {
        int A(int s) => basin.GageAliases.TryGetValue(s, out int a) ? a : s;
        int? Stn(RiverNode n) => n switch
        {
            StreamGageNode g => A(g.GageId), HeadwaterInflowNode h => A(h.GageId), DiversionNode d when d.StationId > 0 => d.StationId,
            ConfluenceNode c when c.StationId > 0 => A(c.StationId), ReturnFlowInflowNode rf when rf.StationId > 0 => A(rf.StationId), _ => null
        };
        static bool IsCanal(RiverEdge e) => e.ReachSubtype is 3 or 4 || e.IsReturnFlowPath;

        var byReach = obs.GroupBy(o => o.ReachIndex).ToDictionary(g => g.Key, g => g.First());
        var div = new Dictionary<int, double>();
        foreach (var (k, v) in obs.SelectMany(o => o.MeasuredDiversionsAf))
            if (k.StartsWith("STN_") && int.TryParse(k.AsSpan(4), out int s)) div[s] = div.GetValueOrDefault(s) + v;
        double D(RiverNode n) => n is DiversionNode d && d.StationId > 0 ? Math.Max(0.0, div.GetValueOrDefault(d.StationId)) : 0.0;
        var flowRec = new Dictionary<int, double>();
        foreach (var (k, v) in obs.SelectMany(o => o.MeasuredDiversionsAf))
            if (k.StartsWith("FLOW_") && int.TryParse(k.AsSpan(5), out int fs) && v > 0) flowRec[fs] = v;
        // a node on a branch: every edge into it is a canal edge
        bool OnBranch(RiverNode n) => n.IncomingEdges.Count > 0 && n.IncomingEdges.All(IsCanal);

        // topological order
        var nodes = net.Nodes.ToList();
        var indeg = nodes.ToDictionary(n => n.NodeId, n => n.IncomingEdges.Count, StringComparer.OrdinalIgnoreCase);
        var q = new Queue<RiverNode>(nodes.Where(n => n.IncomingEdges.Count == 0));
        var order = new List<RiverNode>(); var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (q.Count > 0)
        {
            var n = q.Dequeue();
            if (!placed.Add(n.NodeId)) continue;
            order.Add(n);
            foreach (var e in n.OutgoingEdges) if (--indeg[e.ToNode.NodeId] <= 0) q.Enqueue(e.ToNode);
        }
        order.AddRange(nodes.Where(n => !placed.Contains(n.NodeId)));   // any cycle: append
        var pos = order.Select((n, i) => (n.NodeId, i)).ToDictionary(t => t.NodeId, t => t.i, StringComparer.OrdinalIgnoreCase);

        // anchors (reach-end gages), gain injection (reach upstream gage), headwater inflows, reservoir storage change
        var anchor = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var inject = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var resDs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var byStn = nodes.Where(n => Stn(n) is not null).GroupBy(n => Stn(n)!.Value).ToDictionary(g => g.Key, g => g.OrderBy(n => pos[n.NodeId]).ToList());
        var endNodeOfReach = new Dictionary<int, RiverNode>();
        foreach (var rd in basin.Reaches)
            if (byStn.TryGetValue(rd.DownstreamGageStn, out var cands)) endNodeOfReach[rd.ReachIndex] = cands.Last();
        foreach (var rd in basin.Reaches)
        {
            if (!byReach.TryGetValue(rd.ReachIndex, out var o)) continue;
            if (endNodeOfReach.TryGetValue(rd.ReachIndex, out var en)) anchor[en.NodeId] = o.DownstreamGageAf;
            double reachDiv = o.MeasuredDiversionsAf.Where(kv => kv.Key.StartsWith("STN_")).Sum(kv => kv.Value);
            double gain = o.DownstreamGageAf - o.UpstreamGageAf + reachDiv - o.ReturnFlowsAf + o.DeltaReservoirStorageAf;
            var inGages = new List<int> { rd.UpstreamGageStn }; inGages.AddRange(rd.TributaryInflowStns ?? new List<int>());
            // the reach's upstream gage node: the first node with the upstream gage's station (else the first tributary gage found)
            var up = inGages.Select(g => byStn.TryGetValue(g, out var c) ? c.First() : null).FirstOrDefault(n => n is not null);
            if (up is not null) inject[up.NodeId] = inject.GetValueOrDefault(up.NodeId) + gain;
            // headwater inflow gages (no upstream reach ends there): measured inflow less what feeder reaches deliver
            double fed = basin.Reaches.Where(p => p.ReachIndex != rd.ReachIndex && inGages.Contains(p.DownstreamGageStn) && byReach.ContainsKey(p.ReachIndex))
                .Sum(p => byReach[p.ReachIndex].DownstreamGageAf);
            var heads = inGages.Where(g => !basin.Reaches.Any(p => p.DownstreamGageStn == g) && byStn.ContainsKey(g)).Select(g => byStn[g].First()).ToList();
            if (heads.Count > 0)
            {
                double share = Math.Max(0.0, o.UpstreamGageAf - fed) / heads.Count;
                foreach (var h in heads) anchor.TryAdd(h.NodeId, share);
            }
            if (rd.ReservoirStn is int rs)
                foreach (var rn in nodes.OfType<ReservoirNode>().Where(n => n.ReachIndex == rd.ReachIndex || n.NodeId.EndsWith(rs.ToString())))
                    resDs[rn.NodeId] = o.DeltaReservoirStorageAf;
        }

        // what each node's subtree draws (diversions below it, stopping at reach outlets) and whether it reaches an outlet
        var demand = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var reachesOutlet = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var endIds = endNodeOfReach.Values.Select(n => n.NodeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = order.Count - 1; i >= 0; i--)
        {
            var n = order[i];
            if (endIds.Contains(n.NodeId)) { demand[n.NodeId] = 0.0; reachesOutlet[n.NodeId] = true; continue; }
            bool onBranch = OnBranch(n);
            // a measured gage on a branch: the branch carries what it measures to here
            if (onBranch && Stn(n) is int gs && n is StreamGageNode or ConfluenceNode && flowRec.TryGetValue(gs, out double gq))
            {
                demand[n.NodeId] = gq; reachesOutlet[n.NodeId] = n.OutgoingEdges.Any(e => reachesOutlet.GetValueOrDefault(e.ToNode.NodeId)); continue;
            }
            // on a branch, what it draws stops where it rejoins a stream (a non-canal edge out of a branch node)
            // a canal edge into a river node (a branch rejoining a stream, e.g. the Dry Bed at WRA_14323) is branch outflow, not demand
            demand[n.NodeId] = D(n) + n.OutgoingEdges.Where(e => (!onBranch || IsCanal(e)) && !(IsCanal(e) && !OnBranch(e.ToNode)))
                                                    .Sum(e => demand.GetValueOrDefault(e.ToNode.NodeId));
            reachesOutlet[n.NodeId] = n.OutgoingEdges.Any(e => reachesOutlet.GetValueOrDefault(e.ToNode.NodeId));
        }

        // canal / stream exchanges: the two branch flows from the canal's head and gage records
        var forced = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in basin.CanalStreamExchanges)
        {
            double h = x.CanalHeadStations.Sum(s => div.GetValueOrDefault(s) + flowRec.GetValueOrDefault(s));
            if (x.HeadCapacityCfs is double cap) h = Math.Min(h, cap * LegacyFortranParser.CfsToAf);
            double dg = flowRec.GetValueOrDefault(x.CanalGageStation);
            bool meas = x.StreamToCanalGageStation is int sg && obs.SelectMany(o => o.MeasuredDiversionsAf).Any(kv => kv.Key == $"FLOW_{sg}");
            double inS = meas ? flowRec.GetValueOrDefault(x.StreamToCanalGageStation!.Value) : Math.Max(0.0, dg - h);
            forced[x.StreamToCanalEdge] = inS;
            // the canal's spill into the stream: what the head plus the stream's inflow leaves short of the Drop
            forced[x.CanalToStreamEdge] = Math.Max(0.0, h + inS - dg);
        }
        var edgeFlow = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        // branch gages anchor the flow at their node (the branch's gain or loss since the last measured point closes there)
        foreach (var n in nodes)
            if (!anchor.ContainsKey(n.NodeId) && OnBranch(n) && n is StreamGageNode or ConfluenceNode && Stn(n) is int bs && flowRec.TryGetValue(bs, out double bq))
                anchor[n.NodeId] = bq;
        foreach (var n in order)
        {
            double inflow = n.IncomingEdges.Sum(e => edgeFlow.GetValueOrDefault(e.EdgeId));
            double value = anchor.TryGetValue(n.NodeId, out double av) ? av : inflow;
            result[n.NodeId] = Math.Round(Math.Max(0.0, value), 1);
            double pool = value + inject.GetValueOrDefault(n.NodeId) - resDs.GetValueOrDefault(n.NodeId);
            var outs = n.OutgoingEdges;
            if (outs.Count == 0) continue;
            double own = Math.Min(Math.Max(0.0, pool), D(n));
            var canal = outs.Where(IsCanal).ToList();
            // the node's own diversion: down its canal if it has one, else it leaves the network here
            var take = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in outs.Where(e => forced.ContainsKey(e.EdgeId)))
            {
                double f = Math.Min(Math.Max(0.0, pool), forced[e.EdgeId]); take[e.EdgeId] = f; pool -= f;
            }
            outs = outs.Where(e => !forced.ContainsKey(e.EdgeId)).ToList();
            if (outs.Count == 0) { foreach (var (k, v) in take) edgeFlow[k] = v; continue; }
            // a headgate on the river sends its diversion down its canal; a diversion on a branch takes it out of the branch
            if (own > 0.0 && canal.Count > 0 && !OnBranch(n)) foreach (var e in canal) take[e.EdgeId] = own / canal.Count;
            pool -= own;
            // headgate stubs / canals not already fed, and branches that never reach an outlet: the diversions below them
            var drawEdges = outs.Where(e => !take.ContainsKey(e.EdgeId) && (IsCanal(e) || !reachesOutlet.GetValueOrDefault(e.ToNode.NodeId))).ToList();
            double want = drawEdges.Sum(e => demand.GetValueOrDefault(e.ToNode.NodeId));
            double give = Math.Min(Math.Max(0.0, pool), want);
            foreach (var e in drawEdges) take[e.EdgeId] = want > 0.0 ? give * demand.GetValueOrDefault(e.ToNode.NodeId) / want : 0.0;
            pool -= give;
            // the rest: river edges that reach an outlet. At a fork each first gets what the diversions below it take, and the surplus
            // stays in the main channel (mainstem edges; else split evenly), e.g. Willow Creek vs Sand Creek at DIV_14319
            var rest = outs.Where(e => !IsCanal(e) && reachesOutlet.GetValueOrDefault(e.ToNode.NodeId)).ToList();
            if (rest.Count > 1)
            {
                double rWant = rest.Sum(e => demand.GetValueOrDefault(e.ToNode.NodeId));
                double rGive = Math.Min(Math.Max(0.0, pool), rWant);
                foreach (var e in rest) take[e.EdgeId] = take.GetValueOrDefault(e.EdgeId) + (rWant > 0.0 ? rGive * demand.GetValueOrDefault(e.ToNode.NodeId) / rWant : 0.0);
                pool -= rGive;
                var main = rest.Where(e => e.ReachSubtype == 1).ToList();
                if (main.Count > 0) rest = main;
            }
            if (rest.Count == 0) rest = drawEdges.Count > 0 ? drawEdges : outs;
            foreach (var e in rest) take[e.EdgeId] = take.GetValueOrDefault(e.EdgeId) + Math.Max(0.0, pool) / rest.Count;
            foreach (var e in outs) edgeFlow[e.EdgeId] = Math.Max(0.0, take.GetValueOrDefault(e.EdgeId));
            foreach (var (k, v) in take) if (forced.ContainsKey(k)) edgeFlow[k] = v;
        }
        return result;
    }
}
