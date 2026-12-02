import arcpy, csv, os, subprocess

class Toolbox(object):
    def __init__(self):
        self.label = "IDWR Water Accounting Suite"
        self.alias = "idwr_water_accounting"
        self.tools = [SyncAndRunWaterAccounting, ApplyBasinMapSymbology]

class SyncAndRunWaterAccounting(object):
    def __init__(self):
        self.label = "Sync Edited Network & Run IDWR Water Accounting"
        self.description = "Exports edited AccountingNodes and AccountingReaches from IdwrWaterAccounting.gdb, runs the standalone .NET 8 accounting engine, and loads daily results for ArcGIS Pro charting."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting.gdb"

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

        return [p_gdb, p_basin, p_data, p_solver]

    def execute(self, parameters, messages):
        gdb_path = parameters[0].valueAsText
        basin_id = parameters[1].valueAsText
        data_dir = parameters[2].valueAsText
        solver_mode = parameters[3].valueAsText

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
            w.writerow(["NodeId","NodeName","BasinId","NodeSubtype","SubtypeName","ReachIndex","StationOrGageId","CapacityAf","IsOutlet","LonX","LatY","UnmeasuredMode","IndexStationId","IndexMultiplier"])
            sub_map = {1:"HeadwaterInflow",2:"Reservoir",3:"Diversion",4:"ReturnFlowInflow",5:"Confluence",6:"StreamGage"}
            read_fields = ["NodeId","NodeName","BasinId","NodeSubtype","ReachIndex","StationOrGageId","CapacityAf","IsOutlet","SHAPE@XY"]
            if has_unmeas:
                read_fields += ["UnmeasuredMode","IndexStationId","IndexMultiplier"]
            with arcpy.da.SearchCursor(nodes_fc, read_fields, where) as cur:
                for row in cur:
                    x, y = (row[8][0] or 0.0, row[8][1] or 0.0) if row[8] else (0.0, 0.0)
                    um = (row[9] or "Measured") if has_unmeas else "Measured"
                    idx_s = (row[10] if row[10] is not None else "") if has_unmeas else ""
                    idx_m = f"{row[11]:.4f}" if (has_unmeas and row[11] is not None) else "1.0000"
                    w.writerow([row[0], row[1], row[2], row[3], sub_map.get(row[3], "Diversion"), row[4], row[5], f"{row[6]:.1f}", row[7], f"{x:.2f}", f"{y:.2f}", um, idx_s, idx_m])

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

        cmd = ["dotnet", "run", "--project", os.path.join(repo_root, "src", "Idwr.WaterAccounting.Cli"), "--", "--basin", basin_id, "--dir", data_dir, "--use-gis-network", "--export-timeseries", "--export-report"]
        if basin_id != "boise_wd63":
            cmd.append("--no-sliding-scale")
        if solver_mode == "Iterative":
            cmd.append("--iterative")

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
                arcpy.AddField_management(tbl_path, "ChartDate", "DATE")
                arcpy.CalculateField_management(tbl_path, "ChartDate", "!Date!", "PYTHON3")
                f_map = {f.name: f.type for f in arcpy.ListFields(tbl_path)}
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



class ApplyBasinMapSymbology(object):
    def __init__(self):
        self.label = "2. Symbolize Network & Repair Polylines on Active Map"
        self.description = "Repairs missing reach polylines and color-codes AccountingNodes and AccountingReaches on the active map."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting.gdb"
        return [p_gdb]

    def execute(self, parameters, messages):
        gdb_path = parameters[0].valueAsText
        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        sr = arcpy.Describe(nodes_fc).spatialReference
        coords = {nid: arcpy.Point(xy[0], xy[1]) for nid, xy in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"]) if xy and xy[0] is not None}
        repaired = 0
        with arcpy.da.UpdateCursor(edges_fc, ["FromNodeId", "ToNodeId", "SHAPE@"]) as cur:
            for f_id, t_id, geom in cur:
                if geom is None and f_id in coords and t_id in coords:
                    cur.updateRow([f_id, t_id, arcpy.Polyline(arcpy.Array([coords[f_id], coords[t_id]]), sr)])
                    repaired += 1
        arcpy.AddMessage(f"Repaired {repaired} AccountingReaches polyline geometries.")
        m = arcpy.mp.ArcGISProject("CURRENT").activeMap
        if m is None:
            arcpy.AddWarning("Open a Map tab first (Insert -> New Map), then re-run.")
            return
        for fc in (edges_fc, nodes_fc):
            if not any(l.supports("DATASOURCE") and l.dataSource == fc for l in m.listLayers()):
                m.addDataFromPath(fc)
        nc = {1: list((46, 204, 113, 100)), 2: list((52, 152, 219, 100)), 3: list((243, 156, 18, 100)), 4: list((26, 188, 156, 100)), 5: list((149, 165, 166, 100)), 6: list((155, 89, 182, 100))}
        rc = {1: list((41, 128, 185, 100)), 2: list((39, 174, 96, 100)), 3: list((230, 126, 34, 100)), 4: list((0, 188, 212, 100))}
        for lyr in m.listLayers():
            if not lyr.supports("DATASOURCE"):
                continue
            if lyr.dataSource == nodes_fc and hasattr(lyr.symbology, "updateRenderer"):
                sym = lyr.symbology
                sym.updateRenderer("UniqueValueRenderer")
                sym.renderer.fields = ["NodeSubtype"]
                for g in sym.renderer.groups:
                    for it in g.items:
                        k = int(it.values[0][0])
                        if k in nc:
                            it.symbol.color = {"RGB": nc[k]}
                            it.symbol.size = 11 if k == 2 else 8
                lyr.symbology = sym
                lyr.showLabels = True
            elif lyr.dataSource == edges_fc and hasattr(lyr.symbology, "updateRenderer"):
                sym = lyr.symbology
                sym.updateRenderer("UniqueValueRenderer")
                sym.renderer.fields = ["ReachSubtype"]
                for g in sym.renderer.groups:
                    for it in g.items:
                        k = int(it.values[0][0])
                        if k in rc:
                            it.symbol.color = {"RGB": rc[k]}
                            it.symbol.width = 2.5 if k == 1 else 1.5
                lyr.symbology = sym
        arcpy.AddMessage("Symbolized AccountingNodes and AccountingReaches on active map.")


