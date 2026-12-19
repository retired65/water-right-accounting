using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

/// <summary>
/// Network mode's gain reaches taken from the GIS graph instead of basin.json's reach list. A reach ends at every node on the river
/// whose station has flow records in the year's history (any node subtype, after <see cref="BasinConfiguration.GageAliases"/>); its
/// inflows are the nearest measured nodes upstream (the largest is the upstream gage, the rest tributary inflows); every other node
/// belongs to the reach of the first measured node downstream of it, and an off-reach headgate diversion (a dead-end branch) to the reach
/// of its junction. Stations that are not on the graph are placed through the offGraphGages callback (candidate gage stations in
/// downstream order, e.g. from the legacy reach of the diversion). Reaches are numbered in downstream (topological) order.
/// </summary>
public static class NetworkReachDeriver
{
    public sealed record Result(BasinConfiguration Basin, RiverNetwork Network, string Report);

    public static Result Derive(BasinConfiguration basin, RiverNetwork source, ISet<int> flowStations, ISet<int> diversionStations,
        IReadOnlyDictionary<int, double> meanFlowCfs, IEnumerable<int> accountingStations, Func<int, IEnumerable<int>>? offGraphGages = null,
        IReadOnlyDictionary<int, int>? legacyReachGages = null, Func<int, (int LagToOutlet, int AvgDays)?>? gageTiming = null, ISet<int>? exchangeStations = null)
    {
        var report = new StringBuilder();
        var alias = basin.GageAliases;
        int A(int s) => alias.TryGetValue(s, out int a) ? a : s;

        // ---- rebuild the graph: station numbers through the aliases; a "gage" node whose station is measured only as a diversion becomes a
        //      diversion node; a measured confluence becomes a gage node (gains are injected at gage and headwater nodes)
        var net = new RiverNetwork();
        int asDiversion = 0, asJunction = 0;
        var hasInflow = new HashSet<string>(source.Edges.Select(e => e.ToNode.NodeId), StringComparer.OrdinalIgnoreCase);
        foreach (var n in source.Nodes)
        {
            RiverNode m = n switch
            {
                StreamGageNode g when !flowStations.Contains(A(g.GageId)) && diversionStations.Contains(A(g.GageId)) =>
                    Count(ref asDiversion, new DiversionNode { NodeId = g.NodeId, Name = g.Name, ReachIndex = g.ReachIndex, StationId = A(g.GageId), X = g.X, Y = g.Y }),
                StreamGageNode g => new StreamGageNode { NodeId = g.NodeId, Name = g.Name, ReachIndex = g.ReachIndex, GageId = A(g.GageId), IsOutlet = g.IsOutlet, X = g.X, Y = g.Y },
                // a "headwater" with reaches flowing into it is a junction (river turnouts written as subtype 1 by an older Tool #6)
                HeadwaterInflowNode h when hasInflow.Contains(h.NodeId) && !flowStations.Contains(A(h.GageId)) =>
                    Count(ref asJunction, new ConfluenceNode { NodeId = h.NodeId, Name = h.Name, ReachIndex = h.ReachIndex, StationId = h.GageId, X = h.X, Y = h.Y }),
                HeadwaterInflowNode h => new HeadwaterInflowNode { NodeId = h.NodeId, Name = h.Name, ReachIndex = h.ReachIndex, GageId = A(h.GageId), X = h.X, Y = h.Y },
                DiversionNode d => new DiversionNode { NodeId = d.NodeId, Name = d.Name, ReachIndex = d.ReachIndex, StationId = A(d.StationId), X = d.X, Y = d.Y, UnmeasuredMode = d.UnmeasuredMode, IndexStationId = d.IndexStationId, IndexMultiplier = d.IndexMultiplier },
                _ => n.GetType() == typeof(ReservoirNode) ? new ReservoirNode { NodeId = n.NodeId, Name = n.Name, ReachIndex = n.ReachIndex, CapacityAf = ((ReservoirNode)n).CapacityAf, ReservoirTier = ((ReservoirNode)n).ReservoirTier, X = n.X, Y = n.Y }
                   : n is ReturnFlowInflowNode r ? new ReturnFlowInflowNode { NodeId = r.NodeId, Name = r.Name, ReachIndex = r.ReachIndex, StationId = r.StationId, SourceStationId = r.SourceStationId, ReturnFraction = r.ReturnFraction, ReachSubtype = r.ReachSubtype, ReturnLagDays = r.ReturnLagDays, X = r.X, Y = r.Y }
                   : new ConfluenceNode { NodeId = n.NodeId, Name = n.Name, ReachIndex = n.ReachIndex, StationId = (n as ConfluenceNode)?.StationId ?? 0, X = n.X, Y = n.Y }
            };
            net.AddNode(m);
        }
        foreach (var e in source.Edges)
            net.Connect(e.FromNode.NodeId, e.ToNode.NodeId, e.LagDays, e.ConveyanceEfficiency, e.IsReturnFlowPath, e.ReturnFraction, e.ReachSubtype, e.EdgeId);
        if (asJunction > 0) report.AppendLine($"  {asJunction} HeadwaterInflow nodes with reaches flowing into them treated as junctions");
        if (asDiversion > 0) report.AppendLine($"  {asDiversion} StreamGage nodes whose station has only diversion records treated as diversions");

        var topo = net.GetTopologicalOrder();
        var topoIndex = topo.Select((n, i) => (n, i)).ToDictionary(t => t.n.NodeId, t => t.i, StringComparer.OrdinalIgnoreCase);
        int? Stn(RiverNode n) => n switch { StreamGageNode g => g.GageId, HeadwaterInflowNode h => h.GageId, DiversionNode d => d.StationId, ReservoirNode => ResStn(n) is int rs0 ? A(rs0) : null, ConfluenceNode c when c.StationId > 0 => A(c.StationId), ReturnFlowInflowNode rf when rf.StationId > 0 => A(rf.StationId), _ => null };
        // canal edges: headgate stubs and canal paths (BranchDiversionChannel, 3) and return-flow paths (4); river edges are mainstem (1) and tributary (2)
        static bool IsCanal(RiverEdge e) => e.ReachSubtype is 3 or 4 || e.IsReturnFlowPath;

        // ---- canal deliveries: a rule that names only its head canal gets its delivery gages from the graph - following the canal from the
        //      head, the last flow-measured node before the canal enters a river (WD01 Crosscut end 13050018, Eagle Rock end 13037977)
        var deliveries = basin.CanalDeliveries.Select(c => new CanalDeliveryRule { Mode = c.Mode, HeadStation = c.HeadStation, DeliveredAt = c.DeliveredAt.ToList(),
            BranchedAboveGage = c.BranchedAboveGage, Receivers = c.Receivers.ToList(), Note = c.Note }).ToList();
        foreach (var c in deliveries.Where(c => c.DeliveredAt.Count == 0 && c.HeadStation > 0))
        {
            foreach (var head in topo.Where(n => n is DiversionNode && Stn(n) == c.HeadStation))
            {
                var st = new Stack<(RiverNode N, RiverNode? Meas)>(); var seenD = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in head.OutgoingEdges.Where(IsCanal)) st.Push((e.ToNode, null));
                while (st.Count > 0)
                {
                    var (x, lm) = st.Pop();
                    if (!seenD.Add(x.NodeId)) continue;
                    var meas = Stn(x) is int sx && flowStations.Contains(sx) ? x : lm;
                    if (x.IncomingEdges.Any(e => !IsCanal(e)) || x.OutgoingEdges.Any(e => !IsCanal(e)))
                    {
                        if (meas is not null && !c.DeliveredAt.Contains(Stn(meas)!.Value)) c.DeliveredAt.Add(Stn(meas)!.Value);
                        continue;
                    }
                    foreach (var e in x.OutgoingEdges) st.Push((e.ToNode, meas));
                }
            }
            report.AppendLine($"  canal delivery from {c.HeadStation} ({c.Mode}): delivered at {(c.DeliveredAt.Count > 0 ? string.Join(", ", c.DeliveredAt) : "none found")} (from the graph)");
        }
        // one reach end per measured station: when several nodes carry it (a gage node and a WRA node at the same site), the most downstream
        var measuredNode = topo.Where(n => n is StreamGageNode or HeadwaterInflowNode && Stn(n) is int s && flowStations.Contains(s))
            .GroupBy(n => Stn(n)!.Value).ToDictionary(g => g.Key, g => g.MaxBy(n => topoIndex[n.NodeId])!.NodeId);
        foreach (var g in topo.Where(n => n is StreamGageNode or HeadwaterInflowNode && Stn(n) is int s && measuredNode.TryGetValue(s, out var keep) && keep != n.NodeId))
            report.AppendLine($"  {g.NodeId} ({Name(g)}) shares station {Stn(g)} with {measuredNode[Stn(g)!.Value]}; the downstream node ends the reach");
        // a measured node ends a river reach only if water passing it reaches the basin outlet (the most downstream measured node); a gage on
        // a canal that leaves the river (e.g. a canal "below drop" measurement) is a canal measurement and stays a plain node
        var outletNode = topo.Where(n => n is StreamGageNode or HeadwaterInflowNode && Stn(n) is int s && measuredNode.TryGetValue(s, out var k) && k == n.NodeId).MaxBy(n => topoIndex[n.NodeId]);
        var drains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (outletNode is not null)
        {
            var q = new Queue<RiverNode>(); q.Enqueue(outletNode); drains.Add(outletNode.NodeId);
            while (q.Count > 0) foreach (var e in q.Dequeue().IncomingEdges) if (drains.Add(e.FromNode.NodeId)) q.Enqueue(e.FromNode);
        }
        foreach (var (st, id) in measuredNode.Where(kv => !drains.Contains(kv.Value)).ToList())
        {
            report.AppendLine($"  {id} ({Name(net.GetNode(id)!)}, {st}) does not drain to the outlet: a canal measurement, not a reach end");
            measuredNode.Remove(st);
        }
        // a gage reached only through canal edges measures canal flow, not the river (e.g. the Crosscut middle and end gages)
        foreach (var (st, id) in measuredNode.ToList())
        {
            var mn = net.GetNode(id)!;
            if (mn.IncomingEdges.Count > 0 && mn.IncomingEdges.All(IsCanal))
            {
                report.AppendLine($"  {id} ({Name(mn)}, {st}) is reached only by canal edges: a canal measurement, not a reach end");
                measuredNode.Remove(st);
            }
        }
        bool IsMeasured(RiverNode n) => n is StreamGageNode or HeadwaterInflowNode && Stn(n) is int s && measuredNode.TryGetValue(s, out var keep) && keep == n.NodeId;

        // ---- first measured node downstream of each node (river paths first: a dead-end headgate branch never reaches one)
        var endOf = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (int i = topo.Count - 1; i >= 0; i--)
        {
            var n = topo[i];
            string? best = null; int bestIdx = int.MaxValue;
            foreach (var e in n.OutgoingEdges.Where(e => !IsCanal(e)))   // reaches follow the river; canal water rejoins as a canal inflow
            {
                string? cand = IsMeasured(e.ToNode) ? e.ToNode.NodeId : endOf.GetValueOrDefault(e.ToNode.NodeId);
                if (cand is not null && topoIndex[cand] < bestIdx) { best = cand; bestIdx = topoIndex[cand]; }
            }
            endOf[n.NodeId] = best;
        }
        var riverFed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in topo)
            if (n.IncomingEdges.Count == 0 || n.IncomingEdges.Any(e => !IsCanal(e) && riverFed.Contains(e.FromNode.NodeId))) riverFed.Add(n.NodeId);
        var ends = topo.Where(IsMeasured).ToList();
        var outlet = ends.LastOrDefault(e => endOf[e.NodeId] is null);
        string? ReachEnd(RiverNode n)
        {
            if (IsMeasured(n)) return n.NodeId;
            if (endOf[n.NodeId] is string s) return s;
            // dead-end headgate branch: the reach of the node it branches from, preferring a river-fed source (reachable from a
            // headwater without canal edges) so a channel fed both by a stream and by a canal delivery takes the stream's reach
            // (WD01 Progressive Sand Creek: Willow Creek's Sand Creek, not the Reservation Canal delivery from below Shelley)
            foreach (var e in n.IncomingEdges.OrderBy(e => IsCanal(e) ? 2 : riverFed.Contains(e.FromNode.NodeId) ? 0 : 1))
                if (ReachEnd(e.FromNode) is string p) return p;
            return outlet?.NodeId;
        }

        // ---- forks: where the river splits into branches that each pass a gage, the branch gage with no measured inflow of its own whose
        //      water goes on to the same gage as the main branch is a second outlet of the reach above the split (SNKWRAPC reach 19 ends at
        //      the South Fork Teton gage plus the North Fork gage): its flow is part of that reach's outflow, its nodes are in that reach
        var coEndOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in topo)
        {
            var branchEnds = x.OutgoingEdges.Where(e => !IsCanal(e)).Select(e => IsMeasured(e.ToNode) ? e.ToNode.NodeId : endOf.GetValueOrDefault(e.ToNode.NodeId))
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (branchEnds.Count < 2 || endOf[x.NodeId] is not string main || coEndOf.ContainsKey(main)) continue;
            foreach (var c in branchEnds)
                if (!string.Equals(c, main, StringComparison.OrdinalIgnoreCase) && !coEndOf.ContainsKey(c)
                    && !ends.Any(u => string.Equals(endOf[u.NodeId], c, StringComparison.OrdinalIgnoreCase))
                    && endOf[c] is string dc && string.Equals(dc, endOf[main], StringComparison.OrdinalIgnoreCase))
                {
                    coEndOf[c] = main;
                    report.AppendLine($"  fork at {x.NodeId}: {Name(net.GetNode(c)!)} ({Stn(net.GetNode(c)!)}) is a second outlet of the reach ending at {Name(net.GetNode(main)!)} ({Stn(net.GetNode(main)!)})");
                }
        }
        string MainEnd(string id) => coEndOf.GetValueOrDefault(id, id);

        // ---- reaches in topological order
        var reachOfEnd = ends.Where(n => !coEndOf.ContainsKey(n.NodeId)).Select((n, i) => (n, i + 1)).ToDictionary(t => t.n.NodeId, t => t.Item2, StringComparer.OrdinalIgnoreCase);
        foreach (var (c, m) in coEndOf) reachOfEnd[c] = reachOfEnd[m];
        var members = topo.GroupBy(n => ReachEnd(n) is string re0 ? MainEnd(re0) : "").Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var reaches = new List<ReachDefinition>();
        var stnToReach = new Dictionary<int, int>();
        var resInReach = new Dictionary<int, int>();
        foreach (var end in ends.Where(n => !coEndOf.ContainsKey(n.NodeId)))
        {
            int r = reachOfEnd[end.NodeId];
            var inflowGages = ends.Where(u => u.NodeId != end.NodeId && endOf[u.NodeId] == end.NodeId).Select(u => Stn(u)!.Value)
                .OrderByDescending(s => meanFlowCfs.GetValueOrDefault(s)).ToList();
            var nodes = members.GetValueOrDefault(end.NodeId) ?? new List<RiverNode>();
            int? res = nodes.Where(n => n is ReservoirNode).Select(Stn).FirstOrDefault(s => s is not null);
            if (nodes.Count(n => n is ReservoirNode) > 1) report.AppendLine($"  reach {r} ({Name(end)}) holds {nodes.Count(n => n is ReservoirNode)} reservoirs; gain injected at the first");
            // no measured inflow: inject the reach gain at its farthest headwater so every diversion in the reach sees it
            int up = inflowGages.Count > 0 ? inflowGages[0] : nodes.OfType<HeadwaterInflowNode>().OrderBy(h => topoIndex[h.NodeId]).Select(h => h.GageId).FirstOrDefault();
            var coOut = coEndOf.Where(kv => string.Equals(kv.Value, end.NodeId, StringComparison.OrdinalIgnoreCase)).Select(kv => Stn(net.GetNode(kv.Key)!)!.Value).ToList();
            reaches.Add(new ReachDefinition(r, $"Reach_{r}_{Name(end)}", up, Stn(end)!.Value, inflowGages.Skip(1).ToList(), res, 0, CoOutflowStns: coOut.Count > 0 ? coOut : null));
            foreach (var n in nodes)
                if (n != end && Stn(n) is int s && s > 0 && !flowStations.Contains(s)) stnToReach.TryAdd(s, r);
            if (res is int rs) resInReach[rs] = r;
        }

        // ---- measured canal ends: a measured node fed by a canal edge that is not a reach end; it delivers into the reach where its canal
        //      rejoins a river edge (itself, when the measurement is at the junction), unless another canal measurement lies further down
        var reachIdx = reaches.ToDictionary(x => x.ReachIndex, x => reaches.IndexOf(x));
        bool IsCanalMeasure(RiverNode n) => Stn(n) is int s && flowStations.Contains(s) && !IsMeasured(n) && n.IncomingEdges.Any(IsCanal);
        int canalIn = 0;
        var channels = new List<ComputedCanalReturn>();
        var configuredHeads = basin.CanalChannels.Select(c => A(c.HeadGage)).ToHashSet();
        foreach (var cm in topo.Where(IsCanalMeasure))
        {
            // a canal gage with recorded diversions below it before its canal rejoins a river is the head of a canal channel (WD01 Dry Bed,
            // SNKWRAPC 23-1 DBC): what those diversions do not take returns at the rejoin. Found from the graph; basin.json CanalChannels
            // entries are still honoured.
            // a gage with a canal edge straight back to a river measures a spill or canal end (Great Western spillway), not a channel head
            bool directReturn = cm.OutgoingEdges.Where(IsCanal).Any(e => e.ToNode.OutgoingEdges.Any(x => !IsCanal(x)) || IsMeasured(e.ToNode));
            if (!directReturn && !configuredHeads.Contains(Stn(cm)!.Value))
            {
                var chDivs = new List<int>(); RiverNode? chRejoin = null;
                var cs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var cq = new Queue<RiverNode>();
                foreach (var e in cm.OutgoingEdges.Where(IsCanal)) cq.Enqueue(e.ToNode);
                while (cq.Count > 0)
                {
                    var x = cq.Dequeue();
                    if (!cs.Add(x.NodeId)) continue;
                    if (x.OutgoingEdges.Any(e => !IsCanal(e)) || IsMeasured(x)) { chRejoin ??= x; continue; }
                    if (x is DiversionNode cdv && cdv.StationId > 0 && diversionStations.Contains(cdv.StationId)) chDivs.Add(cdv.StationId);
                    foreach (var e in x.OutgoingEdges) cq.Enqueue(e.ToNode);
                }
                if (chDivs.Count > 0 && chRejoin is not null)
                {
                    // the reach it leaves: the river node its canal branches from
                    RiverNode? src = null; var us = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var uq = new Queue<RiverNode>(); uq.Enqueue(cm);
                    while (uq.Count > 0 && src is null)
                    {
                        var x = uq.Dequeue();
                        if (!us.Add(x.NodeId)) continue;
                        foreach (var e in x.IncomingEdges) { if (!IsCanal(e)) { src = x; break; } uq.Enqueue(e.FromNode); }
                    }
                    if (src is not null && ReachEnd(src) is string fe && reachOfEnd.TryGetValue(fe, out int fromR2) && ReachEnd(chRejoin) is string re2 && reachOfEnd.TryGetValue(re2, out int toR2))
                    {
                        channels.Add(new ComputedCanalReturn { HeadGage = Stn(cm)!.Value, DiversionStations = chDivs.Distinct().ToList(), FromReach = fromR2, ToReach = toR2 });
                        report.AppendLine($"  canal channel at gage {Stn(cm)} ({Name(cm)}): {chDivs.Distinct().Count()} recorded diversions; undiverted flow leaves reach {fromR2}, rejoins reach {toR2} at {chRejoin.NodeId}");
                        continue;
                    }
                }
            }
            RiverNode? join = null; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var q = new Queue<RiverNode>(); q.Enqueue(cm);
            bool superseded = false;
            while (q.Count > 0 && join is null)
            {
                var x = q.Dequeue();
                if (!seen.Add(x.NodeId)) continue;
                if (x != cm && IsCanalMeasure(x)) { superseded = true; break; }
                if (x.OutgoingEdges.Any(e => !IsCanal(e)) || IsMeasured(x)) { join = x; break; }
                foreach (var e in x.OutgoingEdges) q.Enqueue(e.ToNode);
            }
            if (superseded || join is null || ReachEnd(join) is not string je || !reachOfEnd.TryGetValue(je, out int rr)) continue;
            var rd0 = reaches[reachIdx[rr]];
            reaches[reachIdx[rr]] = rd0 with { CanalInflowStns = (rd0.CanalInflowStns ?? new List<int>()).Append(Stn(cm)!.Value).ToList() };
            report.AppendLine($"  canal inflow {Stn(cm)} ({Name(cm)}) empties into reach {rr} ({rd0.Name}) at {join.NodeId}");
            canalIn++;
            // the canal's head: where it leaves the river (first node upstream reached by a non-canal edge). When the head has no diversion
            // record, the measured return left the head reach unrecorded: count it as leaving there (WD01 Great Western spill, which leaves
            // above the Idaho Falls gage and returns below it; SNKWRAPC 23-1 part 3 moves it to the head reach the same way).
            RiverNode? head = null; var hs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var hq = new Queue<RiverNode>(); hq.Enqueue(cm);
            while (hq.Count > 0 && head is null)
            {
                var x = hq.Dequeue();
                if (!hs.Add(x.NodeId)) continue;
                foreach (var e in x.IncomingEdges)
                {
                    if (!IsCanal(e)) { head = x; break; }
                    hq.Enqueue(e.FromNode);
                }
            }
            // canal ends handled by a canal-delivery rule (Crosscut, Eagle Rock) have a measured head canal already counted as its diversion
            bool ruled = deliveries.Any(c => c.DeliveredAt.Contains(Stn(cm)!.Value) || c.BranchedAboveGage == Stn(cm));
            if (head is not null && !ruled && !(Stn(head) is int hst && diversionStations.Contains(hst))
                && head.IncomingEdges.FirstOrDefault(e => !IsCanal(e)) is { } he0 && ReachEnd(he0.FromNode) is string hre && reachOfEnd.TryGetValue(hre, out int hr) && hr != rr)
            {
                var rdh = reaches[reachIdx[hr]];
                reaches[reachIdx[hr]] = rdh with { CanalOutflowStns = (rdh.CanalOutflowStns ?? new List<int>()).Append(Stn(cm)!.Value).ToList() };
                report.AppendLine($"    its canal leaves reach {hr} ({rdh.Name}) at {head.NodeId} with no head record: the return counts as leaving reach {hr}");
            }
        }

        // ---- exchange wells (stations with E records on the graph): their pumping enters the river in the node's reach as non-natural inflow,
        //      netted out of the reach gain (SNKWRAPC 23-1: G = AF + dS - RIN + TRD - TRE)
        int exch = 0;
        if (exchangeStations is { Count: > 0 })
            foreach (var n in topo)
                if (Stn(n) is int es && exchangeStations.Contains(es) && ReachEnd(n) is string ee && reachOfEnd.TryGetValue(ee, out int er))
                {
                    var rdx = reaches[reachIdx[er]];
                    if (rdx.CanalInflowStns?.Contains(es) == true) continue;
                    reaches[reachIdx[er]] = rdx with { CanalInflowStns = (rdx.CanalInflowStns ?? new List<int>()).Append(es).ToList() };
                    exch++;
                }
        if (exch > 0) report.AppendLine($"  {exch} exchange wells add their pumping to their reach as non-natural inflow");

        // ---- canal channels configured in basin.json (head node + head gage): their diversions and the reach where they rejoin a river edge
        foreach (var ch in basin.CanalChannels)
        {
            var head = net.GetNode(ch.HeadNode);
            if (head is null || ReachEnd(head) is not string he || !reachOfEnd.TryGetValue(he, out int fromR)) { report.AppendLine($"  canal channel {ch.HeadNode}: head not on the graph"); continue; }
            var divs = new List<int>(); RiverNode? rejoin = null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var q = new Queue<RiverNode>();
            foreach (var e in head.OutgoingEdges.Where(IsCanal)) q.Enqueue(e.ToNode);
            while (q.Count > 0)
            {
                var x = q.Dequeue();
                if (!seen.Add(x.NodeId)) continue;
                if (x.OutgoingEdges.Any(e => !IsCanal(e)) || IsMeasured(x)) { rejoin ??= x; continue; }
                if (x is DiversionNode dv && dv.StationId > 0) divs.Add(dv.StationId);
                foreach (var e in x.OutgoingEdges) q.Enqueue(e.ToNode);
            }
            if (rejoin is null || ReachEnd(rejoin) is not string re || !reachOfEnd.TryGetValue(re, out int toR)) { report.AppendLine($"  canal channel {ch.HeadNode}: does not rejoin a river"); continue; }
            channels.Add(new ComputedCanalReturn { HeadGage = A(ch.HeadGage), DiversionStations = divs.Distinct().ToList(), FromReach = fromR, ToReach = toR });
            report.AppendLine($"  canal channel {ch.HeadNode} (head gage {ch.HeadGage}): {divs.Distinct().Count()} diversions; undiverted flow leaves reach {fromR}, rejoins reach {toR} at {rejoin.NodeId}");
        }

        // ---- timing: a reach's lag is its downstream gage's travel time to the outlet minus that of its main upstream gage (the engine
        //      delays the upstream gage flow by it before taking the reach gain); its gain averaging is the averaging window of the gage's
        //      legacy reach. Graph edge LagDays are not used: exports carry per-node lag-to-outlet values on edges, not edge travel times.
        var avgDays = new Dictionary<int, int>();
        int timed = 0;
        if (gageTiming is not null)
            for (int i = 0; i < reaches.Count; i++)
            {
                var rd = reaches[i];
                var dn = gageTiming(rd.DownstreamGageStn);
                if (dn is null) continue;
                timed++;
                var up = rd.UpstreamGageStn > 0 ? gageTiming(rd.UpstreamGageStn) : null;
                int lag = up is null ? 0 : Math.Max(0, dn.Value.LagToOutlet - up.Value.LagToOutlet);
                // outlet time (SNKWRAPC 19-1: every reach read LAG(L) <= 0 days before the outlet day): the reach's travel time to the outlet
                reaches[i] = rd with { LagDays = lag, OutletLagDays = Math.Max(0, -dn.Value.LagToOutlet) };
                if (dn.Value.AvgDays > 1) avgDays[rd.ReachIndex] = Math.Min(15, dn.Value.AvgDays);
            }
        // basin override of the gain averaging window by reach-end gage (no cap)
        foreach (var rd in reaches)
            if (basin.GainAveragingDaysByGage.TryGetValue(rd.DownstreamGageStn, out int od) && od > 0) avgDays[rd.ReachIndex] = od;
        report.AppendLine(gageTiming is null
            ? "  no gage timing source: reaches have no lag and no gain averaging"
            : $"  timing from the legacy gages for {timed} of {reaches.Count} reaches ({reaches.Count(r => r.LagDays > 0)} lagged, {avgDays.Count} with gain averaging)");

        // ---- stations not on the graph (or not on a node with a station number)
        var gageReach = ends.ToDictionary(e => Stn(e)!.Value, e => reachOfEnd[e.NodeId]);
        var nodeReachByStn = topo.Where(n => Stn(n) is > 0).GroupBy(n => Stn(n)!.Value).ToDictionary(g => g.Key, g => ReachEnd(g.First()) is string e ? reachOfEnd[e] : 0);
        int placed = 0; var unplaced = new List<int>();
        foreach (int s in accountingStations.Distinct())
        {
            if (stnToReach.ContainsKey(s) || flowStations.Contains(s) && gageReach.ContainsKey(s)) continue;
            int r = 0;
            foreach (int g in offGraphGages?.Invoke(s) ?? [])
            {
                if (gageReach.TryGetValue(g, out r) || nodeReachByStn.TryGetValue(g, out r) && r > 0) break;
                r = 0;
            }
            if (r > 0) { stnToReach[s] = r; placed++; } else unplaced.Add(s);
        }
        foreach (var rd in reaches)
            report.AppendLine($"  reach {rd.ReachIndex,2} -> {rd.DownstreamGageStn} {rd.Name}: inflow {rd.UpstreamGageStn}{(rd.TributaryInflowStns.Count > 0 ? " + " + string.Join(" + ", rd.TributaryInflowStns) : "")}{(rd.CanalInflowStns is { Count: > 0 } ci ? " + canal " + string.Join(" + ", ci) : "")}, {members.GetValueOrDefault(ends.First(e => !coEndOf.ContainsKey(e.NodeId) && reachOfEnd[e.NodeId] == rd.ReachIndex).NodeId)?.Count ?? 0} nodes{(rd.CoOutflowStns is { Count: > 0 } co ? ", second outlet " + string.Join(" + ", co) : "")}, lag {rd.LagDays} d, gain avg {avgDays.GetValueOrDefault(rd.ReachIndex, 1)} d");
        foreach (var rv in basin.Reservoirs)
            report.AppendLine($"  reservoir {rv.StationId} {rv.Name}: {(resInReach.TryGetValue(rv.StationId, out int rr) ? $"reach {rr} ({reaches[rr - 1].Name})" : "NOT ON THE GRAPH")}");
        report.AppendLine($"  {reaches.Count} reaches ending at measured nodes; {stnToReach.Count} stations placed ({placed} off the graph, by their legacy reach); outlet {(outlet is null ? "?" : Name(outlet))}");
        if (unplaced.Count > 0) report.AppendLine($"  {unplaced.Count} stations not placed: {string.Join(", ", unplaced.Take(15))}{(unplaced.Count > 15 ? ", ..." : "")}");

        // ---- unmeasured turnouts on canals (accounting stations without records): a turnout delivering into a gaged canal takes that canal's
        //      gain across the junction; one alone between two measurements on its own canal takes their difference. The canal head (the
        //      first diversion record upstream) keeps the remainder. This is the network form of SNKWRAPC 16-2 (Crosscut 16B).
        var turnouts = new List<ComputedTurnout>();
        var acctSet = accountingStations.ToHashSet();
        bool HasDiv(RiverNode n) => Stn(n) is int sd && diversionStations.Contains(sd);
        bool HasFlow(RiverNode n) => Stn(n) is int sf && flowStations.Contains(sf);
        RiverNode? UpMeasure(RiverNode n, RiverEdge? except, bool divOnly)
        {
            var q = new Queue<RiverNode>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in n.IncomingEdges) if (e != except && IsCanal(e)) q.Enqueue(e.FromNode);
            while (q.Count > 0)
            {
                var x = q.Dequeue();
                if (!seen.Add(x.NodeId)) continue;
                if (HasDiv(x) || (!divOnly && HasFlow(x))) return x;
                foreach (var e in x.IncomingEdges) if (IsCanal(e)) q.Enqueue(e.FromNode);
            }
            return null;
        }
        RiverNode? DownFlow(RiverNode n, RiverEdge? only)
        {
            var q = new Queue<RiverNode>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in n.OutgoingEdges) if ((only is null || e == only) && IsCanal(e)) q.Enqueue(e.ToNode);
            while (q.Count > 0)
            {
                var x = q.Dequeue();
                if (!seen.Add(x.NodeId)) continue;
                if (HasFlow(x)) return x;
                if (HasDiv(x) || (x is DiversionNode && Stn(x) is int sx && acctSet.Contains(sx))) return null;   // another diversion in between
                foreach (var e in x.OutgoingEdges) if (IsCanal(e)) q.Enqueue(e.ToNode);
            }
            return null;
        }
        foreach (var t in topo.OfType<DiversionNode>())
        {
            if (Stn(t) is not int ts || !acctSet.Contains(ts) || HasDiv(t) || HasFlow(t) || t.IncomingEdges.Count == 0 || !t.IncomingEdges.All(IsCanal)) continue;
            var head = UpMeasure(t, null, divOnly: true);
            ComputedTurnout? ct = null;
            foreach (var oe in t.OutgoingEdges.Where(IsCanal))   // "into": a junction on another canal with a gage above and below it
            {
                var j = oe.ToNode;
                if (HasFlow(j) || HasDiv(j)) continue;
                var above = UpMeasure(j, oe, divOnly: false); var below = DownFlow(j, null);
                if (above is not null && below is not null && HasFlow(above) && !ReferenceEquals(above, t))
                { ct = new ComputedTurnout { NodeId = t.NodeId, Station = ts, Kind = "into", PlusStn = Stn(below)!.Value, MinusStn = Stn(above)!.Value, ParentStn = head is null ? null : Stn(head) }; break; }
            }
            if (ct is null)
            {
                var up = UpMeasure(t, null, divOnly: false); var dn = t.OutgoingEdges.Count(IsCanal) == 1 ? DownFlow(t, t.OutgoingEdges.First(IsCanal)) : null;
                if (up is not null && dn is not null)
                    ct = new ComputedTurnout { NodeId = t.NodeId, Station = ts, Kind = "between", PlusStn = Stn(up)!.Value, PlusIsDiversion = HasDiv(up), MinusStn = Stn(dn)!.Value, ParentStn = head is null ? null : Stn(head) };
            }
            if (ct is null) continue;
            turnouts.Add(ct);
            report.AppendLine($"  turnout {t.NodeId} ({ts}): {(ct.Kind == "into" ? $"gain of the canal it feeds, {ct.PlusStn} - {ct.MinusStn}" : $"{(ct.PlusIsDiversion ? "head diversion" : "gage")} {ct.PlusStn} - gage {ct.MinusStn}")}{(ct.ParentStn is int pp ? $"; taken from canal head {pp}" : "")}");
        }

        // ---- diversions measured downstream of a canal loss: the product of the efficiencies of the edges between the river and the node
        var measEff = new Dictionary<int, double>();
        foreach (var dn in topo.OfType<DiversionNode>())
        {
            if (Stn(dn) is not int ds || !diversionStations.Contains(ds)) continue;
            double eff = 1.0; var cur = (RiverNode)dn; var seenE = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (cur.IncomingEdges.Count > 0 && seenE.Add(cur.NodeId))
            {
                var ie = cur.IncomingEdges.FirstOrDefault(e => e.ReachSubtype != 1 && !e.IsReturnFlowPath);
                if (ie is null) break;                                  // reached the river
                eff *= Math.Clamp(ie.ConveyanceEfficiency, 0.01, 1.0);
                cur = ie.FromNode;
                if (cur.IncomingEdges.Any(e => e.ReachSubtype == 1)) break;   // the branch point on the river
            }
            if (eff < 0.9999) { measEff[ds] = eff; report.AppendLine($"  diversion {ds} ({Name(dn)}) measured below canal efficiency {eff:F4}: river withdrawal = measurement / {eff:F4}"); }
        }

        // ---- derived basin configuration (a copy; the legacy-mode basin.json is untouched)
        var opts = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var b = JsonSerializer.Deserialize<BasinConfiguration>(JsonSerializer.Serialize(basin, opts), opts)!;
        b.BasinDirectory = basin.BasinDirectory;
        b.Reaches = reaches;
        b.GainAveragingDays = avgDays;
        b.ComputedCanalReturns = channels;
        b.ComputedTurnouts = turnouts;
        b.MeasuredDiversionEfficiency = measEff;
        // receivers of a credited delivery, from the graph: the recorded diversions downstream of the delivery gage, in downstream order, up to
        // the end of the reach it enters (WD01 Eagle Rock water credited to the Willow Creek and Sand Creek canals)
        var reachEndStns = reaches.SelectMany(r => (r.CoOutflowStns ?? new List<int>()).Append(r.DownstreamGageStn)).ToHashSet();
        foreach (var c in deliveries.Where(c => c.Mode.Equals("CreditReceivers", StringComparison.OrdinalIgnoreCase) && c.Receivers.Count == 0))
        {
            var found = new List<RiverNode>(); var seenR = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var rq = new Queue<RiverNode>();
            foreach (var n in topo.Where(n => Stn(n) is int s && c.DeliveredAt.Contains(s))) rq.Enqueue(n);
            while (rq.Count > 0)
            {
                var x = rq.Dequeue();
                if (!seenR.Add(x.NodeId)) continue;
                if (x is DiversionNode && Stn(x) is int ds && diversionStations.Contains(ds) && !c.DeliveredAt.Contains(ds)) found.Add(x);
                if (Stn(x) is int xs && reachEndStns.Contains(xs) && !c.DeliveredAt.Contains(xs)) continue;
                foreach (var e in x.OutgoingEdges) rq.Enqueue(e.ToNode);
            }
            c.Receivers = found.OrderBy(n => topoIndex[n.NodeId]).Select(n => Stn(n)!.Value).Distinct().ToList();
            report.AppendLine($"  canal delivery at {string.Join(", ", c.DeliveredAt)} credited to {c.Receivers.Count} diversions downstream (from the graph): {string.Join(", ", c.Receivers)}");
        }
        b.CanalDeliveries = deliveries;
        b.StationToReach = stnToReach;
        b.Reservoirs = b.Reservoirs.Select(rv => rv with { ReachIndex = resInReach.GetValueOrDefault(rv.StationId, nodeReachByStn.GetValueOrDefault(rv.StationId, rv.ReachIndex)) }).ToList();
        b.Spaceholders = b.Spaceholders.Select(sh => sh with { ReachIndex = stnToReach.GetValueOrDefault(sh.StationId, sh.ReachIndex) }).ToList();
        b.ReachTopology = "graph";
        b.ReservoirEvaporationFrom ??= b.LegacyProgram; // the legacy program's reservoir evaporation calculation is still used
        b.LegacyProgram = null; // network mode never runs the legacy program
        // compare derived reaches with legacy report reaches that end at the same gage
        b.LegacyRptReachMap = legacyReachGages is null ? new() :
            reaches.Where(r => legacyReachGages.Any(kv => kv.Value == r.DownstreamGageStn)).ToDictionary(r => r.ReachIndex, r => legacyReachGages.First(kv => kv.Value == r.DownstreamGageStn).Key);
        return new Result(b, net, report.ToString());

        static T Count<T>(ref int c, T v) { c++; return v; }
        static string Name(RiverNode n) => n.Name.Length > 24 ? n.Name[..24].TrimEnd() : n.Name;
    }

    private static int? ResStn(RiverNode n) => n.NodeId.StartsWith("RES_", StringComparison.OrdinalIgnoreCase) && int.TryParse(n.NodeId.AsSpan(4), out int s) ? s : null;

    /// <summary>Network mode for one water year: when <paramref name="basin"/> asks for graph-derived reaches (ReachTopology = "graph"),
    /// derive them from <paramref name="network"/> and the year's history (stations with F records end reaches); otherwise return the
    /// inputs unchanged. Where the year folder keeps the WD01 legacy inputs (SNKWRA.IND/.DPL), diversions that are not on the graph are
    /// placed by their legacy reach and the derived reaches are mapped to the legacy report reaches.</summary>
    public static (BasinConfiguration Basin, RiverNetwork Network, string? Report) ForYear(BasinConfiguration basin, RiverNetwork network, string dataDir, int year)
    {
        if (basin.ReachTopology != "graph") return (basin, network, null);
        string yDir = Path.Combine(dataDir, year.ToString("D4"));
        var hst = LegacyBasinBuilder.EnumerateLegacyFiles(yDir, "hst").OrderByDescending(f => f.Content.Length).FirstOrDefault().Content;
        if (string.IsNullOrEmpty(hst)) return (basin, network, $"  {year}: no history file in {yDir}; basin.json reaches used");
        var (flowSt, divSt, meanQ) = ScanHistory(hst);
        Func<int, IEnumerable<int>>? chain = null; IEnumerable<int> acct = basin.StationToReach.Keys; Dictionary<int, int>? legGages = null;
        Func<int, (int LagToOutlet, int AvgDays)?>? timing = null;
        // The year's WRA control file, under any of its names (SNKWRA.IND; SNKAyy.WRAIND in WY2005-2006; SNKWRAasof0820.IND in WY2007):
        // reach timing (LAG, IDA) and the not-measured flags. A reach-end gage flagged not measured (ICF = 1) is treated as unmeasured, as the
        // Fortran does (SNKWRA14 22-1: its outflow is inflow less diversions and its gain goes to the reach below). Without this, a partial
        // record (Menan 13057000, WY2005-2006) counts its missing days as zero flow and starves every right above it.
        string? icfNote = null, ctlPath = File.Exists(Path.Combine(yDir, "SNKWRA.IND")) ? Path.Combine(yDir, "SNKWRA.IND") : Directory.GetFiles(yDir, "*.WRAIND").Concat(Directory.GetFiles(yDir, "SNKWRA*.IND")).FirstOrDefault();
        if (ctlPath is not null)
        {
            var (cnr, cida, cicf, clag) = LegacySnkwraModel.LoadReachControl(ctlPath);
            var dropped = new List<int>(); var cby = new Dictionary<int, (int, int)>();
            for (int l = 1; l <= cnr && l < LegacySnkwraModel.JRN.Length; l++)
            {
                if (cicf[l] == 1 && flowSt.Remove(LegacySnkwraModel.JRN[l])) dropped.Add(LegacySnkwraModel.JRN[l]);
                cby.TryAdd(LegacySnkwraModel.JRN[l], (clag[l], cida[l]));
            }
            timing = g => cby.TryGetValue(g, out var t) ? t : null;
            icfNote = $"  control file {Path.GetFileName(ctlPath)}: not-measured reach gages treated as unmeasured: {(dropped.Count > 0 ? string.Join(", ", dropped) : "none with records")}";
        }
        if (File.Exists(Path.Combine(yDir, "SNKWRA.IND")) && File.Exists(Path.Combine(yDir, "SNKWRA.DPL")))
        {
            string rts = File.Exists(Path.Combine(yDir, "SNKWRA.RTS")) ? "SNKWRA.RTS" : Directory.GetFiles(yDir, "*.RTS").Select(Path.GetFileName).FirstOrDefault() ?? "SNKWRA.RTS";
            var sx = LegacySnkwraModel.LoadInputs(yDir, null, rts);
            chain = LegacySnkwraModel.LegacyGageChain(sx);
            acct = sx.IDN.Skip(1).Take(sx.ND);
            legGages = basin.LegacyRptReachMap.Values.Distinct().Where(l => l < LegacySnkwraModel.JRN.Length).ToDictionary(l => l, l => LegacySnkwraModel.JRN[l]);
            // SNKWRA.IND: LAG(L) = days from reach L's gage to Milner (<= 0), IDA(L) = days its gain is averaged over
            var byGage = new Dictionary<int, (int, int)>();
            for (int l = 1; l <= sx.NR && l < LegacySnkwraModel.JRN.Length; l++) byGage.TryAdd(LegacySnkwraModel.JRN[l], (sx.LAG[l], sx.IDA[l]));
            timing = g => byGage.TryGetValue(g, out var t) ? t : null;
        }
        // test hook: a year without SNKWRA.IND/.DPL takes only the reach timing (LAG, IDA) from another year's folder (IDWR_TIMING_DIR)
        string? timingNote = null;
        if (timing is null && Environment.GetEnvironmentVariable("IDWR_TIMING_DIR") is string tdir
            && File.Exists(Path.Combine(tdir, "SNKWRA.IND")) && File.Exists(Path.Combine(tdir, "SNKWRA.DPL")))
        {
            string trts = Directory.GetFiles(tdir, "*.RTS").Select(Path.GetFileName).FirstOrDefault() ?? "SNKWRA.RTS";
            var tx = LegacySnkwraModel.LoadInputs(tdir, null, trts);
            var tby = new Dictionary<int, (int, int)>();
            for (int l = 1; l <= tx.NR && l < LegacySnkwraModel.JRN.Length; l++) tby.TryAdd(LegacySnkwraModel.JRN[l], (tx.LAG[l], tx.IDA[l]));
            timing = g => tby.TryGetValue(g, out var t) ? t : null;
            timingNote = $"  reach timing borrowed from {tdir} (IDWR_TIMING_DIR test setting)";
        }
        var r = Derive(basin, network, flowSt, divSt, meanQ, acct, chain, legGages, timing, StationsWithRecordType(hst, 'E'));
        string rep = r.Report ?? "";
        if (timingNote is not null) rep = timingNote + Environment.NewLine + rep;
        if (icfNote is not null) rep = icfNote + Environment.NewLine + rep;
        return (r.Basin, r.Network, rep);
    }

    /// <summary>Stations with F (flow) and D/P (diversion) records and the mean of each flow station, from history text (SNKWRA.HST style:
    /// I8 station, A1 type, I7 yyyyddd, F7 value).</summary>
    /// <summary>Stations with at least one record of <paramref name="type"/> (e.g. 'E' exchange wells) in history text.</summary>
    public static HashSet<int> StationsWithRecordType(string hstText, char type)
    {
        var set = new HashSet<int>();
        foreach (var raw in hstText.Split('\n'))
            if (raw.Length > 9 && raw[8] == type && int.TryParse(raw.AsSpan(0, 8), out int stn)) set.Add(stn);
        return set;
    }

    public static (HashSet<int> Flow, HashSet<int> Div, Dictionary<int, double> MeanFlow) ScanHistory(string hstText)
    {
        var flow = new HashSet<int>(); var div = new HashSet<int>(); var sum = new Dictionary<int, (double S, int N)>();
        foreach (var raw in hstText.Split('\n'))
        {
            if (raw.Length < 23 || !int.TryParse(raw.AsSpan(0, 8), out int stn)) continue;
            char t = raw[8];
            if (t == 'F')
            {
                flow.Add(stn);
                if (double.TryParse(raw.AsSpan(16, 7), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                { var (s, n) = sum.GetValueOrDefault(stn); sum[stn] = (s + v, n + 1); }
            }
            else if (t is 'D' or 'P') div.Add(stn);
        }
        return (flow, div, sum.ToDictionary(kv => kv.Key, kv => kv.Value.S / Math.Max(1, kv.Value.N)));
    }
}
