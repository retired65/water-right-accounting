"""Export a basin's accounting network from the geodatabase to basins/gis_export/<basin>_nodes.csv and _edges.csv, exactly as Pro
tool 1 (IdwrWaterAccounting.pyt) writes them, without running the model. Reads the gdb only.
    python scripts/export_gis_network.py <gdb> <basin_id>"""
import csv, os, sys, arcpy

gdb, basin_id = sys.argv[1], sys.argv[2]
out = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "basins", "gis_export")
nodes_fc, edges_fc = os.path.join(gdb, "AccountingNodes"), os.path.join(gdb, "AccountingReaches")
where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"
navail = {f.name for f in arcpy.ListFields(nodes_fc)}
has_unmeas = {"UnmeasuredMode", "IndexStationId", "IndexMultiplier"}.issubset(navail)
has_node_rf = {"SourceStationId", "ReturnFraction", "ReturnLagDays"}.issubset(navail)
sub_map = {1: "HeadwaterInflow", 2: "Reservoir", 3: "Diversion", 4: "ExchangeWell", 5: "Confluence", 6: "StreamGage"}
fields = ["NodeId", "NodeName", "BasinId", "NodeSubtype", "ReachIndex", "StationOrGageId", "CapacityAf", "IsOutlet", "SHAPE@XY"]
if has_unmeas: fields += ["UnmeasuredMode", "IndexStationId", "IndexMultiplier"]
if has_node_rf: fields += ["SourceStationId", "ReturnFraction", "ReturnLagDays"]
nn = ne = 0
with open(os.path.join(out, f"{basin_id}_nodes.csv"), "w", newline="", encoding="utf-8") as fp:
    w = csv.writer(fp)
    w.writerow(["NodeId", "NodeName", "BasinId", "NodeSubtype", "SubtypeName", "ReachIndex", "StationOrGageId", "CapacityAf", "IsOutlet", "LonX", "LatY",
                "UnmeasuredMode", "IndexStationId", "IndexMultiplier", "SourceStationId", "ReturnFraction", "ReturnLagDays"])
    with arcpy.da.SearchCursor(nodes_fc, fields, where) as cur:
        for row in cur:
            x, y = (row[8][0] or 0.0, row[8][1] or 0.0) if row[8] else (0.0, 0.0)
            um = (row[9] or "Measured") if has_unmeas else "Measured"
            idx_s = (row[10] if row[10] is not None else "") if has_unmeas else ""
            idx_m = f"{row[11]:.4f}" if (has_unmeas and row[11] is not None) else "1.0000"
            o = 12 if has_unmeas else 9
            src_s = row[o] if (has_node_rf and row[o] is not None) else ""
            n_rf = f"{row[o + 1]:.4f}" if (has_node_rf and row[o + 1] is not None) else "0.0000"
            n_lag = row[o + 2] if (has_node_rf and row[o + 2] is not None) else 0
            w.writerow([row[0], row[1], row[2], row[3], sub_map.get(row[3], "Diversion"), row[4], row[5], f"{(row[6] or 0.0):.1f}", (row[7] or 0),
                        f"{x:.2f}", f"{y:.2f}", um, idx_s, idx_m, src_s, n_rf, n_lag]); nn += 1
has_rf = "ReturnFraction" in {f.name for f in arcpy.ListFields(edges_fc)}
ef = ["EdgeId", "FromNodeId", "ToNodeId", "BasinId", "ReachSubtype", "ReachIndex", "LagDays", "Efficiency", "SHAPE@"] + (["ReturnFraction"] if has_rf else [])
rsub = {1: "MainstemReach", 2: "TributaryReach", 3: "BranchDiversionChannel", 4: "ReturnFlowPath"}
with open(os.path.join(out, f"{basin_id}_edges.csv"), "w", newline="", encoding="utf-8") as fp:
    w = csv.writer(fp)
    w.writerow(["EdgeId", "FromNodeId", "ToNodeId", "BasinId", "ReachSubtype", "SubtypeName", "ReachIndex", "LagDays", "Efficiency", "X1", "Y1", "X2", "Y2", "ReturnFraction"])
    with arcpy.da.SearchCursor(edges_fc, ef, where) as cur:
        for row in cur:
            g = row[8]; p1 = g.firstPoint if g else None; p2 = g.lastPoint if g else None
            rf = row[9] if (has_rf and row[4] == 4 and row[9] is not None) else (0.45 if row[4] == 4 else 0.0)
            w.writerow([row[0], row[1], row[2], row[3], row[4], rsub.get(row[4], "MainstemReach"), row[5], row[6], f"{row[7]:.4f}",
                        f"{p1.X:.2f}" if p1 else "0.00", f"{p1.Y:.2f}" if p1 else "0.00", f"{p2.X:.2f}" if p2 else "0.00", f"{p2.Y:.2f}" if p2 else "0.00", f"{rf:.4f}"]); ne += 1
print(f"{nn} nodes, {ne} edges -> {out}")
