import sys, os, arcpy

def parse_int(val):
    try:
        s = str(val).strip()
        return int(float(s)) if s and s.lower() != "none" else 0
    except Exception:
        return 0

def init_basin_gdb(target_gdb, basin_id, template_gdb=r"D:\WRA\c4Basins\gis\Payette.gdb", cleanup_legacy=True):
    arcpy.ClearWorkspaceCache_management()
    wra_nodes = os.path.join(target_gdb, "WRA_Nodes")
    wra_edges = os.path.join(target_gdb, "WRA_Edges")
    if not arcpy.Exists(wra_nodes) or not arcpy.Exists(wra_edges):
        raise RuntimeError(f"Missing WRA_Nodes or WRA_Edges in {target_gdb}")

    sr = arcpy.Describe(wra_nodes).spatialReference

    # 1. Create AccountingNodes and AccountingReaches using Payette.gdb schema template
    for fc, geom_type in [("AccountingNodes", "POINT"), ("AccountingReaches", "POLYLINE")]:
        out_fc = os.path.join(target_gdb, fc)
        tmpl_fc = os.path.join(template_gdb, fc)
        if arcpy.Exists(out_fc):
            arcpy.management.Delete(out_fc)
        arcpy.management.CreateFeatureclass(target_gdb, fc, geom_type, template=tmpl_fc, spatial_reference=sr)
        print(f"Created {out_fc} from Payette template.")

    acc_nodes = os.path.join(target_gdb, "AccountingNodes")
    acc_edges = os.path.join(target_gdb, "AccountingReaches")

    # 2. Populate AccountingNodes from WRA_Nodes
    id_map, used_ids = {}, set()
    in_n = ["NodeId", "Name", "NodeType", "NodeSubtype", "StationId", "ReservoirCapacity", "IsActive", "LagDays", "SHAPE@"]
    out_n = ["NodeId", "NodeName", "BasinId", "NodeSubtype", "WraNodeSubtype", "ReachIndex", "StationOrGageId", "CapacityAf", "IsOutlet", "SourceStationId", "ReturnFraction", "ReturnLagDays", "IsActive", "SHAPE@"]

    with arcpy.da.SearchCursor(wra_nodes, in_n) as scur, arcpy.da.InsertCursor(acc_nodes, out_n) as icur:
        for wid, nm, ntype, wsub, stn_raw, res_cap, is_act, lag, shp in scur:
            stn = parse_int(stn_raw)
            wsub_i = parse_int(wsub)
            nt = (ntype or "").strip()
            is_outlet = 0

            if nt == "StorageReservoir" or wsub_i == 5:
                nsub, nid = 2, (f"RES_{stn}" if stn > 100000 else f"RES_{wid}")
            elif nt == "Source" or wsub_i == 2:
                nsub, nid = 1, f"SRC_{wid}"
            elif nt == "Streamflow" or wsub_i == 1:
                nsub, nid = 6, (f"GAGE_{stn}" if stn > 100000 else f"WRA_{wid}")
            elif nt == "Sink" or wsub_i == 3:
                nsub, nid, is_outlet = 6, f"WRA_{wid}", 1
            elif nt == "Discharge" or wsub_i == 8:
                nsub, nid = 5, f"WRA_{wid}"
            elif nt in ("Diversion", "BranchDiversion", "PointOfDiversion") or wsub_i in (12, 17, 18):
                nsub, nid = 3, (f"DIV_{stn}" if stn > 100000 else f"DIV_{wid}")
            else:
                nsub, nid = 6, f"WRA_{wid}"

            if nid in used_ids:
                nid = f"{nid}_{wid}"
            used_ids.add(nid)
            id_map[wid] = nid
            active_flag = 1 if is_act in (None, 1, True) else 0
            cap_val = float(res_cap) if res_cap not in (None, "") else 0.0
            icur.insertRow([nid, nm or nid, basin_id, nsub, wsub_i, 1, stn, cap_val, is_outlet, 0, 0.0, parse_int(lag), active_flag, shp])

    # 3. Populate AccountingReaches from WRA_Edges
    in_e = ["EdgeId", "FromNodeId", "ToNodeId", "Name", "EdgeSubtype", "LossFraction", "IsActive", "LagDays", "SHAPE@"]
    out_e = ["EdgeId", "FromNodeId", "ToNodeId", "BasinId", "ReachSubtype", "WraEdgeSubtype", "ReachIndex", "LagDays", "Efficiency", "ReturnFraction", "ReachName", "IsActive", "SHAPE@"]
    ecnt = 0
    with arcpy.da.SearchCursor(wra_edges, in_e) as scur, arcpy.da.InsertCursor(acc_edges, out_e) as icur:
        for eid, fn, tn, rnm, esub, loss, is_act, lag, shp in scur:
            from_id = id_map.get(fn, f"WRA_{fn}")
            to_id = id_map.get(tn, f"WRA_{tn}")
            rsub = 3 if (from_id.startswith("RES_") and to_id.startswith("DIV_")) else 1
            eff = max(0.0, 1.0 - float(loss)) if loss not in (None, "") else 1.0
            active_flag = 1 if is_act in (None, 1, True) else 0
            icur.insertRow([f"WRA_E_{eid}", from_id, to_id, basin_id, rsub, parse_int(esub), 1, parse_int(lag), eff, 0.0, rnm or basin_id, active_flag, shp])
            ecnt += 1

    print(f"Populated {len(id_map)} AccountingNodes and {ecnt} AccountingReaches for '{basin_id}'.")

    # 4. Optionally delete intermediate legacy feature classes (keeping Legacy_WRPODs)
    if cleanup_legacy:
        for fc in ["Legacy_Reaches", "Legacy_Nodes", "Legacy_WaterBodies", "WRA_Edges", "WRA_Nodes"]:
            p = os.path.join(target_gdb, fc)
            if arcpy.Exists(p):
                arcpy.management.Delete(p)
                print(f"Cleaned up {fc}")

if __name__ == "__main__":
    if len(sys.argv) < 3:
        print("Usage: python init_basin_gdb.py <target_gdb> <basin_id>")
        sys.exit(1)
    init_basin_gdb(sys.argv[1], sys.argv[2])
