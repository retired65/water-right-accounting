namespace Idwr.WaterAccounting.Core;

public sealed class RiverEdge
{
    public required string EdgeId { get; init; }
    public required RiverNode FromNode { get; init; }
    public required RiverNode ToNode { get; init; }
    public int LagDays { get; init; }
    public double ConveyanceEfficiency { get; init; } = 1.0;
    public bool IsReturnFlowPath { get; init; }
    public double ReturnFraction { get; init; }
    public int ReachSubtype { get; init; } = 1;

    private readonly Queue<double> _lagBuffer = new();

    public double RouteFlow(double inflowAf)
    {
        double attenuated = inflowAf * ConveyanceEfficiency;
        if (LagDays <= 0) return attenuated;

        _lagBuffer.Enqueue(attenuated);
        if (_lagBuffer.Count <= LagDays) return 0.0;
        return _lagBuffer.Dequeue();
    }

    public void Reset() => _lagBuffer.Clear();
}

public abstract class RiverNode
{
    public required string NodeId { get; init; }
    public required string Name { get; init; }
    public int ReachIndex { get; init; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public List<RiverEdge> IncomingEdges { get; } = new();
    public List<RiverEdge> OutgoingEdges { get; } = new();

    public double DailyInflowAf { get; protected set; }
    public double DailyOutflowAf { get; protected set; }

    public abstract double EvaluateDailyStep(double localInflowOrGageAf, double diversionOrAccrualAf = 0.0);
}

public sealed class HeadwaterInflowNode : RiverNode
{
    public int GageId { get; init; }

    public override double EvaluateDailyStep(double boundaryInflowAf, double diversionOrAccrualAf = 0.0)
    {
        DailyInflowAf = boundaryInflowAf;
        DailyOutflowAf = boundaryInflowAf;
        return DailyOutflowAf;
    }
}

public sealed class ConfluenceNode : RiverNode
{
    /// <summary>Station number carried by the GIS export (StationOrGageId), e.g. a measured canal end; 0 for a plain junction.</summary>
    public int StationId { get; init; }
    public override double EvaluateDailyStep(double localTributaryAf = 0.0, double diversionOrAccrualAf = 0.0)
    {
        DailyInflowAf = IncomingEdges.Sum(e => e.FromNode.DailyOutflowAf) + localTributaryAf;
        DailyOutflowAf = DailyInflowAf;
        return DailyOutflowAf;
    }
}

public sealed class ReservoirNode : RiverNode
{
    public int ReservoirTier { get; init; }
    public double CapacityAf { get; init; }
    public double DailyStorageDeltaAf { get; private set; }

    public override double EvaluateDailyStep(double inflowAf, double netStorageChangeAf = 0.0)
    {
        DailyInflowAf = IncomingEdges.Count > 0 ? IncomingEdges.Sum(e => e.FromNode.DailyOutflowAf) : inflowAf;
        DailyStorageDeltaAf = netStorageChangeAf;
        DailyOutflowAf = Math.Max(0.0, DailyInflowAf - netStorageChangeAf);
        return DailyOutflowAf;
    }
}

public enum UnmeasuredDemandMode { Measured = 0, Zero = 1, FullDecreedRate = 2, ProportionalToIndexStation = 3 }

public sealed class DiversionNode : RiverNode
{
    public int StationId { get; init; }
    public UnmeasuredDemandMode UnmeasuredMode { get; init; } = UnmeasuredDemandMode.Measured;
    public int? IndexStationId { get; init; }
    public double IndexMultiplier { get; init; } = 1.0;
    public double DailyDiversionAf { get; private set; }

    public override double EvaluateDailyStep(double riverInflowAf, double measuredDiversionAf = 0.0)
    {
        DailyInflowAf = IncomingEdges.Count > 0 ? IncomingEdges.Sum(e => e.FromNode.DailyOutflowAf) : riverInflowAf;
        DailyDiversionAf = measuredDiversionAf;
        DailyOutflowAf = Math.Max(0.0, DailyInflowAf - measuredDiversionAf);
        return DailyOutflowAf;
    }
}

public sealed class ReturnFlowInflowNode : RiverNode
{
    /// <summary>Station number carried by the GIS export (StationOrGageId), e.g. an exchange well whose pumping enters the river here.</summary>
    public int StationId { get; init; }
    public int? SourceStationId { get; init; }
    public double ReturnFraction { get; init; }
    public int ReachSubtype { get; init; } = 1;
    public int ReturnLagDays { get; init; }
    public override double EvaluateDailyStep(double laggedReturnAf, double diversionOrAccrualAf = 0.0)
    {
        double mainstemIn = IncomingEdges.Sum(e => e.FromNode.DailyOutflowAf);
        DailyInflowAf = mainstemIn + laggedReturnAf;
        DailyOutflowAf = DailyInflowAf;
        return DailyOutflowAf;
    }
}

public sealed class StreamGageNode : RiverNode
{
    public int GageId { get; init; }
    public bool IsOutlet { get; init; }
    public double ComputedReachGainAf { get; private set; }

    public override double EvaluateDailyStep(double measuredGageFlowAf, double reachDiversionsMinusReturnsAf = 0.0)
    {
        double routedUpstream = IncomingEdges.Sum(e => e.FromNode.DailyOutflowAf);
        DailyInflowAf = routedUpstream;
        ComputedReachGainAf = measuredGageFlowAf - routedUpstream + reachDiversionsMinusReturnsAf;
        DailyOutflowAf = measuredGageFlowAf;
        return DailyOutflowAf;
    }
}

public sealed class RiverNetwork
{
    private readonly Dictionary<string, RiverNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RiverEdge> _edges = new();

    public IReadOnlyCollection<RiverNode> Nodes => _nodes.Values;
    public IReadOnlyList<RiverEdge> Edges => _edges;

    public void AddNode(RiverNode node) => _nodes[node.NodeId] = node;

    public RiverNode? GetNode(string nodeId) => _nodes.GetValueOrDefault(nodeId);

    public RiverEdge Connect(string fromNodeId, string toNodeId, int lagDays = 0, double efficiency = 1.0, bool isReturnFlowPath = false, double returnFraction = 0.0, int reachSubtype = 1, string? edgeId = null)
    {
        var from = _nodes[fromNodeId];
        var to = _nodes[toNodeId];
        var edge = new RiverEdge
        {
            EdgeId = string.IsNullOrWhiteSpace(edgeId) ? $"{fromNodeId}->{toNodeId}" : edgeId,
            FromNode = from,
            ToNode = to,
            LagDays = lagDays,
            ConveyanceEfficiency = efficiency, IsReturnFlowPath = isReturnFlowPath, ReturnFraction = isReturnFlowPath ? returnFraction : 0.0, ReachSubtype = isReturnFlowPath ? 4 : reachSubtype
        };
        from.OutgoingEdges.Add(edge);
        to.IncomingEdges.Add(edge);
        _edges.Add(edge);
        return edge;
    }

    public List<RiverNode> GetTopologicalOrder()
    {
        var inDegree = _nodes.Values.ToDictionary(n => n.NodeId, n => n.IncomingEdges.Count, StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<RiverNode>(_nodes.Values.Where(n => inDegree[n.NodeId] == 0));
        var sorted = new List<RiverNode>();

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            sorted.Add(cur);
            foreach (var edge in cur.OutgoingEdges)
            {
                inDegree[edge.ToNode.NodeId]--;
                if (inDegree[edge.ToNode.NodeId] == 0)
                    queue.Enqueue(edge.ToNode);
            }
        }
        return sorted;
    }

    public List<RiverNode> GetDownstreamPathToOutlet(string startNodeId)
    {
        var path = new List<RiverNode>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cur = _nodes.GetValueOrDefault(startNodeId);
        while (cur is not null && visited.Add(cur.NodeId))
        {
            path.Add(cur);
            cur = cur.OutgoingEdges.FirstOrDefault()?.ToNode;
        }
        return path;
    }

    public static RiverNetwork FromBasinConfiguration(BasinConfiguration basin)
    {
        var net = new RiverNetwork();
        var orderedReaches = basin.Reaches.OrderBy(r => r.ReachIndex).ToList();
        if (orderedReaches.Count == 0) return net;

        string prevNodeId = $"HW_{orderedReaches[0].UpstreamGageStn}";
        net.AddNode(new HeadwaterInflowNode
        {
            NodeId = prevNodeId,
            Name = $"{orderedReaches[0].Name} Headwater",
            ReachIndex = orderedReaches[0].ReachIndex,
            GageId = orderedReaches[0].UpstreamGageStn
        });

        foreach (var res in basin.ReservoirFillOrder.Where(f => f.Tier <= 3).OrderBy(f => f.FillOrderRank))
        {
            string resId = $"RES_T{res.Tier}";
            net.AddNode(new ReservoirNode
            {
                NodeId = resId,
                Name = res.ReservoirName,
                ReachIndex = orderedReaches[0].ReachIndex,
                ReservoirTier = res.Tier,
                CapacityAf = res.CapacityAf
            });
            net.Connect(prevNodeId, resId, lagDays: 0);
            prevNodeId = resId;
        }

        int lastDownstreamGage = orderedReaches[0].UpstreamGageStn;
        for (int i = 0; i < orderedReaches.Count; i++)
        {
            var r = orderedReaches[i];
            if (i > 0 && r.UpstreamGageStn != lastDownstreamGage)
            {
                string existingGage = $"GAGE_{r.UpstreamGageStn}";
                if (net.GetNode(existingGage) is not null)
                {
                    prevNodeId = existingGage;
                }
                else
                {
                    string tribHwId = $"HW_{r.UpstreamGageStn}";
                    if (net.GetNode(tribHwId) is null)
                    {
                        net.AddNode(new HeadwaterInflowNode
                        {
                            NodeId = tribHwId,
                            Name = $"{r.Name} Headwater",
                            ReachIndex = r.ReachIndex,
                            GageId = r.UpstreamGageStn
                        });
                    }
                    prevNodeId = tribHwId;
                }
            }
            lastDownstreamGage = r.DownstreamGageStn;
            var reachSpaceholders = basin.Spaceholders.Where(s => s.ReachIndex == r.ReachIndex && s.StationId > 0).ToList();

            foreach (var sh in reachSpaceholders)
            {
                string divId = $"DIV_{sh.StationId}";
                if (net.GetNode(divId) is null)
                {
                    net.AddNode(new DiversionNode
                    {
                        NodeId = divId,
                        Name = basin.GetStationDisplayName(sh.StationId),
                        ReachIndex = r.ReachIndex,
                        StationId = sh.StationId
                    });
                    net.Connect(prevNodeId, divId, lagDays: 0);
                    prevNodeId = divId;
                }
            }

            string retId = $"RET_R{r.ReachIndex}";
            net.AddNode(new ReturnFlowInflowNode
            {
                NodeId = retId,
                Name = $"{r.Name} Return Inflow",
                ReachIndex = r.ReachIndex
            });
            net.Connect(prevNodeId, retId, lagDays: 0);
            prevNodeId = retId;

            string gageId = $"GAGE_{r.DownstreamGageStn}";
            net.AddNode(new StreamGageNode
            {
                NodeId = gageId,
                Name = $"{r.Name} Outlet Gage",
                ReachIndex = r.ReachIndex,
                GageId = r.DownstreamGageStn,
                IsOutlet = (i == orderedReaches.Count - 1)
            });
            net.Connect(prevNodeId, gageId, lagDays: r.LagDays);
            prevNodeId = gageId;
        }

        return net;
    }

    /// <param name="reachOf">Optional reach number per node (e.g. graph-derived gain reaches); default the node's GIS ReachIndex.</param>
    /// <summary>Extra content for a GraphML export of the network the model runs on (network mode).</summary>
    public sealed record GraphMlExtras(
        Func<RiverNode, int>? ReachOf = null,
        Func<RiverNode, string?>? RulesOf = null,
        ISet<string>? PrimaryEdgeIds = null,
        string? ReachesJson = null,
        IReadOnlyList<(string Id, string Label, int Reach, int StationId, string? Rules)>? OffGraphStations = null,
        IReadOnlyDictionary<string, (int LegacyReach, string LegacyReachName, string NhdStream)>? NodeLegacy = null,
        IReadOnlyDictionary<string, (int LegacyReach, string LegacyReachName, string NhdStream)>? EdgeLegacy = null);

    public string ToGraphMl(Func<RiverNode, int>? reachOf = null) => ToGraphMl(new GraphMlExtras(ReachOf: reachOf));

    public string ToGraphMl(GraphMlExtras extras)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<graphml xmlns=\"http://graphdrawing.org/xmlns\"");
        sb.AppendLine("         xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"");
        sb.AppendLine("         xmlns:y=\"http://www.yworks.com/xml/graphml\"");
        sb.AppendLine("         xsi:schemaLocation=\"http://graphdrawing.org/xmlns http://www.yworks.com/xml/schema/graphml/1.1/ygraphml.xsd\">");
        sb.AppendLine("  <key id=\"d_label\" for=\"node\" attr.name=\"label\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"d_type\" for=\"node\" attr.name=\"node_type\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"d_reach\" for=\"node\" attr.name=\"reach_index\" attr.type=\"int\"/>");
        sb.AppendLine("  <key id=\"d_id\" for=\"node\" attr.name=\"station_or_gage_id\" attr.type=\"int\"/>");
        sb.AppendLine("  <key id=\"d_cap\" for=\"node\" attr.name=\"capacity_af\" attr.type=\"double\"/>");
        sb.AppendLine("  <key id=\"d_outlet\" for=\"node\" attr.name=\"is_outlet\" attr.type=\"boolean\"/>");
        sb.AppendLine("  <key id=\"d_x\" for=\"node\" attr.name=\"x\" attr.type=\"double\"/>");
        sb.AppendLine("  <key id=\"d_y\" for=\"node\" attr.name=\"y\" attr.type=\"double\"/>");
        sb.AppendLine("  <key id=\"d_rules\" for=\"node\" attr.name=\"basin_rules\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"d_ongraph\" for=\"node\" attr.name=\"on_graph\" attr.type=\"boolean\"/>");
        sb.AppendLine("  <key id=\"d_lreach\" for=\"node\" attr.name=\"legacy_reach\" attr.type=\"int\"/>");
        sb.AppendLine("  <key id=\"d_lname\" for=\"node\" attr.name=\"legacy_reach_name\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"d_nhd\" for=\"node\" attr.name=\"nhd_stream\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"e_lreach\" for=\"edge\" attr.name=\"legacy_reach\" attr.type=\"int\"/>");
        sb.AppendLine("  <key id=\"e_lname\" for=\"edge\" attr.name=\"legacy_reach_name\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"e_nhd\" for=\"edge\" attr.name=\"nhd_stream\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"d_nodegraphics\" for=\"node\" yfiles.type=\"nodegraphics\"/>");
        sb.AppendLine("  <key id=\"e_main\" for=\"edge\" attr.name=\"allocator_main_path\" attr.type=\"boolean\"/>");
        sb.AppendLine("  <key id=\"g_reaches\" for=\"graph\" attr.name=\"gain_reaches_json\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"e_label\" for=\"edge\" attr.name=\"label\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"e_lag\" for=\"edge\" attr.name=\"lag_days\" attr.type=\"int\"/>");
        sb.AppendLine("  <key id=\"e_eff\" for=\"edge\" attr.name=\"efficiency\" attr.type=\"double\"/>");
        sb.AppendLine("  <key id=\"e_type\" for=\"edge\" attr.name=\"edge_type\" attr.type=\"string\"/>");
        sb.AppendLine("  <key id=\"e_ret\" for=\"edge\" attr.name=\"return_fraction\" attr.type=\"double\"/>");
        sb.AppendLine("  <key id=\"e_edgegraphics\" for=\"edge\" yfiles.type=\"edgegraphics\"/>");
        sb.AppendLine("  <graph id=\"IdwrRiverNetwork\" edgedefault=\"directed\">");
        if (extras.ReachesJson is not null) sb.AppendLine($"    <data key=\"g_reaches\">{System.Security.SecurityElement.Escape(extras.ReachesJson)}</data>");
        var reachOf = extras.ReachOf;

        var topo = GetTopologicalOrder();
        var xs = topo.Where(n => n.X.HasValue).Select(n => n.X!.Value).ToList();
        var ys = topo.Where(n => n.Y.HasValue).Select(n => n.Y!.Value).ToList();
        double minX = xs.Count > 0 ? xs.Min() : 0.0;
        double maxX = xs.Count > 0 ? xs.Max() : 1.0;
        double minY = ys.Count > 0 ? ys.Min() : 0.0;
        double maxY = ys.Count > 0 ? ys.Max() : 1.0;
        double span = Math.Max(maxX - minX, maxY - minY);
        double scale = span > 0 ? 1400.0 / span : 1.0;

        var placedPts = new List<(double X, double Y)>();
        foreach (var n in topo)
        {
            string nodeType = n.GetType().Name;
            int stnOrGage = n switch
            {
                HeadwaterInflowNode hw => hw.GageId,
                DiversionNode div => div.StationId,
                StreamGageNode sg => sg.GageId,
                _ => 0
            };
            double cap = n is ReservoirNode res ? res.CapacityAf : 0.0;
            bool isOutlet = n is StreamGageNode g && g.IsOutlet;
            string escName = System.Security.SecurityElement.Escape(n.Name) ?? n.NodeId;

            double yedX = n.X.HasValue ? 100.0 + (n.X.Value - minX) * scale : 100.0;
            double yedY = n.Y.HasValue ? 100.0 + (maxY - n.Y.Value) * scale : 100.0;
            while (placedPts.Any(p => double.Hypot(p.X - yedX, p.Y - yedY) < 14.0))
            {
                yedX += 10.0;
                yedY += 10.0;
            }
            placedPts.Add((yedX, yedY));

            string fillColor = n switch
            {
                ReservoirNode => "#4A90E2",
                StreamGageNode => "#50E3C2",
                HeadwaterInflowNode => "#7ED321",
                DiversionNode => "#F5A623",
                _ => "#D0D0D0"
            };
            string shapeType = n is ReservoirNode ? "trapezoid2" : (n is StreamGageNode ? "diamond" : "ellipse");

            sb.AppendLine($"    <node id=\"{System.Security.SecurityElement.Escape(n.NodeId)}\">");
            sb.AppendLine($"      <data key=\"d_label\">{escName}</data>");
            sb.AppendLine($"      <data key=\"d_type\">{nodeType}</data>");
            sb.AppendLine($"      <data key=\"d_reach\">{(reachOf is null ? n.ReachIndex : reachOf(n))}</data>");
            sb.AppendLine($"      <data key=\"d_id\">{stnOrGage}</data>");
            sb.AppendLine($"      <data key=\"d_cap\">{cap:F1}</data>");
            sb.AppendLine($"      <data key=\"d_outlet\">{isOutlet.ToString().ToLowerInvariant()}</data>");
            if (extras.RulesOf?.Invoke(n) is { Length: > 0 } rules) sb.AppendLine($"      <data key=\"d_rules\">{System.Security.SecurityElement.Escape(rules)}</data>");
            sb.AppendLine("      <data key=\"d_ongraph\">true</data>");
            if (extras.NodeLegacy?.TryGetValue(n.NodeId, out var nl) == true)
            {
                if (nl.LegacyReach > 0) { sb.AppendLine($"      <data key=\"d_lreach\">{nl.LegacyReach}</data>"); sb.AppendLine($"      <data key=\"d_lname\">{System.Security.SecurityElement.Escape(nl.LegacyReachName)}</data>"); }
                if (nl.NhdStream.Length > 0) sb.AppendLine($"      <data key=\"d_nhd\">{System.Security.SecurityElement.Escape(nl.NhdStream)}</data>");
            }
            if (n.X.HasValue && n.Y.HasValue)
            {
                sb.AppendLine($"      <data key=\"d_x\">{n.X.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}</data>");
                sb.AppendLine($"      <data key=\"d_y\">{n.Y.Value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}</data>");
            }
            sb.AppendLine("      <data key=\"d_nodegraphics\">");
            sb.AppendLine("        <y:ShapeNode>");
            sb.AppendLine($"          <y:Geometry height=\"18.0\" width=\"18.0\" x=\"{yedX.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}\" y=\"{yedY.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}\"/>");
            sb.AppendLine($"          <y:Fill color=\"{fillColor}\" transparent=\"false\"/>");
            sb.AppendLine("          <y:BorderStyle color=\"#000000\" type=\"line\" width=\"1.0\"/>");
            sb.AppendLine($"          <y:NodeLabel visible=\"false\">{escName}</y:NodeLabel>");
            sb.AppendLine($"          <y:Shape type=\"{shapeType}\"/>");
            sb.AppendLine("        </y:ShapeNode>");
            sb.AppendLine("      </data>");
            sb.AppendLine("    </node>");
        }

        foreach (var e in _edges)
        {
            string eLabel = e.LagDays > 0 ? $"Lag: {e.LagDays}d" : "";
            sb.AppendLine($"    <edge id=\"{System.Security.SecurityElement.Escape(e.EdgeId)}\" source=\"{System.Security.SecurityElement.Escape(e.FromNode.NodeId)}\" target=\"{System.Security.SecurityElement.Escape(e.ToNode.NodeId)}\">");
            sb.AppendLine($"      <data key=\"e_label\">{eLabel}</data>");
            sb.AppendLine($"      <data key=\"e_lag\">{e.LagDays}</data>");
            sb.AppendLine($"      <data key=\"e_eff\">{e.ConveyanceEfficiency.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}</data>");
            string eType = e.IsReturnFlowPath || e.ReachSubtype == 4 ? "return" : e.ReachSubtype switch { 2 => "tributary", 3 => "canal", _ => "river" };
            sb.AppendLine($"      <data key=\"e_type\">{eType}</data>");
            if (extras.EdgeLegacy?.TryGetValue(e.EdgeId, out var el) == true)
            {
                if (el.LegacyReach > 0) { sb.AppendLine($"      <data key=\"e_lreach\">{el.LegacyReach}</data>"); sb.AppendLine($"      <data key=\"e_lname\">{System.Security.SecurityElement.Escape(el.LegacyReachName)}</data>"); }
                if (el.NhdStream.Length > 0) sb.AppendLine($"      <data key=\"e_nhd\">{System.Security.SecurityElement.Escape(el.NhdStream)}</data>");
            }
            if (extras.PrimaryEdgeIds is not null) sb.AppendLine($"      <data key=\"e_main\">{extras.PrimaryEdgeIds.Contains(e.EdgeId).ToString().ToLowerInvariant()}</data>");
            if (e.ReturnFraction > 0) sb.AppendLine($"      <data key=\"e_ret\">{e.ReturnFraction.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}</data>");
            var (eCol, eLine, eWidth) = eType switch { "river" => ("#1F4E99", "line", "2.5"), "tributary" => ("#5B9BD5", "line", "1.5"), "canal" => ("#E07B00", "dashed", "1.0"), _ => ("#2E8B57", "dotted", "1.0") };
            sb.AppendLine("      <data key=\"e_edgegraphics\">");
            sb.AppendLine("        <y:PolyLineEdge>");
            sb.AppendLine($"          <y:LineStyle color=\"{eCol}\" type=\"{eLine}\" width=\"{eWidth}\"/>");
            sb.AppendLine("          <y:Arrows source=\"none\" target=\"standard\"/>");
            sb.AppendLine("        </y:PolyLineEdge>");
            sb.AppendLine("      </data>");
            sb.AppendLine("    </edge>");
        }

        // stations placed in a gain reach by their legacy reach because they have no node: unconnected, in a column right of the map
        if (extras.OffGraphStations is { Count: > 0 } og)
        {
            double colX = (placedPts.Count > 0 ? placedPts.Max(p => p.X) : 100.0) + 120.0;
            int k = 0;
            foreach (var o in og.OrderBy(o => o.Reach).ThenBy(o => o.StationId))
            {
                string esc = System.Security.SecurityElement.Escape(o.Label) ?? o.Id;
                double ox = colX + (k / 60) * 160.0, oy = 100.0 + (k % 60) * 24.0; k++;
                sb.AppendLine($"    <node id=\"{System.Security.SecurityElement.Escape(o.Id)}\">");
                sb.AppendLine($"      <data key=\"d_label\">{esc}</data>");
                sb.AppendLine("      <data key=\"d_type\">OffGraphStation</data>");
                sb.AppendLine($"      <data key=\"d_reach\">{o.Reach}</data>");
                sb.AppendLine($"      <data key=\"d_id\">{o.StationId}</data>");
                sb.AppendLine("      <data key=\"d_ongraph\">false</data>");
                if (o.Rules is { Length: > 0 }) sb.AppendLine($"      <data key=\"d_rules\">{System.Security.SecurityElement.Escape(o.Rules)}</data>");
                sb.AppendLine("      <data key=\"d_nodegraphics\">");
                sb.AppendLine("        <y:ShapeNode>");
                sb.AppendLine($"          <y:Geometry height=\"14.0\" width=\"14.0\" x=\"{ox.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}\" y=\"{oy.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}\"/>");
                sb.AppendLine("          <y:Fill color=\"#D0021B\" transparent=\"false\"/>");
                sb.AppendLine("          <y:BorderStyle color=\"#000000\" type=\"dashed\" width=\"1.0\"/>");
                sb.AppendLine($"          <y:NodeLabel visible=\"true\" fontSize=\"9\">{o.StationId} {esc} (reach {o.Reach})</y:NodeLabel>");
                sb.AppendLine("          <y:Shape type=\"rectangle\"/>");
                sb.AppendLine("        </y:ShapeNode>");
                sb.AppendLine("      </data>");
                sb.AppendLine("    </node>");
            }
        }
        sb.AppendLine("  </graph>");
        sb.AppendLine("</graphml>");
        return sb.ToString();
    }

    public static RiverNetwork? LoadFromGisCsvs(string gisDir, string basinId)
    {
        string nodeCsv = Path.Combine(gisDir, $"{basinId}_nodes.csv");
        string edgeCsv = Path.Combine(gisDir, $"{basinId}_edges.csv");
        if (!File.Exists(nodeCsv) || !File.Exists(edgeCsv)) return null;

        var net = new RiverNetwork();
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        foreach (var line in File.ReadLines(nodeCsv).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            // Split CSV respecting quoted NodeName
            var cols = System.Text.RegularExpressions.Regex.Split(line, ",(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)");
            if (cols.Length < 11) continue;

            string id = cols[0].Trim();
            string name = cols[1].Trim().Trim('"').Replace("\"\"", "\"");
            int sub = int.TryParse(cols[3].Trim(), System.Globalization.NumberStyles.Integer, inv, out var pSub) ? pSub : 3;
            int reach = int.TryParse(cols[5].Trim(), System.Globalization.NumberStyles.Integer, inv, out var pReach) ? pReach : 0;
            int stnOrGage = int.TryParse(cols[6].Trim(), System.Globalization.NumberStyles.Integer, inv, out var pStn) ? pStn : 0;
            double cap = double.TryParse(cols[7].Trim(), System.Globalization.NumberStyles.Float, inv, out var pCap) ? pCap : 0.0;
            bool isOut = cols[8].Trim() == "1";
            double? x = double.TryParse(cols[9], System.Globalization.NumberStyles.Float, inv, out double px) ? px : null;
            double? y = double.TryParse(cols[10], System.Globalization.NumberStyles.Float, inv, out double py) ? py : null;

            RiverNode node = sub switch
            {
                1 => new HeadwaterInflowNode { NodeId = id, Name = name, ReachIndex = reach, GageId = stnOrGage, X = x, Y = y },
                2 => new ReservoirNode { NodeId = id, Name = name, ReachIndex = reach, CapacityAf = cap, X = x, Y = y },
                4 => new ReturnFlowInflowNode { NodeId = id, Name = name, ReachIndex = reach, StationId = stnOrGage, X = x, Y = y, SourceStationId = (cols.Length > 14 && int.TryParse(cols[14], out var srcS)) ? srcS : null, ReturnFraction = (cols.Length > 15 && double.TryParse(cols[15], inv, out var rFrac)) ? rFrac : 0.0, ReturnLagDays = (cols.Length > 16 && int.TryParse(cols[16], out var rLag)) ? rLag : 0 },
                5 => new ConfluenceNode { NodeId = id, Name = name, ReachIndex = reach, StationId = stnOrGage, X = x, Y = y },
                6 => new StreamGageNode { NodeId = id, Name = name, ReachIndex = reach, GageId = stnOrGage, IsOutlet = isOut, X = x, Y = y },
                _ => new DiversionNode { NodeId = id, Name = name, ReachIndex = reach, StationId = stnOrGage, X = x, Y = y, UnmeasuredMode = (cols.Length > 11 && Enum.TryParse<UnmeasuredDemandMode>(cols[11], true, out var um)) ? um : UnmeasuredDemandMode.Measured, IndexStationId = (cols.Length > 12 && int.TryParse(cols[12], out var idxS)) ? idxS : null, IndexMultiplier = (cols.Length > 13 && double.TryParse(cols[13], inv, out var idxM)) ? idxM : 1.0 }
            };
            net.AddNode(node);
        }

        foreach (var line in File.ReadLines(edgeCsv).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');
            if (cols.Length < 9) continue;
            string edgeId = cols[0].Trim(), fromId = cols[1].Trim(), toId = cols[2].Trim();
            int lag = int.TryParse(cols[7].Trim(), System.Globalization.NumberStyles.Integer, inv, out var pLag) ? pLag : 0;
            double eff = double.TryParse(cols[8].Trim(), System.Globalization.NumberStyles.Float, inv, out var pEff) ? pEff : 1.0;
            if (net.GetNode(fromId) is not null && net.GetNode(toId) is not null)
                { int subCode = (cols.Length > 4 && int.TryParse(cols[4], out var sc)) ? sc : 1; bool isRf = subCode == 4; double rf = (isRf && cols.Length > 13 && double.TryParse(cols[13], inv, out var prf)) ? prf : 0.0; net.Connect(fromId, toId, lag, eff, isRf, rf, subCode, edgeId); }
        }
        return net;
    }

    public void ExportToGisCsvs(string outDir, string basinId)
    {
        Directory.CreateDirectory(outDir);
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        var nodeLines = new List<string> { "NodeId,NodeName,BasinId,NodeSubtype,SubtypeName,ReachIndex,StationOrGageId,CapacityAf,IsOutlet,UtmX,UtmY" };
        foreach (var n in GetTopologicalOrder())
        {
            (int code, string subName) = n switch
            {
                HeadwaterInflowNode => (1, "HeadwaterInflow"),
                ReservoirNode => (2, "Reservoir"),
                DiversionNode => (3, "Diversion"),
                ReturnFlowInflowNode => (4, "ExchangeWell"),   // subtype 4: exchange wells pumping into the river or a canal (was "ReturnFlowInflow")
                ConfluenceNode => (5, "Confluence"),
                StreamGageNode => (6, "StreamGage"),
                _ => (3, "Diversion")
            };
            int stnOrGage = n switch { HeadwaterInflowNode h => h.GageId, DiversionNode d => d.StationId, StreamGageNode s => s.GageId, _ => 0 };
            double cap = n is ReservoirNode r ? r.CapacityAf : 0.0;
            int isOut = (n is StreamGageNode g && g.IsOutlet) ? 1 : 0;
            string safeName = "\"" + n.Name.Replace("\"", "\"\"") + "\"";
            string xStr = n.X.HasValue ? n.X.Value.ToString("F2", inv) : "";
            string yStr = n.Y.HasValue ? n.Y.Value.ToString("F2", inv) : "";
            var dNode = n as DiversionNode; string umStr = dNode?.UnmeasuredMode.ToString() ?? "Measured"; string idxStnStr = dNode?.IndexStationId?.ToString() ?? ""; string idxMultStr = (dNode?.IndexMultiplier ?? 1.0).ToString("F4", inv); var rfNode = n as ReturnFlowInflowNode; string srcStnStr = rfNode?.SourceStationId?.ToString() ?? ""; string nRfStr = (rfNode?.ReturnFraction ?? 0.0).ToString("F4", inv); string nLagStr = (rfNode?.ReturnLagDays ?? 0).ToString(); nodeLines.Add($"{n.NodeId},{safeName},{basinId},{code},{subName},{n.ReachIndex},{stnOrGage},{cap.ToString("F1", inv)},{isOut},{xStr},{yStr},{umStr},{idxStnStr},{idxMultStr},{srcStnStr},{nRfStr},{nLagStr}");
        }
        File.WriteAllLines(Path.Combine(outDir, $"{basinId}_nodes.csv"), nodeLines, System.Text.Encoding.UTF8);

        var edgeLines = new List<string> { "EdgeId,FromNodeId,ToNodeId,BasinId,ReachSubtype,SubtypeName,ReachIndex,LagDays,Efficiency,X1,Y1,X2,Y2" };
        foreach (var e in _edges)
        {
            bool isTrib = e.FromNode.Name.Contains("Tributary", StringComparison.OrdinalIgnoreCase)
                       || e.FromNode.Name.Contains("Fork", StringComparison.OrdinalIgnoreCase)
                       || e.FromNode.Name.Contains("Creek", StringComparison.OrdinalIgnoreCase);
            bool isRet = e.FromNode is ReturnFlowInflowNode || e.ToNode is ReturnFlowInflowNode;
            (int rCode, string rName) = isRet ? (4, "ReturnFlowPath") : (isTrib ? (2, "TributaryReach") : (1, "MainstemReach"));

            string x1 = e.FromNode.X?.ToString("F2", inv) ?? "";
            string y1 = e.FromNode.Y?.ToString("F2", inv) ?? "";
            string x2 = e.ToNode.X?.ToString("F2", inv) ?? "";
            string y2 = e.ToNode.Y?.ToString("F2", inv) ?? "";
            edgeLines.Add($"{e.EdgeId},{e.FromNode.NodeId},{e.ToNode.NodeId},{basinId},{rCode},{rName},{e.ToNode.ReachIndex},{e.LagDays},{e.ConveyanceEfficiency.ToString("F4", inv)},{x1},{y1},{x2},{y2}");
        }
        File.WriteAllLines(Path.Combine(outDir, $"{basinId}_edges.csv"), edgeLines, System.Text.Encoding.UTF8);
    }

    public void ExportToGraphMl(string outputPath, Func<RiverNode, int>? reachOf = null) => ExportToGraphMl(outputPath, new GraphMlExtras(ReachOf: reachOf));

    public void ExportToGraphMl(string outputPath, GraphMlExtras extras)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllText(outputPath, ToGraphMl(extras), System.Text.Encoding.UTF8);
    }
}


















