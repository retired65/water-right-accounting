import arcpy, csv, os, subprocess

class Toolbox(object):
    def __init__(self):
        self.label = "IDWR Water Accounting Suite"
        self.alias = "idwr_water_accounting"
        self.tools = [SyncAndRunWaterAccounting, ApplyBasinMapSymbology, TraceReachesAlongNhd, ValidateAccountingNetwork, LocateDiversionsFromWrpod]

class SyncAndRunWaterAccounting(object):
    def __init__(self):
        self.label = "Sync Edited Network & Run IDWR Water Accounting"
        self.description = "Exports edited AccountingNodes and AccountingReaches from IdwrWaterAccounting.gdb, runs the standalone .NET 8 accounting engine, and loads daily results for ArcGIS Pro charting."
        self.canRunInBackground = False

    def getParameterInfo(self):
        # Optional Watermaster Adjustments JSON parameter supported via --adjustments
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"

        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "boise_wd63"

        p_data = arcpy.Parameter(displayName="Legacy Basin Data Folder (.RTS / .HST)", name="data_dir", datatype="DEFolder", parameterType="Required", direction="Input")
        p_data.value = r"D:\Data\BoiseRiver"

        p_solver = arcpy.Parameter(displayName="Natural Flow Solver Mode", name="solver_mode", datatype="GPString", parameterType="Required", direction="Input")
        p_solver.filter.type = "ValueList"
        p_solver.filter.list = ["DirectPass", "Iterative"]
        p_solver.value = "DirectPass"

        p_clim = arcpy.Parameter(displayName="Optional Climate Evaporation CSV (Temp / Precip / Pan Evap)", name="climate_csv", datatype="DEFile", parameterType="Optional", direction="Input")
        p_cont = arcpy.Parameter(displayName="Continuous Multi-Year Run", name="continuous_mode", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_cont.value = False
        p_wrc = arcpy.Parameter(displayName="Optional Water-Right Changes JSON", name="water_right_changes", datatype="DEFile", parameterType="Optional", direction="Input"); p_wrc.filter.list = ["json"]; p_stc = arcpy.Parameter(displayName="Optional Storage Changes JSON", name="storage_changes", datatype="DEFile", parameterType="Optional", direction="Input"); p_stc.filter.list = ["json"]
        p_model = arcpy.Parameter(displayName="Accounting & Routing Model", name="accounting_model", datatype="GPString", parameterType="Required", direction="Input")
        p_model.filter.type = "ValueList"
        p_model.filter.list = ["GIS Network Routing (Edited Geodatabase)", "Legacy Basin Model (.RTS / .STOCRY)", "Legacy STORPT Reconciliation (Chapter 9)"]
        p_model.value = "GIS Network Routing (Edited Geodatabase)"
        return [p_gdb, p_basin, p_data, p_model, p_solver, p_clim, p_cont, p_wrc, p_stc]

    def execute(self, parameters, messages):
        gdb_path = parameters[0].valueAsText
        basin_id = parameters[1].valueAsText
        data_dir = parameters[2].valueAsText
        accounting_model = parameters[3].valueAsText if len(parameters) > 3 else "GIS Network Routing (Edited Geodatabase)"
        solver_mode = parameters[4].valueAsText if len(parameters) > 4 else "DirectPass"
        climate_csv = parameters[5].valueAsText if len(parameters) > 5 else None
        continuous_mode = bool(parameters[6].value) if len(parameters) > 6 else False
        wr_changes_json = parameters[7].valueAsText if len(parameters) > 7 else None
        st_changes_json = parameters[8].valueAsText if len(parameters) > 8 else None

        repo_root = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting"
        gis_dir = os.path.join(repo_root, "basins", "gis_export")
        os.makedirs(gis_dir, exist_ok=True)

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        where = f"BasinId = '{basin_id}'"

        node_fields_avail = {f.name for f in arcpy.ListFields(nodes_fc)}
        has_unmeas = {"UnmeasuredMode", "IndexStationId", "IndexMultiplier"}.issubset(node_fields_avail)

        node_csv = os.path.join(gis_dir, f"{basin_id}_nodes.csv")
        with open(node_csv, "w", newline="", encoding="utf-8") as fp:
            w = csv.writer(fp)
            w.writerow(["NodeId","NodeName","BasinId","NodeSubtype","SubtypeName","ReachIndex","StationOrGageId","CapacityAf","IsOutlet","LonX","LatY","UnmeasuredMode","IndexStationId","IndexMultiplier","SourceStationId","ReturnFraction","ReturnLagDays"])
            sub_map = {1:"HeadwaterInflow",2:"Reservoir",3:"Diversion",4:"ReturnFlowInflow",5:"Confluence",6:"StreamGage"}
            read_fields = ["NodeId","NodeName","BasinId","NodeSubtype","ReachIndex","StationOrGageId","CapacityAf","IsOutlet","SHAPE@XY"]
            if has_unmeas:
                read_fields += ["UnmeasuredMode","IndexStationId","IndexMultiplier"]
            has_node_rf = {"SourceStationId", "ReturnFraction", "ReturnLagDays"}.issubset(node_fields_avail)
            if has_node_rf:
                read_fields += ["SourceStationId", "ReturnFraction", "ReturnLagDays"]
            with arcpy.da.SearchCursor(nodes_fc, read_fields, where) as cur:
                for row in cur:
                    x, y = (row[8][0] or 0.0, row[8][1] or 0.0) if row[8] else (0.0, 0.0)
                    um = (row[9] or "Measured") if has_unmeas else "Measured"
                    idx_s = (row[10] if row[10] is not None else "") if has_unmeas else ""
                    idx_m = f"{row[11]:.4f}" if (has_unmeas and row[11] is not None) else "1.0000"
                    rf_off = 12 if has_unmeas else 9
                    src_s = (row[rf_off] if (has_node_rf and row[rf_off] is not None) else "")
                    n_rf = f"{row[rf_off+1]:.4f}" if (has_node_rf and row[rf_off+1] is not None) else "0.0000"
                    n_lag = (row[rf_off+2] if (has_node_rf and row[rf_off+2] is not None) else 0)
                    w.writerow([row[0], row[1], row[2], row[3], sub_map.get(row[3], "Diversion"), row[4], row[5], f"{row[6]:.1f}", row[7], f"{x:.2f}", f"{y:.2f}", um, idx_s, idx_m, src_s, n_rf, n_lag])

        edge_fields_avail = {f.name for f in arcpy.ListFields(edges_fc)}
        has_rf = "ReturnFraction" in edge_fields_avail
        edge_fields = ["EdgeId","FromNodeId","ToNodeId","BasinId","ReachSubtype","ReachIndex","LagDays","Efficiency","SHAPE@"]
        if has_rf:
            edge_fields.append("ReturnFraction")

        edge_csv = os.path.join(gis_dir, f"{basin_id}_edges.csv")
        with open(edge_csv, "w", newline="", encoding="utf-8") as fp:
            w = csv.writer(fp)
            w.writerow(["EdgeId","FromNodeId","ToNodeId","BasinId","ReachSubtype","SubtypeName","ReachIndex","LagDays","Efficiency","X1","Y1","X2","Y2","ReturnFraction"])
            rsub_map = {1:"MainstemReach",2:"TributaryReach",3:"BranchDiversionChannel",4:"ReturnFlowPath"}
            with arcpy.da.SearchCursor(edges_fc, edge_fields, where) as cur:
                for row in cur:
                    geom = row[8]
                    p1 = geom.firstPoint if geom else None
                    p2 = geom.lastPoint if geom else None
                    rf_val = (row[9] if (has_rf and row[4] == 4 and row[9] is not None) else (0.45 if row[4] == 4 else 0.0))
                    w.writerow([
                        row[0], row[1], row[2], row[3], row[4],
                        rsub_map.get(row[4], "MainstemReach"), row[5], row[6], f"{row[7]:.4f}",
                        f"{p1.X:.2f}" if p1 else "0.00", f"{p1.Y:.2f}" if p1 else "0.00",
                        f"{p2.X:.2f}" if p2 else "0.00", f"{p2.Y:.2f}" if p2 else "0.00",
                        f"{rf_val:.4f}"
                    ])

        cmd = ["dotnet", "run", "--project", os.path.join(repo_root, "src", "Idwr.WaterAccounting.Cli"), "--", "--basin", basin_id, "--dir", data_dir, "--export-timeseries", "--export-report"]
        if accounting_model == "GIS Network Routing (Edited Geodatabase)":
            cmd.append("--use-gis-network")
        elif accounting_model == "Legacy STORPT Reconciliation (Chapter 9)":
            cmd.append("--storage-report-mode")
        if solver_mode == "Iterative":
            cmd.append("--iterative")
        if continuous_mode:
            cmd.append("--continuous")
        if climate_csv:
            cmd.extend(["--climate-csv", climate_csv])
        if wr_changes_json: cmd.extend(["--water-right-changes", wr_changes_json])
        if st_changes_json: cmd.extend(["--storage-changes", st_changes_json])

        proc = subprocess.run(cmd, cwd=repo_root, capture_output=True, text=True)
        for line in proc.stdout.splitlines():
            arcpy.AddMessage(line)
        if proc.returncode != 0:
            arcpy.AddError(proc.stderr)
            return

        for suffix, prefix in [("storage_timeseries.csv", "StorageDaily"), ("station_timeseries.csv", "StationDaily"), ("edge_timeseries.csv", "EdgeDaily")]:
            csv_path = os.path.join(gis_dir, f"{basin_id}_{suffix}")
            tbl_name = f"{prefix}_{basin_id}"
            tbl_path = os.path.join(gdb_path, tbl_name)
            if os.path.exists(csv_path):
                if arcpy.Exists(tbl_path):
                    arcpy.Delete_management(tbl_path)
                arcpy.TableToTable_conversion(csv_path, gdb_path, tbl_name)
                f_map = {f.name: f.type for f in arcpy.ListFields(tbl_path)}
                date_src = next((c for c in ("Date", "Date_") if c in f_map), None)
                if date_src:
                    arcpy.AddField_management(tbl_path, "ChartDate", "DATE")
                    arcpy.CalculateField_management(tbl_path, "ChartDate", f"!{date_src}!", "PYTHON3")
                for cname, ftype in f_map.items():
                    if ftype == "String" and cname.endswith("Af"):
                        tcol = cname + "_num"
                        arcpy.AddField_management(tbl_path, tcol, "DOUBLE")
                        arcpy.CalculateField_management(tbl_path, tcol, f"float(!{cname}!) if !{cname}! else 0.0", "PYTHON3")
                        arcpy.DeleteField_management(tbl_path, cname)
                        arcpy.AlterField_management(tbl_path, tcol, cname, cname)
                arcpy.AddMessage(f"Loaded .gdb table: {tbl_path}")

        stn_tbl = os.path.join(gdb_path, f"StationDaily_{basin_id}")
        rel_path = os.path.join(gdb_path, f"NodesToStationDaily_{basin_id}")
        if arcpy.Exists(stn_tbl):
            if arcpy.Exists(rel_path):
                arcpy.Delete_management(rel_path)
            arcpy.CreateRelationshipClass_management(nodes_fc, stn_tbl, rel_path, "SIMPLE", f"Daily Diversions & Flow ({basin_id})", "Accounting Node", "NONE", "ONE_TO_MANY", "NONE", "NodeId", "NodeId")
            arcpy.AddMessage(f"Linked Relationship Class: {rel_path}")

        edge_tbl = os.path.join(gdb_path, f"EdgeDaily_{basin_id}")
        edge_rel = os.path.join(gdb_path, f"ReachesToEdgeDaily_{basin_id}")
        if arcpy.Exists(edge_tbl):
            if arcpy.Exists(edge_rel):
                arcpy.Delete_management(edge_rel)
            arcpy.CreateRelationshipClass_management(edges_fc, edge_tbl, edge_rel, "SIMPLE", f"Daily Routed Natural Flow ({basin_id})", "Accounting Reach", "NONE", "ONE_TO_MANY", "NONE", "EdgeId", "EdgeId")
            arcpy.AddMessage(f"Linked Relationship Class: {edge_rel}")

        _sync_return_flow_toggle_layer(gdb_path, basin_id)

def _sync_return_flow_toggle_layer(gdb_path, basin_filter="ALL"):
    try:
        m = arcpy.mp.ArcGISProject("CURRENT").activeMap
    except Exception:
        return
    if m is None:
        return
    edges_fc = os.path.join(gdb_path, "AccountingReaches")
    if not arcpy.Exists(edges_fc):
        return
    edges_norm = os.path.normcase(os.path.abspath(edges_fc))
    b_clause = f"BasinId = '{basin_filter}' AND " if basin_filter and basin_filter.upper() != "ALL" else ""
    phys_def = f"{b_clause}ReachSubtype <> 4 AND FromNodeId NOT LIKE 'RES_T%' AND ToNodeId NOT LIKE 'RES_T%'"
    ret_def = f"{b_clause}ReachSubtype = 4 AND ReturnFraction > 0"
    ret_name = "Return Flow Links (Conceptual)"

    ret_lyr = None
    for lyr in m.listLayers():
        if lyr.name == ret_name:
            ret_lyr = lyr
        elif lyr.supports("DATASOURCE") and os.path.normcase(os.path.abspath(lyr.dataSource)) == edges_norm:
            if lyr.supports("DEFINITIONQUERY"):
                lyr.definitionQuery = phys_def

    if ret_lyr is None:
        ret_lyr = m.addDataFromPath(edges_fc)
        ret_lyr.name = ret_name
        ret_lyr.visible = False

    if ret_lyr.supports("DEFINITIONQUERY"):
        ret_lyr.definitionQuery = ret_def
    try:
        sym = ret_lyr.symbology
        if hasattr(sym, "renderer") and hasattr(sym.renderer, "symbol"):
            sym.renderer.symbol.color = {"RGB": [197, 0, 255, 100]}
            sym.renderer.symbol.width = 1.5
            try:
                cim = ret_lyr.getDefinition("V3")
                for gl in cim.renderer.symbol.symbol.symbolLayers:
                    if hasattr(gl, "effects"):
                        dash = arcpy.cim.CreateCIMObjectFromClassName("CIMGeometricEffectDashes", "V3")
                        dash.dashTemplate = [6, 4]
                        gl.effects = [dash]
                ret_lyr.setDefinition(cim)
            except Exception:
                pass
            ret_lyr.symbology = sym
    except Exception:
        pass
    arcpy.AddMessage(f"Configured '{ret_name}' toggle layer (unchecked by default) and physical reach filter.")


class ApplyBasinMapSymbology(object):
    def __init__(self):
        self.label = "2. Symbolize Network & Repair Polylines on Active Map"
        self.description = "Repairs missing reach polylines and applies subtype symbology and legend labels to existing AccountingNodes and AccountingReaches layers on the active map."
        self.canRunInBackground = False

    def getParameterInfo(self):
        # Optional Watermaster Adjustments JSON parameter supported via --adjustments
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"

        p_basin = arcpy.Parameter(displayName="Basin Filter (Optional - ALL for all basins)", name="basin_id", datatype="GPString", parameterType="Optional", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["ALL", "boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "ALL"

        p_lyrx = arcpy.Parameter(displayName="Export Reusable .lyrx Layer Files", name="export_lyrx", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_lyrx.value = True
        return [p_gdb, p_basin, p_lyrx]

    def execute(self, parameters, messages):
        gdb_path = parameters[0].valueAsText
        basin_filter = (parameters[1].valueAsText or "ALL").strip()
        export_lyrx = bool(parameters[2].value) if parameters[2].value is not None else False

        nodes_fc = os.path.normcase(os.path.abspath(os.path.join(gdb_path, "AccountingNodes")))
        edges_fc = os.path.normcase(os.path.abspath(os.path.join(gdb_path, "AccountingReaches")))

        sr = arcpy.Describe(nodes_fc).spatialReference
        coords = {nid: arcpy.Point(xy[0], xy[1]) for nid, xy in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"]) if xy and xy[0] is not None}
        repaired = 0
        with arcpy.da.UpdateCursor(edges_fc, ["FromNodeId", "ToNodeId", "SHAPE@"]) as cur:
            for f_id, t_id, geom in cur:
                if geom is None and f_id in coords and t_id in coords:
                    cur.updateRow([f_id, t_id, arcpy.Polyline(arcpy.Array([coords[f_id], coords[t_id]]), sr)])
                    repaired += 1
        arcpy.AddMessage(f"Repaired {repaired} AccountingReaches polyline geometries.")

        try:
            m = arcpy.mp.ArcGISProject("CURRENT").activeMap
        except OSError:
            m = None
        if m is None:
            arcpy.AddWarning("Open a Map tab first (Insert -> New Map), then re-run.")
            return

        existing_sources = {os.path.normcase(os.path.abspath(l.dataSource)) for l in m.listLayers() if l.supports("DATASOURCE")}
        for fc in (edges_fc, nodes_fc):
            if fc not in existing_sources and arcpy.Exists(fc):
                m.addDataFromPath(fc)

        node_styles = {
            1: ([46, 204, 113, 100], 9,  "1 - Headwater Inflow"),
            2: ([52, 152, 219, 100], 12, "2 - Reservoir"),
            3: ([243, 156, 18, 100], 8,  "3 - Diversion"),
            4: ([26, 188, 156, 100], 7,  "4 - Return Flow Inflow"),
            5: ([149, 165, 166, 100], 8, "5 - Confluence"),
            6: ([155, 89, 182, 100], 9,  "6 - Stream Gage"),
        }
        reach_styles = {
            1: ([41, 128, 185, 100], 2.5, "1 - Mainstem"),
            2: ([39, 174, 96, 100],  1.8, "2 - Tributary"),
            3: ([230, 126, 34, 100], 1.5, "3 - Canal Diversion"),
            4: ([0, 188, 212, 100],  1.2, "4 - Return Flow Path"),
        }

        styled_count = 0
        out_dir = os.path.dirname(os.path.abspath(gdb_path))
        for lyr in m.listLayers():
            if not lyr.supports("DATASOURCE"):
                continue
            ds = os.path.normcase(os.path.abspath(lyr.dataSource))
            is_node = (ds == nodes_fc) or (lyr.name.lower() in ("accountingnodes", "networknodes"))
            is_edge = (ds == edges_fc) or (lyr.name.lower() in ("accountingreaches", "networkedges"))
            if not (is_node or is_edge):
                continue

            if lyr.supports("DEFINITIONQUERY"):
                lyr.definitionQuery = "" if basin_filter.upper() == "ALL" else f"BasinId = '{basin_filter}'"

            if hasattr(lyr.symbology, "updateRenderer"):
                sym = lyr.symbology
                sym.updateRenderer("UniqueValueRenderer")
                sym.renderer.fields = ["NodeSubtype" if is_node else "ReachSubtype"]
                style_map = node_styles if is_node else reach_styles
                for g in sym.renderer.groups:
                    for it in g.items:
                        raw_val = str(it.values[0][0]).strip()
                        if not raw_val.isdigit():
                            continue
                        k = int(raw_val)
                        if k in style_map:
                            rgba, sz, lbl = style_map[k]
                            it.symbol.color = {"RGB": rgba}
                            if is_node:
                                it.symbol.size = sz
                            else:
                                it.symbol.width = sz
                            it.label = lbl
                lyr.symbology = sym
                if is_node:
                    lyr.showLabels = True
                styled_count += 1
                if export_lyrx:
                    lyrx_path = os.path.join(out_dir, f"{'AccountingNodes' if is_node else 'AccountingReaches'}.lyrx")
                    lyr.saveACopy(lyrx_path)
                    arcpy.AddMessage(f"Saved layer file -> {lyrx_path}")

        _sync_return_flow_toggle_layer(gdb_path, basin_filter)
        arcpy.AddMessage(f"Symbolized {styled_count} layer(s) on active map (BasinFilter={basin_filter}).")





class TraceReachesAlongNhd(object):
    def __init__(self):
        self.label = "3. Snap & Trace Accounting Reaches Along NHD Flowlines"
        self.description = "Snaps reach endpoints to NHDFlowline, traces the stream path between FromNodeId and ToNodeId, and replaces straight reach lines with multi-vertex NHD stream polylines while keeping all reach attributes."
        self.canRunInBackground = False

    def getParameterInfo(self):
        # Optional Watermaster Adjustments JSON parameter supported via --adjustments
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"

        p_nhd = arcpy.Parameter(displayName="NHD Flowlines Feature Class or Layer (NHDFlowline)", name="nhd_flowlines", datatype=["GPFeatureLayer", "DEFeatureClass"], parameterType="Required", direction="Input"); p_nhd.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb\Payette_NHDFlowline"

        p_basin = arcpy.Parameter(displayName="Basin ID Filter (Optional - Leave Blank for All)", name="basin_id", datatype="GPString", parameterType="Optional", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["ALL", "boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "ALL"

        p_tol = arcpy.Parameter(displayName="Endpoint Snap Tolerance (Meters)", name="snap_tol_m", datatype="GPDouble", parameterType="Required", direction="Input")
        p_tol.value = 750.0

        return [p_gdb, p_nhd, p_basin, p_tol]

    def execute(self, parameters, messages):
        import heapq, math
        gdb_path = parameters[0].valueAsText
        nhd_fc = parameters[1].valueAsText
        basin_id = (parameters[2].valueAsText or "").strip()
        snap_tol = float(parameters[3].value)

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        target_sr = arcpy.Describe(edges_fc).spatialReference
        where = f"BasinId = '{basin_id}'" if (basin_id and basin_id != "ALL") else None

        node_pts = {nid: arcpy.Point(xy[0], xy[1]) for nid, xy in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"], where) if xy and xy[0] is not None}
        xs = [p.X for p in node_pts.values()]; ys = [p.Y for p in node_pts.values()]
        nhd_lyr = "nhd_clip_tmp"
        if arcpy.Exists(nhd_lyr):
            arcpy.Delete_management(nhd_lyr)
        arcpy.MakeFeatureLayer_management(nhd_fc, nhd_lyr)
        if xs:
            ext_poly = arcpy.Polygon(arcpy.Array([
                arcpy.Point(min(xs)-5000, min(ys)-5000),
                arcpy.Point(max(xs)+5000, min(ys)-5000),
                arcpy.Point(max(xs)+5000, max(ys)+5000),
                arcpy.Point(min(xs)-5000, max(ys)+5000)
            ]), target_sr)
            arcpy.SelectLayerByLocation_management(nhd_lyr, "INTERSECT", ext_poly)

        # 1. Build compact whole-polyline NHD graph + 1km spatial bucket for O(1) snapping
        adj = {}
        river_verts = {}
        canal_verts = {}
        seen_river = set()
        seen_canal = set()
        polylines = []

        def vkey(pt):
            return (round(pt.X, 1), round(pt.Y, 1))

        def reg_vertex(k, is_canal=False):
            gx, gy = int(k[0] // 1000), int(k[1] // 1000)
            if not is_canal:
                if k not in seen_river:
                    seen_river.add(k)
                    river_verts.setdefault((gx, gy), []).append(k)
            else:
                if k not in seen_canal:
                    seen_canal.add(k)
                    canal_verts.setdefault((gx, gy), []).append(k)

        if "REACHNAME" not in {f.name.upper() for f in arcpy.ListFields(edges_fc)}:
            arcpy.AddField_management(edges_fc, "ReachName", "TEXT", field_length=120, field_alias="Reach Name (NHD)")
        node_names = {nid: (nm or nid) for nid, nm in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "NodeName"], where)}

        nhd_fnames = {fld.name.upper(): fld.name for fld in arcpy.ListFields(nhd_lyr)}
        ftype_fld = nhd_fnames.get("FTYPE") or nhd_fnames.get("FCODE")
        gnis_fld = nhd_fnames.get("GNIS_NAME")
        read_cols = ["SHAPE@"] + ([ftype_fld] if ftype_fld else []) + ([gnis_fld] if gnis_fld else [])

        def add_poly_edge(pts, seg_len=None, is_canal=False, gnis_name=""):
            k1, k2 = vkey(pts[0]), vkey(pts[-1])
            if k1 == k2:
                return
            reg_vertex(k1, is_canal)
            reg_vertex(k2, is_canal)
            if seg_len is None:
                seg_len = sum(math.hypot(pts[i+1].X - pts[i].X, pts[i+1].Y - pts[i].Y) for i in range(len(pts)-1))
            w_fwd = seg_len * (25.0 if is_canal else 1.0)
            adj.setdefault(k1, []).append((k2, w_fwd, seg_len, gnis_name, pts))
            adj.setdefault(k2, []).append((k1, w_fwd * 3.0, seg_len, gnis_name, list(reversed(pts))))

        skip_ftypes = ("428", "334", "566", "420", "pipeline", "connector", "coastline", "underground")
        with arcpy.da.SearchCursor(nhd_lyr, read_cols, spatial_reference=target_sr) as cur:
            for row in cur:
                geom = row[0]
                if geom is None:
                    continue
                c_idx = 1
                ft_val = str(row[c_idx]).lower().strip() if (ftype_fld and row[c_idx] is not None) else ""
                if ftype_fld: c_idx += 1
                if any(ft_val.startswith(s) or s in ft_val for s in skip_ftypes):
                    continue
                gnis_name = str(row[c_idx]).strip() if (gnis_fld and row[c_idx] is not None) else ""
                is_canal = ("canal" in ft_val or "ditch" in ft_val or ft_val.startswith("336"))
                for part in geom:
                    pts = [p for p in part if p is not None]
                    if len(pts) >= 2:
                        polylines.append((pts, is_canal, gnis_name))
                        add_poly_edge(pts, geom.length if geom.length > 0 else None, is_canal, gnis_name)

        grid_polys = {}
        for idx, (pts, is_canal, gnis_name) in enumerate(polylines):
            xs_p = [p.X for p in pts]; ys_p = [p.Y for p in pts]
            for gx in range(int((min(xs_p) - snap_tol) // 1000), int((max(xs_p) + snap_tol) // 1000) + 1):
                for gy in range(int((min(ys_p) - snap_tol) // 1000), int((max(ys_p) + snap_tol) // 1000) + 1):
                    grid_polys.setdefault((gx, gy), []).append(idx)

        split_done = set()
        for pt in node_pts.values():
            gx, gy = int(pt.X // 1000), int(pt.Y // 1000)
            for idx in grid_polys.get((gx, gy), []):
                if idx in split_done:
                    continue
                pts, is_canal, gnis_name = polylines[idx]
                best_i, best_d = -1, snap_tol
                for i in range(1, len(pts) - 1):
                    d = math.hypot(pts[i].X - pt.X, pts[i].Y - pt.Y)
                    if d < best_d:
                        best_d = d; best_i = i
                if best_i > 0:
                    split_done.add(idx)
                    add_poly_edge(pts[:best_i + 1], None, is_canal, gnis_name)
                    add_poly_edge(pts[best_i:], None, is_canal, gnis_name)

        arcpy.Delete_management(nhd_lyr); arcpy.AddMessage(f"Indexed {len(seen_river)} river/lake junctions and {len(seen_canal)} canal junctions ({len(split_done)} mid-segment splits).")

        def _search_grid(pt, vgrid):
            best_k, best_d = None, snap_tol
            gx0, gy0 = int(pt.X // 1000), int(pt.Y // 1000)
            rad = int(snap_tol // 1000) + 1
            for gx in range(gx0 - rad, gx0 + rad + 1):
                for gy in range(gy0 - rad, gy0 + rad + 1):
                    for vx, vy in vgrid.get((gx, gy), []):
                        d = math.hypot(vx - pt.X, vy - pt.Y)
                        if d <= best_d:
                            best_d = d
                            best_k = (vx, vy)
            return best_k

        def snap_to_nhd(pt, allow_canal=False):
            k = _search_grid(pt, river_verts)
            if k is None and allow_canal:
                k = _search_grid(pt, canal_verts)
            return k

        def shortest_nhd_pts(start_k, goal_k):
            if start_k == goal_k:
                return None, None
            pq = [(0.0, start_k)]
            dist = {start_k: 0.0}
            prev = {}
            while pq:
                d, u = heapq.heappop(pq)
                if u == goal_k:
                    segs = []
                    name_votes = {}
                    cur = goal_k
                    while cur in prev:
                        p_node, seg_len, g_name, seg_pts = prev[cur]
                        segs.append(seg_pts)
                        if g_name:
                            name_votes[g_name] = name_votes.get(g_name, 0.0) + seg_len
                        cur = p_node
                    segs.reverse()
                    merged = []
                    for s in segs:
                        if merged and vkey(merged[-1]) == vkey(s[0]):
                            merged.extend(s[1:])
                        else:
                            merged.extend(s)
                    best_name = max(name_votes.items(), key=lambda kv: kv[1])[0] if name_votes else None
                    return merged, best_name
                if d > dist.get(u, float("inf")):
                    continue
                for v, w, seg_len, g_name, seg_pts in adj.get(u, []):
                    nd = d + w
                    if nd < dist.get(v, float("inf")):
                        dist[v] = nd
                        prev[v] = (u, seg_len, g_name, seg_pts)
                        heapq.heappush(pq, (nd, v))
            return None, None

        node_subtypes = {nid: nsub for nid, nsub in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "NodeSubtype"], where)}
        traced, skipped, nhd_named = 0, 0, 0
        with arcpy.da.UpdateCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "ReachName", "SHAPE@"], where) as cur:
            for eid, f_id, t_id, rsub, cur_name, geom in cur:
                fallback_name = f"{node_names.get(f_id, f_id)} -> {node_names.get(t_id, t_id)}"[:120]
                if rsub == 4 or f_id not in node_pts or t_id not in node_pts:
                    skipped += 1
                    cur.updateRow([eid, f_id, t_id, rsub, (cur_name or fallback_name)[:120], geom])
                    continue
                p_start, p_end = node_pts[f_id], node_pts[t_id]
                k_start = snap_to_nhd(p_start, allow_canal=(rsub == 3 or node_subtypes.get(f_id) == 3))
                k_end = snap_to_nhd(p_end, allow_canal=(rsub == 3 or node_subtypes.get(t_id) == 3))
                if k_start and k_end:
                    path_pts, gnis_best = shortest_nhd_pts(k_start, k_end)
                    straight_d = math.hypot(p_end.X - p_start.X, p_end.Y - p_start.Y)
                    if path_pts and len(path_pts) >= 2:
                        full_pts = [p_start] + path_pts + [p_end]
                        new_poly = arcpy.Polyline(arcpy.Array(full_pts), target_sr)
                        if straight_d > 0 and new_poly.length > max(5000.0, straight_d * 4.0):
                            new_poly = arcpy.Polyline(arcpy.Array([p_start, p_end]), target_sr)
                        rname = (gnis_best or cur_name or fallback_name)[:120]
                        if gnis_best:
                            nhd_named += 1
                        cur.updateRow([eid, f_id, t_id, rsub, rname, new_poly])
                        traced += 1
                        continue
                skipped += 1
                cur.updateRow([eid, f_id, t_id, rsub, (cur_name or fallback_name)[:120], geom])

        arcpy.AddMessage(f"Traced {traced} AccountingReaches along NHDFlowline ({nhd_named} named from NHD GNIS_Name, {skipped} skipped/kept as direct connectors).")


class ValidateAccountingNetwork(object):
    def __init__(self):
        self.label = "4. Validate Edited Accounting Network Topology"
        self.description = "Checks AccountingNodes and AccountingReaches for unplaced (0,0) coordinates, broken From/To links, disconnected nodes, and routing loops, and selects flagged features on the map."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"
        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "payette_wd65"
        p_sel = arcpy.Parameter(displayName="Select Flagged Features on Active Map", name="select_flagged", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_sel.value = True
        return [p_gdb, p_basin, p_sel]

    def execute(self, parameters, messages):
        gdb_path = parameters[0].valueAsText
        basin_id = parameters[1].valueAsText
        select_flagged = bool(parameters[2].value) if parameters[2].value is not None else True
        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        where = f"BasinId = '{basin_id}'"

        nodes = {}
        bad_nodes = set()
        zero_coords = []
        dups = []
        with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "NodeName", "NodeSubtype", "ReachIndex", "SHAPE@XY"], where) as cur:
            for nid, nm, nsub, ridx, xy in cur:
                if not nid:
                    continue
                if nid in nodes:
                    dups.append(nid)
                    bad_nodes.add(nid)
                x, y = (xy[0] or 0.0, xy[1] or 0.0) if xy else (0.0, 0.0)
                nodes[nid] = (nm or nid, nsub, ridx, x, y)
                if abs(x) < 100.0 and abs(y) < 100.0:
                    zero_coords.append(f"{nid} ({nm})")
                    bad_nodes.add(nid)

        adj = {nid: [] for nid in nodes}
        in_deg = {nid: 0 for nid in nodes}
        out_deg = {nid: 0 for nid in nodes}
        bad_edges = set()
        broken_links = []
        with arcpy.da.SearchCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype"], where) as cur:
            for eid, f_id, t_id, rsub in cur:
                if f_id not in nodes or t_id not in nodes or f_id == t_id:
                    broken_links.append(f"{eid}: {f_id} -> {t_id}")
                    if eid: bad_edges.add(eid)
                    continue
                adj[f_id].append((t_id, eid))
                out_deg[f_id] += 1
                in_deg[t_id] += 1

        orphans = [f"{nid} ({nodes[nid][0]})" for nid in nodes if in_deg[nid] == 0 and out_deg[nid] == 0]
        bad_nodes.update(nid for nid in nodes if in_deg[nid] == 0 and out_deg[nid] == 0)

        state = {nid: 0 for nid in nodes}
        cycles = []
        def dfs(u):
            state[u] = 1
            for v, eid in adj[u]:
                if state[v] == 1:
                    cycles.append(f"{u} -> {v} (edge {eid})")
                    bad_edges.add(eid)
                elif state[v] == 0:
                    dfs(v)
            state[u] = 2
        for nid in nodes:
            if state[nid] == 0:
                dfs(nid)

        arcpy.AddMessage(f"=== Network Validation Summary ({basin_id}) ===")
        arcpy.AddMessage(f"Total Nodes: {len(nodes)} | Total Reaches: {sum(out_deg.values()) + len(broken_links)}")
        if dups: arcpy.AddWarning(f"Duplicate NodeIds ({len(dups)}): {', '.join(dups)}")
        if zero_coords: arcpy.AddWarning(f"Unplaced (0,0) Nodes ({len(zero_coords)}): {', '.join(zero_coords[:15])}{' ...' if len(zero_coords)>15 else ''}")
        if broken_links: arcpy.AddWarning(f"Broken/Self-Loop Reaches ({len(broken_links)}): {', '.join(broken_links[:15])}{' ...' if len(broken_links)>15 else ''}")
        if orphans: arcpy.AddWarning(f"Disconnected/Orphan Nodes ({len(orphans)}): {', '.join(orphans[:15])}{' ...' if len(orphans)>15 else ''}")
        if cycles: arcpy.AddWarning(f"Routing Loops Detected ({len(cycles)}): {', '.join(cycles[:10])}")
        if not (dups or zero_coords or broken_links or orphans or cycles):
            arcpy.AddMessage("PASSED: All nodes and reaches are valid, placed, and connected.")

        if select_flagged:
            try:
                m = arcpy.mp.ArcGISProject("CURRENT").activeMap
                if m:
                    n_norm = os.path.normcase(os.path.abspath(nodes_fc))
                    e_norm = os.path.normcase(os.path.abspath(edges_fc))
                    for lyr in m.listLayers():
                        if not lyr.supports("DATASOURCE"): continue
                        ds = os.path.normcase(os.path.abspath(lyr.dataSource))
                        if ds == n_norm and bad_nodes:
                            q = "BasinId = '" + basin_id + "' AND NodeId IN (" + ",".join(f"'{x}'" for x in bad_nodes) + ")"
                            arcpy.SelectLayerByAttribute_management(lyr, "NEW_SELECTION", q)
                        elif ds == e_norm and bad_edges:
                            q = "BasinId = '" + basin_id + "' AND EdgeId IN (" + ",".join(f"'{x}'" for x in bad_edges) + ")"
                            arcpy.SelectLayerByAttribute_management(lyr, "NEW_SELECTION", q)
            except Exception as ex:
                arcpy.AddWarning(f"Could not update map selection: {ex}")



class LocateDiversionsFromWrpod(object):
    def __init__(self):
        self.label = "5. Locate Diversion Nodes from IDWR WRPOD Shapefile"
        self.description = "Matches AccountingNodes diversions to IDWR wrpod.shp via unified_rights.json OfficialWaterRightNumbers (with reach-median outlier filtering), updates node SHAPE@XY locations on the map, and reconnects attached AccountingReaches."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"

        p_wrpod = arcpy.Parameter(displayName="IDWR WRPOD Shapefile (wrpod.shp)", name="wrpod_shp", datatype="DEFeatureClass", parameterType="Required", direction="Input")
        p_wrpod.value = r"D:\Data\wrpod\wrpod.shp"

        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "payette_wd65"

        p_max_km = arcpy.Parameter(displayName="Max Outlier Distance from Reach Median (km)", name="max_outlier_km", datatype="GPDouble", parameterType="Optional", direction="Input")
        p_max_km.value = 45.0

        return [p_gdb, p_wrpod, p_basin, p_max_km]

    def execute(self, parameters, messages):
        import json, math, statistics
        gdb_path = parameters[0].valueAsText
        wrpod_shp = parameters[1].valueAsText
        basin_id = parameters[2].valueAsText
        max_dist_m = float(parameters[3].value or 45.0) * 1000.0

        repo_root = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting"
        ur_path = os.path.join(repo_root, "basins", basin_id, "unified_rights.json")
        if not os.path.exists(ur_path):
            arcpy.AddError(f"Missing {ur_path}. Build/enrich unified_rights.json first.")
            return

        with open(ur_path, "r", encoding="utf-8") as fp:
            rights = json.load(fp)

        stn_to_wrs = {}
        needed_wrs = set()
        for r in rights:
            owner = str(r.get("OwnerName", ""))
            if owner.startswith("STN_") and owner[4:].isdigit():
                stn = int(owner[4:])
                raw_wrs = str(r.get("OfficialWaterRightNumbers") or "")
                toks = [t.strip().upper() for t in raw_wrs.split(";") if t.strip()]
                if toks:
                    stn_to_wrs.setdefault(stn, set()).update(toks)
                    needed_wrs.update(toks)

        arcpy.AddMessage(f"[{basin_id}] Loaded {len(needed_wrs)} official water right numbers across {len(stn_to_wrs)} diversion stations.")
        if not needed_wrs:
            arcpy.AddWarning("No OfficialWaterRightNumbers found in unified_rights.json.")
            return

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        target_sr = arcpy.Describe(nodes_fc).spatialReference

        wr_pts = {}
        with arcpy.da.SearchCursor(wrpod_shp, ["WaterRight", "SHAPE@XY"], spatial_reference=target_sr) as cur:
            for wr, xy in cur:
                if not wr or not xy or xy[0] is None:
                    continue
                key = str(wr).strip().upper()
                if key in needed_wrs and (abs(xy[0]) > 100.0 and abs(xy[1]) > 100.0):
                    wr_pts.setdefault(key, []).append((float(xy[0]), float(xy[1])))

        arcpy.AddMessage(f"Matched {len(wr_pts)} / {len(needed_wrs)} water rights in {wrpod_shp}.")

        where = f"BasinId = '{basin_id}'"
        div_rows = []
        with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "NodeSubtype", "ReachIndex", "StationOrGageId", "SHAPE@XY"], where) as cur:
            for nid, nsub, ridx, stn, xy in cur:
                if nsub == 3 and stn and int(stn) in stn_to_wrs:
                    cands = []
                    for tok in stn_to_wrs[int(stn)]:
                        cands.extend(wr_pts.get(tok, []))
                    if cands:
                        div_rows.append((nid, int(ridx or 1), int(stn), cands))

        # Compute reach median coordinates from primary candidate points
        reach_med = {}
        by_reach = {}
        for nid, ridx, stn, cands in div_rows:
            by_reach.setdefault(ridx, []).append(cands[0])
        for ridx, pts in by_reach.items():
            reach_med[ridx] = (statistics.median(p[0] for p in pts), statistics.median(p[1] for p in pts))

        chosen_xy = {}
        rejected_outliers = 0
        for nid, ridx, stn, cands in div_rows:
            if ridx in reach_med:
                mx, my = reach_med[ridx]
                best = min(cands, key=lambda p: math.hypot(p[0] - mx, p[1] - my))
                if math.hypot(best[0] - mx, best[1] - my) > max_dist_m:
                    rejected_outliers += 1
                    continue
            else:
                best = cands[0]
            chosen_xy[nid] = best

        updated_nodes = 0
        with arcpy.da.UpdateCursor(nodes_fc, ["NodeId", "SHAPE@XY"], where) as cur:
            for nid, xy in cur:
                if nid in chosen_xy:
                    cur.updateRow([nid, chosen_xy[nid]])
                    updated_nodes += 1

        # Reconnect endpoints of AccountingReaches attached to moved nodes
        all_coords = {nid: arcpy.Point(xy[0], xy[1]) for nid, xy in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"], where) if xy and xy[0] is not None}
        updated_edges = 0
        with arcpy.da.UpdateCursor(edges_fc, ["FromNodeId", "ToNodeId", "SHAPE@"], where) as cur:
            for f_id, t_id, geom in cur:
                if (f_id in chosen_xy or t_id in chosen_xy) and f_id in all_coords and t_id in all_coords:
                    cur.updateRow([f_id, t_id, arcpy.Polyline(arcpy.Array([all_coords[f_id], all_coords[t_id]]), target_sr)])
                    updated_edges += 1

        arcpy.AddMessage(f"Updated {updated_nodes} Diversion nodes to WRPOD coordinates ({rejected_outliers} >{max_dist_m/1000:.0f} km outliers skipped) and reconnected {updated_edges} AccountingReaches.")
        arcpy.AddMessage("Tip: Run Tool #3 (Snap & Trace Accounting Reaches Along NHD Flowlines) next to snap moved diversion reaches back onto NHD river curves.")



