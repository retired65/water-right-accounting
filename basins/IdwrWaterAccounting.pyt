import arcpy
import csv, os, subprocess


GDB_TO_BASIN = {
    "payette.gdb": "payette_wd65",
    "boise.gdb": "boise_wd63",
    "biglost.gdb": "biglost_wd34",
    "bear.gdb": "bear_wd11",
    "uppersnake.gdb": "snake_wd01",
    "snake.gdb": "snake_wd01",
    "snakeriver.gdb": "snake_wd01",
}

BASIN_TO_DATA = {
    "payette_wd65": r"D:\Data\PayetteRiver",
    "boise_wd63": r"D:\Data\BoiseRiver",
    "biglost_wd34": r"D:\Data\BigLostRiver",
    "bear_wd11": r"D:\Data\BearRiver",
    "snake_wd01": r"D:\Data\SnakeRiver",
}

def _apply_active_context(params):
    gdb_path = None
    nhd_src = None
    try:
        aprx = arcpy.mp.ArcGISProject("CURRENT")
        m = aprx.activeMap
        if m:
            for lyr in m.listLayers():
                if not lyr.supports("DATASOURCE"):
                    continue
                ds = lyr.dataSource or ""
                dsl = ds.lower()
                if not gdb_path and ".gdb" in dsl and dsl.endswith(("accountingnodes", "accountingreaches")):
                    gdb_path = ds[:dsl.index(".gdb") + 4]
                if not nhd_src and (lyr.name.lower() == "nhdflowline" or dsl.endswith("nhdflowline")):
                    nhd_src = lyr.name
        if not gdb_path and aprx.defaultGeodatabase:
            gdb_path = aprx.defaultGeodatabase
        if gdb_path and arcpy.Exists(gdb_path) and aprx.defaultGeodatabase != gdb_path:
            aprx.defaultGeodatabase = gdb_path
    except Exception:
        pass

    basin_id = GDB_TO_BASIN.get(os.path.basename(gdb_path).lower()) if gdb_path else None
    if not nhd_src and gdb_path and arcpy.Exists(os.path.join(gdb_path, "NHDFlowline")):
        nhd_src = os.path.join(gdb_path, "NHDFlowline")

    for p in params:
        if p.name == "gdb_path" and gdb_path:
            p.value = gdb_path
        elif p.name == "basin_id" and basin_id:
            if not (p.filter.list and "ALL" in p.filter.list and p.value == "ALL"):
                p.value = basin_id
        elif p.name == "nhd_flowlines" and nhd_src:
            p.value = nhd_src
        elif p.name == "data_dir" and basin_id in BASIN_TO_DATA:
            p.value = BASIN_TO_DATA[basin_id]
    return params


class Toolbox(object):
    def __init__(self):
        self.label = "IDWR Water Accounting Suite"
        self.alias = "idwr_water_accounting"
        self.tools = [SyncAndRunWaterAccounting, ApplyBasinMapSymbology, TraceReachesAlongNhd, ValidateAccountingNetwork, LocateDiversionsFromWrpod, ConvertOffRiverDiversionsToStubs, TraceAndAddNewNhdReach, FilterChartToSelectedNode, PlotBasinMassBalance, SnapRiverNodesToNhd]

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
        p_fc = arcpy.Parameter(displayName="Flood-Release Cutoff Mode", name="flood_cutoff", datatype="GPString", parameterType="Required", direction="Input")
        p_fc.filter.type = "ValueList"
        p_fc.filter.list = ["Peak Storage Allocation Date", "Fixed Dates"]
        p_fc.value = "Peak Storage Allocation Date"

        p_fc_start = arcpy.Parameter(displayName="Flood Control Start Date (MM-DD)", name="flood_start_mmdd", datatype="GPString", parameterType="Optional", direction="Input")
        p_fc_start.value = "12-01"
        p_fc_start.enabled = False

        p_fc_end = arcpy.Parameter(displayName="Flood Control End Date (MM-DD)", name="flood_end_mmdd", datatype="GPString", parameterType="Optional", direction="Input")
        p_fc_end.value = "06-30"
        p_fc_end.enabled = False
        p_fc_thr = arcpy.Parameter(displayName="Flood Control Storage Threshold (%)", name="flood_threshold_pct", datatype="GPLong", parameterType="Optional", direction="Input")
        p_fc_thr.filter.type = "Range"
        p_fc_thr.filter.list = [0, 100]
        p_fc_thr.value = 65
        p_store_rpt = arcpy.Parameter(displayName="Write Legacy Storage Report (STORE.RPT)", name="write_store_rpt", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_store_rpt.value = False
        p_wra_rpt = arcpy.Parameter(displayName="Write Legacy Accounting Report (WRA.RPT)", name="write_wra_rpt", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_wra_rpt.value = False
        p_start_yr = arcpy.Parameter(displayName="Start Water Year (ALL or Specific Valid Year)", name="start_year", datatype="GPString", parameterType="Optional", direction="Input")
        p_start_yr.filter.type = "ValueList"
        p_start_yr.filter.list = ["ALL"]
        p_start_yr.value = "ALL"

        p_end_yr = arcpy.Parameter(displayName="End Water Year (Optional - Blank/ALL for Full Range)", name="end_year", datatype="GPString", parameterType="Optional", direction="Input")
        p_end_yr.filter.type = "ValueList"
        p_end_yr.filter.list = ["ALL"]
        p_end_yr.value = "ALL"

        p_live_only = arcpy.Parameter(displayName="Live Plot Only (Plot Selected Nodes On-the-Fly Without Saving .gdb Tables)", name="live_plot_only", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_live_only.value = True
        params = _apply_active_context([p_gdb, p_basin, p_data, p_live_only, p_model, p_solver, p_clim, p_cont, p_wrc, p_stc, p_fc, p_fc_start, p_fc_end, p_fc_thr, p_store_rpt, p_wra_rpt, p_start_yr, p_end_yr])
        self._refresh_year_list(params)
        return params

    def _scan_valid_years(self, ddir):
        import re as _re
        yrs = set()
        if ddir and os.path.isdir(ddir):
            for _fn in os.listdir(ddir):
                _full = os.path.join(ddir, _fn)
                _clean = _fn.split(";")[0]
                _low = _clean.lower()
                if os.path.isdir(_full) and _re.fullmatch(r"(?:19|20)\d{2}", _fn):
                    try:
                        if any(f.lower().split(";")[0].endswith((".rts", ".hst", ".accdb")) for f in os.listdir(_full)):
                            yrs.add(_fn)
                    except Exception:
                        pass
                elif _low.endswith((".rts", ".hst")) and not any(x in _low for x in (".orig", ".$$", "_2.")):
                    m4 = _re.findall(r"(?:19|20)\d{2}", _clean)
                    if m4:
                        yrs.update(m4)
                    else:
                        m2 = _re.search(r"[a-z]+(\d{2})\.(?:rts|hst)$", _low)
                        if m2:
                            yy = int(m2.group(1))
                            yrs.add(str(1900 + yy if yy >= 70 else 2000 + yy))
        return sorted(yrs)

    def _refresh_year_list(self, parameters):
        ddir = parameters[2].valueAsText
        valid_list = ["ALL"] + self._scan_valid_years(ddir)
        for idx in (16, 17):
            if len(parameters) > idx and parameters[idx].filter.list != valid_list:
                parameters[idx].filter.list = valid_list
                if not parameters[idx].valueAsText or parameters[idx].valueAsText not in valid_list:
                    parameters[idx].value = "ALL"

    def updateParameters(self, parameters):
        _basin_dirs = {
            "boise_wd63": r"D:\Data\BoiseRiver",
            "payette_wd65": r"D:\Data\PayetteRiver",
            "snake_wd01": r"D:\Data\SnakeRiver",
            "bear_wd11": r"D:\Data\BearRiver",
            "biglost_wd34": r"D:\Data\BigLostRiver",
        }
        if len(parameters) > 2 and parameters[1].altered and not parameters[2].altered:
            b_sel = (parameters[1].valueAsText or "").strip().lower()
            if b_sel in _basin_dirs and os.path.isdir(_basin_dirs[b_sel]):
                parameters[2].value = _basin_dirs[b_sel]
        if len(parameters) > 11:
            is_fixed = (parameters[10].valueAsText == "Fixed Dates")
            parameters[11].enabled = is_fixed
            parameters[12].enabled = is_fixed
        if len(parameters) > 17:
            self._refresh_year_list(parameters)
            s_val = (parameters[16].valueAsText or "ALL").strip()
            e_val = (parameters[17].valueAsText or "ALL").strip()
            if s_val.isdigit() and e_val.isdigit() and int(e_val) < int(s_val):
                parameters[17].value = s_val

    def execute(self, parameters, messages):
        gdb_path = parameters[0].valueAsText
        basin_id = parameters[1].valueAsText
        data_dir = parameters[2].valueAsText
        accounting_model = parameters[4].valueAsText if len(parameters) > 3 else "GIS Network Routing (Edited Geodatabase)"
        solver_mode = parameters[5].valueAsText if len(parameters) > 4 else "DirectPass"
        climate_csv = parameters[6].valueAsText if len(parameters) > 5 else None
        continuous_mode = bool(parameters[7].value) if len(parameters) > 6 else False
        wr_changes_json = parameters[8].valueAsText if len(parameters) > 7 else None
        st_changes_json = parameters[9].valueAsText if len(parameters) > 8 else None
        flood_cutoff = parameters[10].valueAsText if len(parameters) > 9 else "Peak Storage Allocation Date"
        fc_start = (parameters[11].valueAsText or "12-01").strip() if len(parameters) > 10 else "12-01"
        fc_end = (parameters[12].valueAsText or "06-30").strip() if len(parameters) > 11 else "06-30"
        fc_thr = float(parameters[13].value) if (len(parameters) > 12 and parameters[13].value is not None) else 65.0
        write_store_rpt = bool(parameters[14].value) if len(parameters) > 13 else False
        write_wra_rpt = bool(parameters[15].value) if len(parameters) > 14 else False
        raw_s_yr = (parameters[16].valueAsText or "ALL").strip() if len(parameters) > 15 else "ALL"
        raw_e_yr = (parameters[17].valueAsText or "ALL").strip() if len(parameters) > 16 else "ALL"
        start_year = int(raw_s_yr) if raw_s_yr.isdigit() else None
        end_year = int(raw_e_yr) if raw_e_yr.isdigit() else None
        if start_year is not None and end_year is not None and end_year < start_year:
            arcpy.AddError(f"End Water Year ({end_year}) cannot be earlier than Start Water Year ({start_year}).")
            return
        if data_dir and os.path.isdir(data_dir):
            avail_yrs = self._scan_valid_years(data_dir)
            for _chk_yr in (start_year, end_year):
                if _chk_yr is not None and avail_yrs and str(_chk_yr) not in avail_yrs:
                    arcpy.AddError(f"Year {_chk_yr} has no .RTS/.HST data in {data_dir}. Valid years: {', '.join(avail_yrs)}")
                    return

        repo_root = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting"
        gis_dir = os.path.join(repo_root, "basins", "gis_export")
        os.makedirs(gis_dir, exist_ok=True)

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"

        node_fields_avail = {f.name for f in arcpy.ListFields(nodes_fc)}
        has_unmeas = {"UnmeasuredMode", "IndexStationId", "IndexMultiplier"}.issubset(node_fields_avail)

        node_csv = os.path.join(gis_dir, f"{basin_id}_nodes.csv")
        with open(node_csv, "w", newline="", encoding="utf-8") as fp:
            w = csv.writer(fp)
            w.writerow(["NodeId","NodeName","BasinId","NodeSubtype","SubtypeName","ReachIndex","StationOrGageId","CapacityAf","IsOutlet","LonX","LatY","UnmeasuredMode","IndexStationId","IndexMultiplier","SourceStationId","ReturnFraction","ReturnLagDays"])
            sub_map = {1:"HeadwaterInflow",2:"Reservoir",3:"Diversion",4:"ExchangeWell",5:"Confluence",6:"StreamGage"}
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
                    w.writerow([row[0], row[1], row[2], row[3], sub_map.get(row[3], "Diversion"), row[4], row[5], f"{(row[6] or 0.0):.1f}", (row[7] or 0), (f"{x:.2f}" if x is not None else ""), (f"{y:.2f}" if y is not None else ""), um, idx_s, idx_m, src_s, n_rf, n_lag])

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

        cmd = ["dotnet", "run", "--no-build", "-c", "Release", "--project", os.path.join(repo_root, "src", "Idwr.WaterAccounting.Cli"), "--", "--basin", basin_id, "--dir", data_dir, "--export-timeseries", "--export-report"]
        if accounting_model == "GIS Network Routing (Edited Geodatabase)":
            cmd.append("--use-gis-network")
        elif accounting_model == "Legacy STORPT Reconciliation (Chapter 9)":
            cmd.append("--storage-report-mode")
        if solver_mode == "Iterative":
            cmd.append("--iterative")
        if start_year is not None and end_year is not None:
            cmd.extend(["--start-year", str(start_year), "--end-year", str(end_year)])
        elif start_year is not None:
            cmd.extend(["--start-year", str(start_year)])
        elif end_year is not None:
            cmd.extend(["--end-year", str(end_year)])
        elif avail_yrs:
            cmd.extend(["--start-year", str(avail_yrs[0]), "--end-year", str(avail_yrs[-1])])
        if continuous_mode:
            cmd.append("--continuous")
        if climate_csv:
            cmd.extend(["--climate-csv", climate_csv])
        if wr_changes_json: cmd.extend(["--water-right-changes", wr_changes_json])
        if st_changes_json: cmd.extend(["--storage-changes", st_changes_json])
        cmd.extend(["--flood-cutoff", f"{fc_start}:{fc_end}" if flood_cutoff == "Fixed Dates" else "peak", "--flood-threshold", str(fc_thr)])
        if write_store_rpt:
            cmd.extend(["--write-store-rpt", os.path.join(repo_root, "basins", "reports", f"{basin_id}_STORE.RPT")])
        if write_wra_rpt:
            cmd.extend(["--write-wra-rpt", os.path.join(repo_root, "basins", "reports", f"{basin_id}_WRA.RPT"), "--wra-interval", "7"])

        live_plot_only = bool(parameters[3].value) if parameters[3].value is not None else True
        # Launch live-updating chart window if an AccountingNodes feature is selected
        watch_flag = None
        watch_tokens = []
        try:
            _m = arcpy.mp.ArcGISProject("CURRENT").activeMap
            if _m:
                _cands = [l for l in _m.listLayers() if l.isFeatureLayer and l.supports("DATASOURCE") and l.getSelectionSet()]
                _nodes_cfg, _seen_ids = [], set()
                _cands.sort(key=lambda l: 0 if "node" in l.name.lower() or "node" in l.dataSource.lower() else 1)
                for _lyr in _cands:
                    _oids = _lyr.getSelectionSet()
                    _fn = {f.name.lower(): f.name for f in arcpy.ListFields(_lyr.dataSource)}
                    _oid_fld = arcpy.Describe(_lyr).OIDFieldName
                    _sql = f"{_oid_fld} IN ({','.join(str(o) for o in _oids)})"
                    if "nodeid" in _fn:
                        _stn_f = _fn.get("stationorgageid")
                        _cols = [_fn["nodeid"], _fn.get("nodename", _fn["nodeid"]), _fn.get("nodesubtype", _fn["nodeid"])] + ([_stn_f] if _stn_f else [])
                        for _r in arcpy.da.SearchCursor(_lyr.dataSource, _cols, _sql):
                            if not _r[0] or str(_r[0]) in _seen_ids: continue
                            _nid = str(_r[0]); _seen_ids.add(_nid); _sv = str(_r[3]).strip() if (_stn_f and _r[3]) else ""
                            _nodes_cfg.append({"id": _nid, "title": f"{_r[1] or _nid} ({_nid})", "subtype": int(_r[2] or 3), "stn": _sv})
                            watch_tokens.extend([_nid] + (["GAGE_13077000", "13077000"] if _nid == "WRA_10990" else []) + ([_sv, f"GAGE_{_sv}", f"DIV_{_sv}"] if _sv else []))
                    elif "edgeid" in _fn:
                        for _r in arcpy.da.SearchCursor(_lyr.dataSource, [_fn["edgeid"], _fn.get("reachname", _fn["edgeid"])], _sql):
                            if not _r[0] or str(_r[0]) in _seen_ids: continue
                            _eid = str(_r[0]); _seen_ids.add(_eid)
                            _nodes_cfg.append({"id": _eid, "title": f"Reach: {_r[1] or _eid} ({_eid})", "subtype": 100})
                            watch_tokens.append(_eid)
                if _nodes_cfg:
                    import json, sys
                    _stn_csv = os.path.join(gis_dir, f"{basin_id}_station_timeseries.csv")
                    _stor_csv = os.path.join(gis_dir, f"{basin_id}_storage_timeseries.csv")
                    _edge_csv = os.path.join(gis_dir, f"{basin_id}_edge_timeseries.csv")
                    _nodes_json = os.path.join(gis_dir, f".watch_nodes_{basin_id}.json")
                    watch_flag = os.path.join(gis_dir, f".watch_done_{basin_id}.flag")
                    for _fp in (_stn_csv, _stor_csv, _edge_csv, watch_flag):
                        if os.path.exists(_fp):
                            try: os.remove(_fp)
                            except Exception: pass
                    with open(_nodes_json, "w", encoding="utf-8") as _jf: json.dump(_nodes_cfg, _jf)
                    _watcher_py = os.path.join(os.path.dirname(os.path.abspath(__file__)), "live_node_chart.py")
                    if os.path.exists(_watcher_py):
                        _py_exe = os.path.join(sys.exec_prefix, "pythonw.exe")
                        if not os.path.exists(_py_exe): _py_exe = os.path.join(sys.exec_prefix, "python.exe")
                        _flags = getattr(subprocess, "DETACHED_PROCESS", 0x00000008) | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0x00000200)
                        # the run's full date range, so the chart draws its whole date axis at the start
                        _rng = []
                        try:
                            _sy = int(cmd[cmd.index("--start-year") + 1]) if "--start-year" in cmd else None
                            _ey = int(cmd[cmd.index("--end-year") + 1]) if "--end-year" in cmd else _sy
                            if _sy:
                                _bj = os.path.join(repo_root, "basins", basin_id, "basin.json")
                                _m0 = 10
                                if os.path.exists(_bj):
                                    with open(_bj, encoding="utf-8-sig") as _bf: _m0 = int(json.load(_bf).get("AccountingYearStartMonth") or 10)
                                _rng = ["--start-date", f"{_sy - 1}-{_m0:02d}-01", "--end-date", f"{_ey}-{(_m0 - 1) or 12:02d}-28", "--pad-days", "15"]
                        except Exception:
                            _rng = []
                        subprocess.Popen([_py_exe, _watcher_py, "--csv", _stn_csv, "--stor-csv", _stor_csv, "--edge-csv", _edge_csv, "--nodes-json", _nodes_json, "--done-flag", watch_flag] + _rng, creationflags=_flags, close_fds=True)
                        arcpy.AddMessage(f"Opened live chart window for {len(_nodes_cfg)} selected feature(s): {', '.join(c['title'] for c in _nodes_cfg)}")
        except Exception as _wex:
            arcpy.AddWarning(f"Live chart note: {_wex}")

        import time as _time
        if live_plot_only:
            cmd.append("--watch-only")
            if watch_tokens:
                cmd.extend(["--watch-nodes", ",".join(dict.fromkeys(watch_tokens))])
        # CLI output goes to a log file, not a pipe: a long run (ALL years) fills an unread pipe and the CLI blocks writing to it,
        # so no day is ever solved and the live chart stays empty
        _log_path = os.path.join(gis_dir, f"{basin_id}_run.log")
        _log_fh = open(_log_path, "w", encoding="utf-8", errors="replace")
        _p = subprocess.Popen(cmd, cwd=repo_root, stdout=_log_fh, stderr=subprocess.STDOUT, text=True)
        while _p.poll() is None:
            if getattr(arcpy.env, "isCancelled", False):
                _p.kill()
                _log_fh.close()
                if watch_flag:
                    try:
                        with open(watch_flag, "w") as _wf: _wf.write("cancelled")
                    except Exception: pass
                arcpy.AddWarning("Cancelled IDWR Water Accounting run immediately.")
                return
            _time.sleep(0.15)
        _p.wait()
        _log_fh.close()
        with open(_log_path, encoding="utf-8", errors="replace") as _lf:
            _out = _lf.read()
        _err = chr(10).join(_out.splitlines()[-40:])
        if watch_flag:
            try:
                with open(watch_flag, "w") as _wf:
                    _wf.write("done")
            except Exception:
                pass
        for line in (_out or "").splitlines():
            arcpy.AddMessage(line)
        if _p.returncode != 0:
            arcpy.AddError(_err or f"CLI exited with code {_p.returncode}")
            return

        if live_plot_only:
            arcpy.AddMessage("Live Plot Only mode: skipped saving .gdb tables (selected nodes plotted on-the-fly).")
            return
        for suffix, prefix in [("storage_timeseries.csv", "StorageDaily"), ("station_timeseries.csv", "StationDaily"), ("edge_timeseries.csv", "EdgeDaily"), ("reservoir_timeseries.csv", "ReservoirDaily")]:
            csv_path = os.path.join(gis_dir, f"{basin_id}_{suffix}")
            tbl_name = f"{prefix}_{basin_id}"
            tbl_path = os.path.join(gdb_path, tbl_name)
            if os.path.exists(csv_path):
                import datetime as _dt
                if not arcpy.Exists(tbl_path):
                    arcpy.TableToTable_conversion(csv_path, gdb_path, tbl_name)
                    f_map = {f.name: f.type for f in arcpy.ListFields(tbl_path)}
                    f_lower = {k.lower(): k for k in f_map}
                    date_src = next((f_lower[c] for c in ("simdate", "date", "date_", "obsdate", "recorddate", "datestr") if c in f_lower), None)
                    if date_src and "chartdate" not in f_lower:
                        arcpy.AddField_management(tbl_path, "ChartDate", "DATE")
                        with arcpy.da.UpdateCursor(tbl_path, [date_src, "ChartDate"]) as _uc:
                            for _s, _ in _uc:
                                if _s:
                                    _uc.updateRow([_s, _dt.date.fromisoformat(str(_s)[:10])])
                    for cname, ftype in list(f_map.items()):
                        if ftype == "String" and cname.lower().endswith(("af", "cfs")):
                            tcol = cname + "_num"
                            arcpy.AddField_management(tbl_path, tcol, "DOUBLE")
                            arcpy.CalculateField_management(tbl_path, tcol, f"float(!{cname}!) if !{cname}! not in (None, '') else 0.0", "PYTHON3")
                            arcpy.DeleteField_management(tbl_path, cname)
                            arcpy.AlterField_management(tbl_path, tcol, cname, cname)
                else:
                    arcpy.management.TruncateTable(tbl_path)
                    f_info = {f.name: f.type for f in arcpy.ListFields(tbl_path) if f.type not in ("OID", "Geometry")}
                    if "ChartDate" not in f_info:
                        arcpy.AddField_management(tbl_path, "ChartDate", "DATE")
                        f_info["ChartDate"] = "Date"
                    with open(csv_path, "r", encoding="utf-8-sig") as _cf:
                        _rdr = csv.DictReader(_cf)
                        _csv_cols = _rdr.fieldnames or []
                        _ins_cols = [c for c in _csv_cols if c in f_info]
                        _has_chart = "ChartDate" in f_info
                        _date_col = next((c for c in _csv_cols if c.lower() in ("simdate", "date", "date_", "obsdate", "recorddate", "datestr")), None)
                        if _has_chart and _date_col:
                            _ins_cols.append("ChartDate")
                        with arcpy.da.InsertCursor(tbl_path, _ins_cols) as _ic:
                            for _idx, _r in enumerate(_rdr):
                                if (_idx & 2047) == 0 and getattr(arcpy.env, "isCancelled", False):
                                    arcpy.AddWarning("Cancelled .gdb table update.")
                                    return
                                _vals = []
                                for _c in _ins_cols:
                                    if _c == "ChartDate" or f_info[_c] in ("Date", "DateOnly"):
                                        _raw_d = _r.get(_date_col, "")
                                        _vals.append(_dt.date.fromisoformat(str(_raw_d)[:10]) if _raw_d else None)
                                    elif f_info[_c] in ("Double", "Single"):
                                        _v = _r.get(_c, "")
                                        _vals.append(float(_v) if _v not in (None, "") else 0.0)
                                    elif f_info[_c] in ("Integer", "SmallInteger"):
                                        _v = _r.get(_c, "")
                                        _vals.append(int(float(_v)) if _v not in (None, "") else 0)
                                    else:
                                        _vals.append(_r.get(_c, ""))
                                _ic.insertRow(_vals)
                arcpy.AddMessage(f"Updated .gdb table in-place (preserving schema & symbols): {tbl_path}")

        stn_tbl = os.path.join(gdb_path, f"StationDaily_{basin_id}")
        rel_path = os.path.join(gdb_path, f"NodesToStationDaily_{basin_id}")
        if arcpy.Exists(stn_tbl) and not arcpy.Exists(rel_path):
            arcpy.CreateRelationshipClass_management(nodes_fc, stn_tbl, rel_path, "SIMPLE", f"Daily Diversions & Flow ({basin_id})", "Accounting Node", "NONE", "ONE_TO_MANY", "NONE", "NodeId", "NodeId")
            arcpy.AddMessage(f"Linked Relationship Class: {rel_path}")

        edge_tbl = os.path.join(gdb_path, f"EdgeDaily_{basin_id}")
        edge_rel = os.path.join(gdb_path, f"ReachesToEdgeDaily_{basin_id}")
        if arcpy.Exists(edge_tbl) and not arcpy.Exists(edge_rel):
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

    if basin_filter and basin_filter.upper() != "ALL":
        existing_tbls = {t.name: t for t in m.listTables()}
        for prefix in ("StorageDaily", "StationDaily", "EdgeDaily", "ReservoirDaily"):
            tname = f"{prefix}_{basin_filter}"
            tpath = os.path.join(gdb_path, tname)
            if arcpy.Exists(tpath):
                if tname in existing_tbls:
                    try:
                        m.removeTable(existing_tbls[tname])
                    except Exception:
                        pass
                try:
                    m.addTable(arcpy.mp.Table(tpath))
                    arcpy.AddMessage(f"Added Standalone Table to Map Contents: {tname}")
                except Exception as ex:
                    arcpy.AddWarning(f"Could not add table {tname} to map: {ex}")

    arcpy.AddMessage("Synced Standalone Tables in Contents without touching map layers.")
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
        return _apply_active_context([p_gdb, p_basin, p_lyrx])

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

        return _apply_active_context([p_gdb, p_nhd, p_basin, p_tol])

    def execute(self, parameters, messages):
        import heapq, math
        gdb_path = parameters[0].valueAsText
        nhd_fc = parameters[1].valueAsText
        basin_id = (parameters[2].valueAsText or "").strip()
        snap_tol = float(parameters[3].value)

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        target_sr = arcpy.Describe(edges_fc).spatialReference
        where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)" if (basin_id and basin_id != "ALL") else None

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
        ftype_fld, fcode_fld, gnis_fld = nhd_fnames.get("FTYPE"), nhd_fnames.get("FCODE"), nhd_fnames.get("GNIS_NAME")
        read_cols = ["SHAPE@"] + [c for c in (ftype_fld, fcode_fld, gnis_fld) if c]

        def add_poly_edge(pts, is_canal=False, gnis_name="", cost_mult=1.0):
            k1, k2 = vkey(pts[0]), vkey(pts[-1])
            if k1 == k2: return
            reg_vertex(k1, is_canal); reg_vertex(k2, is_canal)
            seg_len = sum(math.hypot(pts[i+1].X - pts[i].X, pts[i+1].Y - pts[i].Y) for i in range(len(pts)-1))
            if seg_len <= 0: return
            w_fwd = seg_len * cost_mult
            adj.setdefault(k1, []).append((k2, w_fwd, seg_len, gnis_name, pts, is_canal))
            adj.setdefault(k2, []).append((k1, w_fwd * 3.0, seg_len, gnis_name, list(reversed(pts)), is_canal))

        skip_ft = ("428", "334", "566", "420", "pipeline", "connector", "coastline", "underground")
        with arcpy.da.SearchCursor(nhd_lyr, read_cols, spatial_reference=target_sr) as cur:
            for row in cur:
                if not row[0]: continue
                ci = 1
                ft = str(row[ci]).lower().strip() if ftype_fld and row[ci] is not None else ""
                if ftype_fld: ci += 1
                fc = str(row[ci]).lower().strip() if fcode_fld and row[ci] is not None else ""
                if fcode_fld: ci += 1
                if any(ft.startswith(s) or s in ft for s in skip_ft): continue
                gn = str(row[ci]).strip() if gnis_fld and row[ci] is not None else ""
                gl = gn.lower()
                is_c = ("canal" in ft or "ditch" in ft or ft.startswith("336") or any(w in gl for w in ("canal","ditch","slough","drain","wasteway","lateral")))
                mult = 30.0 if (is_c or fc.startswith("46006")) else (1.0 if ("river" in gl or "creek" in gl) else 2.5)
                for part in row[0]:
                    pts = [pt for pt in part if pt is not None]
                    if len(pts) >= 2:
                        polylines.append((pts, is_c, gn, mult))
                        add_poly_edge(pts, is_c, gn, mult)

        grid_polys, poly_splits = {}, {}
        for idx, (pts, is_c, gn, mult) in enumerate(polylines):
            xs_p, ys_p = [pt.X for pt in pts], [pt.Y for pt in pts]
            for gx in range(int((min(xs_p)-snap_tol)//1000), int((max(xs_p)+snap_tol)//1000)+1):
                for gy in range(int((min(ys_p)-snap_tol)//1000), int((max(ys_p)+snap_tol)//1000)+1):
                    grid_polys.setdefault((gx, gy), []).append(idx)

        for pt in node_pts.values():
            for idx in grid_polys.get((int(pt.X//1000), int(pt.Y//1000)), []):
                pts = polylines[idx][0]
                bi, bd = -1, snap_tol
                for i in range(1, len(pts)-1):
                    d = math.hypot(pts[i].X - pt.X, pts[i].Y - pt.Y)
                    if d < bd: bd, bi = d, i
                if bi > 0: poly_splits.setdefault(idx, set()).add(bi)

        sc = 0
        for idx, idxs in poly_splits.items():
            pts, is_c, gn, mult = polylines[idx]
            cuts = [0] + sorted(idxs) + [len(pts)-1]
            for a, b in zip(cuts[:-1], cuts[1:]):
                if b > a: add_poly_edge(pts[a:b+1], is_c, gn, mult); sc += 1
        arcpy.Delete_management(nhd_lyr); arcpy.AddMessage(f"Indexed {len(seen_river)} river junctions, {len(seen_canal)} canal junctions ({sc} sub-segments).")

        def _search_grid(pt, vgrid):
            bk, bd, gx0, gy0, rad = None, snap_tol, int(pt.X//1000), int(pt.Y//1000), int(snap_tol//1000)+1
            for gx in range(gx0-rad, gx0+rad+1):
                for gy in range(gy0-rad, gy0+rad+1):
                    for vx, vy in vgrid.get((gx, gy), []):
                        d = math.hypot(vx-pt.X, vy-pt.Y)
                        if d <= bd: bd, bk = d, (vx, vy)
            return bk

        def snap_to_nhd(pt, allow_canal=False):
            return _search_grid(pt, river_verts) or (_search_grid(pt, canal_verts) if allow_canal else None)

        def shortest_nhd_pts(start_k, goal_k, forbid_canal=False):
            if start_k == goal_k: return None, None
            pq, dist, prev = [(0.0, start_k)], {start_k: 0.0}, {}
            while pq:
                d, u = heapq.heappop(pq)
                if u == goal_k:
                    segs, nv, cur = [], {}, goal_k
                    while cur in prev:
                        pn, sl, gn, sp = prev[cur]; segs.append(sp)
                        if gn: nv[gn] = nv.get(gn, 0.0) + sl
                        cur = pn
                    segs.reverse(); merged = []
                    for s in segs: merged.extend(s[1:] if merged and vkey(merged[-1]) == vkey(s[0]) else s)
                    return merged, (max(nv.items(), key=lambda kv: kv[1])[0] if nv else None)
                if d > dist.get(u, float("inf")): continue
                for v, w, sl, gn, sp, ec in adj.get(u, []):
                    if forbid_canal and ec: continue
                    if d + w < dist.get(v, float("inf")):
                        dist[v] = d + w; prev[v] = (u, sl, gn, sp); heapq.heappush(pq, (d + w, v))
            return None, None

        # Respect active selection on AccountingReaches in the open map if any reaches are selected
        selected_eids = None
        try:
            aprx = arcpy.mp.ArcGISProject("CURRENT")
            if aprx.activeMap:
                for lyr in aprx.activeMap.listLayers():
                    if lyr.isFeatureLayer and lyr.dataSource and lyr.dataSource.lower().endswith("accountingreaches"):
                        sel = lyr.getSelectionSet()
                        if sel:
                            oid_fld = arcpy.Describe(lyr).OIDFieldName
                            oid_list = ",".join(str(o) for o in sel)
                            selected_eids = {r[0] for r in arcpy.da.SearchCursor(edges_fc, ["EdgeId"], f"{oid_fld} IN ({oid_list})")}
                            arcpy.AddMessage(f"Selection active: tracing ONLY {len(selected_eids)} selected reaches (preserving all other manual edits).")
                        break
        except Exception:
            selected_eids = None

        traced, skipped, nhd_named = 0, 0, 0
        with arcpy.da.UpdateCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "ReachName", "SHAPE@"], where) as cur:
            for eid, f_id, t_id, rsub, cur_name, geom in cur:
                fb = f"{node_names.get(f_id, f_id)} -> {node_names.get(t_id, t_id)}"[:120]
                if selected_eids is not None and eid not in selected_eids:
                    skipped += 1; continue
                # Never overwrite ReturnFlow (4) or Canal/Lateral stubs (3) unless explicitly selected
                if rsub == 4 or (selected_eids is None and rsub == 3) or f_id not in node_pts or t_id not in node_pts:
                    skipped += 1; cur.updateRow([eid, f_id, t_id, rsub, (cur_name or fb)[:120], geom]); continue
                p_start, p_end = node_pts[f_id], node_pts[t_id]
                # Only allow snapping to CanalDitch when ReachSubtype == 3 (explicit Canal reach), never on Mainstem (1) or Tributary (2)
                allow_canal = (rsub == 3)
                ks, ke = snap_to_nhd(p_start, allow_canal), snap_to_nhd(p_end, allow_canal)
                if ks and ke:
                    path_pts, gnis_best = shortest_nhd_pts(ks, ke, forbid_canal=(rsub in (1, 2)))
                    straight_d = math.hypot(p_end.X - p_start.X, p_end.Y - p_start.Y)
                    if path_pts and len(path_pts) >= 2:
                        full_pts = [p_start] + path_pts + [p_end]
                        new_poly = arcpy.Polyline(arcpy.Array(full_pts), target_sr)
                        if straight_d > 0 and new_poly.length > max(5000.0, straight_d * 4.0):
                            new_poly = arcpy.Polyline(arcpy.Array([p_start, p_end]), target_sr)
                        rname = (gnis_best or cur_name or fb)[:120]
                        if gnis_best:
                            nhd_named += 1
                        cur.updateRow([eid, f_id, t_id, rsub, rname, new_poly])
                        traced += 1
                        continue
                skipped += 1
                cur.updateRow([eid, f_id, t_id, rsub, (cur_name or fb)[:120], geom])

        arcpy.AddMessage(f"Traced {traced} AccountingReaches along NHDFlowline ({nhd_named} named from NHD GNIS_Name, {skipped} skipped/kept as direct connectors).")


class ValidateAccountingNetwork(object):
    def __init__(self):
        self.label = "4. Validate Edited Accounting Network Topology"
        self.description = ("Checks AccountingNodes and AccountingReaches for unplaced (0,0) coordinates, broken From/To links, disconnected nodes and routing "
                            "loops, and (model checks) for what the accounting engine needs: a single outlet, river nodes that drain to it, node types that "
                            "agree with the history data (gage vs diversion vs reservoir), one node per station, diversion stubs typed as branch channels, "
                            "and measured gages and diversions in the year's history that are not on the graph. Selects flagged features on the map.")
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
        p_model = arcpy.Parameter(displayName="Run Model Checks (Outlet, Drainage, Node Types vs History Data)", name="model_checks", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_model.value = True
        p_data = arcpy.Parameter(displayName="Legacy Basin Data Folder (for history-data checks)", name="data_dir", datatype="DEFolder", parameterType="Optional", direction="Input")
        p_year = arcpy.Parameter(displayName="Water Year for History-Data Checks (Blank = Latest Year With a History File)", name="water_year", datatype="GPLong", parameterType="Optional", direction="Input")
        return _apply_active_context([p_gdb, p_basin, p_sel, p_model, p_data, p_year])

    def updateParameters(self, parameters):
        parameters[4].enabled = parameters[5].enabled = bool(parameters[3].value)

    @staticmethod
    def _history_stations(data_dir, water_year):
        """(year, history file, {station: set of record types}) from the year's largest .HST in data_dir/<year> (F flow, D/P diversion,
        E exchange well, R reservoir). The latest year with a history file when water_year is None."""
        import re as _re
        if not data_dir or not os.path.isdir(data_dir):
            return None, None, {}
        years = sorted((int(d) for d in os.listdir(data_dir) if _re.fullmatch(r"(?:19|20)\d{2}", d) and os.path.isdir(os.path.join(data_dir, d))), reverse=True)
        for yr in ([int(water_year)] if water_year else years):
            ydir = os.path.join(data_dir, str(yr))
            if not os.path.isdir(ydir):
                continue
            hst = [os.path.join(ydir, f) for f in os.listdir(ydir) if f.lower().split(";")[0].endswith(".hst")]
            if not hst:
                continue
            path = max(hst, key=os.path.getsize)
            kinds = {}
            with open(path, "r", encoding="latin-1", errors="replace") as fp:
                for line in fp:
                    if len(line) > 9 and line[:8].isdigit():
                        kinds.setdefault(int(line[:8]), set()).add(line[8].upper())
            return yr, path, kinds
        return None, None, {}

    def execute(self, parameters, messages):
        import json
        gdb_path = parameters[0].valueAsText
        basin_id = parameters[1].valueAsText
        select_flagged = bool(parameters[2].value) if parameters[2].value is not None else True
        model_checks = bool(parameters[3].value) if len(parameters) > 3 and parameters[3].value is not None else True
        data_dir = parameters[4].valueAsText if len(parameters) > 4 else None
        water_year = parameters[5].value if len(parameters) > 5 else None
        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"

        node_fields = {f.name.upper() for f in arcpy.ListFields(nodes_fc)}
        has_stn = "STATIONORGAGEID" in node_fields
        has_out = "ISOUTLET" in node_fields
        cols = ["NodeId", "NodeName", "NodeSubtype", "ReachIndex", "SHAPE@XY"] + (["StationOrGageId"] if has_stn else []) + (["IsOutlet"] if has_out else [])

        nodes = {}
        station = {}
        outlet_flag = set()
        bad_nodes = set()
        zero_coords = []
        dups = []
        with arcpy.da.SearchCursor(nodes_fc, cols, where) as cur:
            for row in cur:
                nid, nm, nsub, ridx, xy = row[:5]
                if not nid:
                    continue
                if nid in nodes:
                    dups.append(nid)
                    bad_nodes.add(nid)
                x, y = (xy[0] or 0.0, xy[1] or 0.0) if xy else (0.0, 0.0)
                nodes[nid] = (nm or nid, nsub, ridx, x, y)
                if has_stn:
                    try:
                        s = int(row[5]) if row[5] not in (None, "") else 0
                    except (TypeError, ValueError):
                        s = 0
                    if s > 0:
                        station[nid] = s
                if has_out and (row[-1] or 0) == 1:
                    outlet_flag.add(nid)
                if abs(x) < 100.0 and abs(y) < 100.0:
                    zero_coords.append(f"{nid} ({nm})")
                    bad_nodes.add(nid)

        adj = {nid: [] for nid in nodes}
        rev = {nid: [] for nid in nodes}
        in_deg = {nid: 0 for nid in nodes}
        out_deg = {nid: 0 for nid in nodes}
        bad_edges = set()
        broken_links = []
        edge_sub = {}
        with arcpy.da.SearchCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype"], where) as cur:
            for eid, f_id, t_id, rsub in cur:
                if f_id not in nodes or t_id not in nodes or f_id == t_id:
                    broken_links.append(f"{eid}: {f_id} -> {t_id}")
                    if eid: bad_edges.add(eid)
                    continue
                adj[f_id].append((t_id, eid))
                rev[t_id].append(f_id)
                out_deg[f_id] += 1
                in_deg[t_id] += 1
                edge_sub[eid] = (f_id, t_id, rsub)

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
        topo_ok = not (dups or zero_coords or broken_links or orphans or cycles)
        if topo_ok:
            arcpy.AddMessage("PASSED: All nodes and reaches are valid, placed, and connected.")

        model_issues = 0
        if model_checks and nodes:
            def lbl(nid):
                return f"{nid} ({nodes[nid][0]}{', ' + str(station[nid]) if nid in station else ''})"
            def warn(title, items, flag_nodes=(), flag_edges=()):
                nonlocal model_issues
                if not items:
                    return
                model_issues += 1
                arcpy.AddWarning(f"{title} ({len(items)}): {'; '.join(items[:15])}{' ...' if len(items) > 15 else ''}")
                bad_nodes.update(flag_nodes)
                bad_edges.update(flag_edges)

            arcpy.AddMessage("--- Model checks ---")
            # GIS station numbers that the history data carries under another number (basin.json GageAliases)
            aliases = {}
            bj = os.path.join(r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting", "basins", basin_id, "basin.json")
            try:
                with open(bj, "r", encoding="utf-8-sig") as fp:
                    aliases = {int(k): int(v) for k, v in (json.load(fp).get("GageAliases") or {}).items()}
            except Exception:
                aliases = {}
            hstn = {nid: aliases.get(s, s) for nid, s in station.items()}
            is_div = lambda nid: nodes[nid][1] == 3

            # Sink nodes (named "Sink...") are intentional end points (canal tails, seepage, the ends of reaches kept inactive for display):
            # never reported as extra outlets or as nodes that do not drain, and never deleted by this tool.
            is_sink = lambda nid: str(nodes[nid][0] or "").strip().lower().startswith("sink")
            sinks = [n for n in nodes if is_sink(n)]
            if sinks:
                arcpy.AddMessage(f"{len(sinks)} Sink node(s) kept as intentional end points.")
            # 1. one outlet: the IsOutlet flag, and the non-diversion nodes where water leaves the graph
            ends = [nid for nid in nodes if out_deg[nid] == 0 and not is_div(nid) and not is_sink(nid)]
            main_flags = sorted(n for n in outlet_flag if not is_sink(n))
            if len(main_flags) != 1:
                warn("Non-sink nodes flagged IsOutlet (expected exactly 1)" if main_flags else "No non-sink node flagged IsOutlet (expected 1)",
                     [lbl(n) for n in main_flags] or ["none"], main_flags)
            if len(ends) > 1:
                warn("Non-diversion nodes with no downstream reach (water leaves the graph; expected only the outlet)", [lbl(n) for n in sorted(ends)], ends)

            # 2. river nodes that do not drain to the outlet (diversion dead-ends are expected). With several candidates, the main outlet is
            #    the flagged or end node that the most nodes drain to.
            def upstream_of(o):
                seen, stack = {o}, [o]
                while stack:
                    for p in rev[stack.pop()]:
                        if p not in seen:
                            seen.add(p)
                            stack.append(p)
                return seen
            cands = sorted(set(main_flags) | set(ends))
            catch = {c: upstream_of(c) for c in cands}
            outlet = max(cands, key=lambda c: len(catch[c])) if cands else None
            if outlet:
                if len(cands) > 1:
                    arcpy.AddMessage(f"Main outlet taken as {lbl(outlet)}: {len(catch[outlet])} of {len(nodes)} nodes drain to it.")
                drains = catch[outlet]
                not_draining = [n for n in nodes if n not in drains and not is_div(n) and not is_sink(n)]
                warn("Non-diversion nodes that do not drain to the outlet (canal measurement or broken link; the engine will not end a reach there)",
                     [lbl(n) for n in sorted(not_draining)], not_draining)

            # 3. one node per station
            by_stn = {}
            for nid, s in hstn.items():
                if s >= 10000000:  # real 8-digit gage/diversion numbers only; small numbers are GIS placeholders
                    by_stn.setdefault(s, []).append(nid)
            shared = {s: ids for s, ids in by_stn.items() if len(ids) > 1}
            warn("Stations carried by more than one node (after GageAliases)", [f"{s}: {', '.join(ids)}" for s, ids in sorted(shared.items())],
                 [n for ids in shared.values() for n in ids])

            # 3b. a headwater node has no reach flowing into it; one that does is a junction (older Tool #6 wrote river turnouts as subtype 1)
            hw_in = [n for n in nodes if nodes[n][1] == 1 and in_deg[n] > 0]
            warn("HeadwaterInflow nodes with reaches flowing into them (change NodeSubtype to 5 - Confluence/Junction)", [lbl(n) for n in sorted(hw_in)], hw_in)

            # 4. off-reach headgate stubs: a reach into a dead-end diversion should be a BranchDiversionChannel (ReachSubtype 3)
            bad_stub = [eid for eid, (f_id, t_id, rsub) in edge_sub.items() if is_div(t_id) and out_deg[t_id] == 0 and rsub not in (3, 4)]
            warn("Reaches into dead-end diversions not typed BranchDiversionChannel (ReachSubtype 3)",
                 [f"{eid} ({edge_sub[eid][0]} -> {edge_sub[eid][1]}, subtype {edge_sub[eid][2]})" for eid in sorted(bad_stub)], (), bad_stub)

            # 5. node types against the year's history records (F flow, D/P diversion, R reservoir)
            yr, hst_path, kinds = self._history_stations(data_dir, water_year)
            if not kinds:
                arcpy.AddMessage(f"History-data checks skipped: no .HST found under {data_dir or '(no data folder)'}" + (f" for {water_year}" if water_year else ""))
            else:
                arcpy.AddMessage(f"History-data checks against {os.path.basename(hst_path)} (water year {yr}).")
                k = lambda s: kinds.get(s, set())
                gage_is_div = [n for n, s in hstn.items() if nodes[n][1] == 6 and not ({"F"} & k(s)) and ({"D", "P"} & k(s))]
                warn("StreamGage nodes whose station has only diversion records (change NodeSubtype to 3 - Diversion)", [lbl(n) for n in sorted(gage_is_div)], gage_is_div)
                div_is_gage = [n for n, s in hstn.items() if nodes[n][1] == 3 and ({"F"} & k(s)) and not ({"D", "P"} & k(s))]
                warn("Diversion nodes whose station has only flow records (a gage or measured canal; check NodeSubtype)", [lbl(n) for n in sorted(div_is_gage)], div_is_gage)
                no_data = [n for n, s in hstn.items() if nodes[n][1] == 6 and n not in gage_is_div and not k(s) and s >= 10000000]
                warn("StreamGage nodes whose station has no records in the history file (unmeasured that year, or a GIS number to alias)", [lbl(n) for n in sorted(no_data)], no_data)
                res_ids = {}
                for n in nodes:
                    if nodes[n][1] == 2:
                        s = hstn.get(n)
                        if s is None and n.upper().startswith("RES_") and n[4:].isdigit():
                            s = aliases.get(int(n[4:]), int(n[4:]))
                        res_ids[n] = s
                bad_res = [n for n, s in res_ids.items() if not s or "R" not in k(s)]
                warn("Reservoir nodes whose station (StationOrGageId or RES_<station> NodeId, after GageAliases) has no reservoir records",
                     [f"{n} ({nodes[n][0]}, {res_ids[n] or 'no station'})" for n in sorted(bad_res)], bad_res)
                on_graph = set(hstn.values()) | {s for s in res_ids.values() if s}
                miss_f = sorted(s for s, t in kinds.items() if "F" in t and s not in on_graph)
                warn("Measured flow stations in the history file that are not on the graph (reaches merge across them)", [str(s) for s in miss_f])
                miss_d = sorted(s for s, t in kinds.items() if t & {"D", "P"} and s not in on_graph)
                if miss_d:
                    model_issues += 1
                    arcpy.AddWarning(f"Diversion stations in the history file that are not on the graph ({len(miss_d)}; the engine places them by legacy reach when it can): "
                                     f"{', '.join(str(s) for s in miss_d[:30])}{' ...' if len(miss_d) > 30 else ''}")
            if model_issues == 0:
                arcpy.AddMessage("PASSED: model checks found no issues.")
            else:
                arcpy.AddMessage(f"Model checks: {model_issues} issue group(s) flagged above.")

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

        return _apply_active_context([p_gdb, p_wrpod, p_basin, p_max_km])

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

        where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"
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





class SnapRiverNodesToNhd(object):
    # NodeSubtype codes written by the export (Tool #1): 1 Headwater, 2 Reservoir, 3 Diversion, 4 ReturnFlowInflow, 5 Confluence/Junction, 6 StreamGage
    SUBTYPES = {"1 - Headwater Inflow": 1, "2 - Reservoir": 2, "4 - Return Flow Inflow": 4, "5 - Confluence / Junction": 5, "6 - Stream Gage": 6}

    def __init__(self):
        self.label = "10. Snap River Nodes to NHD Flowlines"
        self.description = ("Moves river nodes (stream gages, junctions/confluences, reservoirs, return-flow inflows, headwaters) onto the nearest NHD river "
                            "flowline within a maximum distance. Diversion nodes are never moved: they keep the IDWR headgate location and connect to the "
                            "river through a junction and stub (Tool #6). Records SnapDistM, SnapFlowline and SnapStatus on each node, and moves the end "
                            "vertices of attached AccountingReaches with their nodes. Preview mode reports without editing. Run Tool #3 afterwards to retrace.")
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_nhd = arcpy.Parameter(displayName="NHD Flowlines Feature Class or Layer", name="nhd_flowlines", datatype=["GPFeatureLayer", "DEFeatureClass"], parameterType="Required", direction="Input")
        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_dist = arcpy.Parameter(displayName="Maximum Snap Distance (Meters)", name="max_snap_m", datatype="GPDouble", parameterType="Required", direction="Input")
        p_dist.value = 500.0
        p_types = arcpy.Parameter(displayName="Node Types to Snap", name="node_types", datatype="GPString", parameterType="Required", direction="Input", multiValue=True)
        p_types.filter.type = "ValueList"
        p_types.filter.list = list(self.SUBTYPES.keys())
        p_types.value = list(self.SUBTYPES.keys())
        p_prev = arcpy.Parameter(displayName="Preview Only (Report, Do Not Move Nodes)", name="preview_only", datatype="GPBoolean", parameterType="Optional", direction="Input")
        p_prev.value = True
        return _apply_active_context([p_gdb, p_nhd, p_basin, p_dist, p_types, p_prev])

    def execute(self, parameters, messages):
        import math
        gdb_path = parameters[0].valueAsText
        nhd_fc = parameters[1].valueAsText
        basin_id = (parameters[2].valueAsText or "").strip()
        max_m = float(parameters[3].value or 500.0)
        types = {self.SUBTYPES[t.strip("'\"")] for t in (parameters[4].valueAsText or "").split(";") if t.strip("'\"") in self.SUBTYPES}
        preview = bool(parameters[5].value) if parameters[5].value is not None else True

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        target_sr = arcpy.Describe(nodes_fc).spatialReference
        where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"
        if not types:
            arcpy.AddError("Choose at least one node type to snap.")
            return

        # Only the selected AccountingNodes when the map has a selection on them
        selected = None
        try:
            m = arcpy.mp.ArcGISProject("CURRENT").activeMap
            if m:
                for lyr in m.listLayers():
                    if lyr.isFeatureLayer and lyr.supports("DATASOURCE") and lyr.dataSource.lower().endswith("accountingnodes"):
                        sel = lyr.getSelectionSet()
                        if sel:
                            oid_fld = arcpy.Describe(lyr).OIDFieldName
                            selected = {r[0] for r in arcpy.da.SearchCursor(nodes_fc, ["NodeId"], f"{oid_fld} IN ({','.join(str(o) for o in sel)})")}
                            arcpy.AddMessage(f"Selection active: considering only {len(selected)} selected node(s).")
                        break
        except Exception:
            selected = None

        # River flowline segments (no canals, ditches, drains, pipelines or connectors), bucketed on a 2 km grid
        nhd_fnames = {fld.name.upper(): fld.name for fld in arcpy.ListFields(nhd_fc)}
        ftype_fld, fcode_fld, gnis_fld = nhd_fnames.get("FTYPE"), nhd_fnames.get("FCODE"), nhd_fnames.get("GNIS_NAME")
        read_cols = ["SHAPE@"] + [c for c in (ftype_fld, fcode_fld, gnis_fld) if c]
        skip_ft = ("428", "334", "566", "420", "336", "pipeline", "connector", "coastline", "underground", "canal", "ditch")
        segs, grid = [], {}
        with arcpy.da.SearchCursor(nhd_fc, read_cols, spatial_reference=target_sr) as cur:
            for row in cur:
                if not row[0]:
                    continue
                ci = 1
                ft = str(row[ci]).lower().strip() if ftype_fld and row[ci] is not None else ""
                if ftype_fld: ci += 1
                fc = str(row[ci]).lower().strip() if fcode_fld and row[ci] is not None else ""
                if fcode_fld: ci += 1
                if any(ft.startswith(s) or s in ft for s in skip_ft) or fc.startswith("46006"):
                    continue
                gn = str(row[ci]).strip() if gnis_fld and row[ci] is not None else ""
                if any(w in gn.lower() for w in ("canal", "ditch", "drain", "wasteway", "lateral")):
                    continue
                for part in row[0]:
                    pts = [pt for pt in part if pt is not None]
                    for a, b in zip(pts[:-1], pts[1:]):
                        idx = len(segs)
                        segs.append((a.X, a.Y, b.X, b.Y, gn))
                        for gx in range(int(min(a.X, b.X) // 2000), int(max(a.X, b.X) // 2000) + 1):
                            for gy in range(int(min(a.Y, b.Y) // 2000), int(max(a.Y, b.Y) // 2000) + 1):
                                grid.setdefault((gx, gy), []).append(idx)
        arcpy.AddMessage(f"Indexed {len(segs)} NHD river segments.")

        def nearest(px, py):
            best_d, best_xy, best_gn = float("inf"), None, ""
            rad = int(max_m // 2000) + 1
            gx0, gy0 = int(px // 2000), int(py // 2000)
            for gx in range(gx0 - rad, gx0 + rad + 1):
                for gy in range(gy0 - rad, gy0 + rad + 1):
                    for idx in grid.get((gx, gy), []):
                        x1, y1, x2, y2, gn = segs[idx]
                        dx, dy = x2 - x1, y2 - y1
                        l2 = dx * dx + dy * dy
                        t = max(0.0, min(1.0, ((px - x1) * dx + (py - y1) * dy) / l2)) if l2 > 0 else 0.0
                        qx, qy = x1 + t * dx, y1 + t * dy
                        d = math.hypot(px - qx, py - qy)
                        if d < best_d:
                            best_d, best_xy, best_gn = d, (qx, qy), gn
            return best_d, best_xy, best_gn

        if not preview:
            have = {f.name.upper() for f in arcpy.ListFields(nodes_fc)}
            if "SNAPDISTM" not in have: arcpy.AddField_management(nodes_fc, "SnapDistM", "DOUBLE", field_alias="Snap Distance (m)")
            if "SNAPFLOWLINE" not in have: arcpy.AddField_management(nodes_fc, "SnapFlowline", "TEXT", field_length=120, field_alias="Snapped NHD Flowline")
            if "SNAPSTATUS" not in have: arcpy.AddField_management(nodes_fc, "SnapStatus", "TEXT", field_length=20, field_alias="Snap Status")

        moved, too_far, already, report = {}, [], 0, []
        cols = ["NodeId", "NodeName", "NodeSubtype", "SHAPE@XY"] + ([] if preview else ["SnapDistM", "SnapFlowline", "SnapStatus"])
        cur_cls = arcpy.da.SearchCursor if preview else arcpy.da.UpdateCursor
        with cur_cls(nodes_fc, cols, where) as cur:
            for row in cur:
                nid, nm, sub, xy = row[0], row[1], row[2], row[3]
                if sub not in types or (selected is not None and nid not in selected) or not xy or xy[0] is None:
                    continue
                d, q, gn = nearest(xy[0], xy[1])
                if q is None or d > max_m:
                    too_far.append(f"{nid} ({nm}): {'no river within search' if q is None else f'{d:,.0f} m'}")
                    if not preview: cur.updateRow([nid, nm, sub, xy, (None if q is None else round(d, 1)), (gn or "")[:120], "TOO_FAR"])
                    continue
                if d < 0.5:
                    already += 1
                    if not preview: cur.updateRow([nid, nm, sub, xy, round(d, 1), (gn or "")[:120], "ON_RIVER"])
                    continue
                moved[nid] = q
                report.append(f"{nid} ({nm}) -> {gn or 'unnamed flowline'}: {d:,.0f} m")
                if not preview: cur.updateRow([nid, nm, sub, q, round(d, 1), (gn or "")[:120], "SNAPPED"])

        verb = "Would move" if preview else "Moved"
        arcpy.AddMessage(f"{verb} {len(moved)} node(s); {already} already on a river flowline; {len(too_far)} beyond {max_m:,.0f} m left in place.")
        for line in sorted(report, key=lambda s: -float(s.rsplit(": ", 1)[1].replace(",", "").split()[0]))[:40]:
            arcpy.AddMessage("  " + line)
        if too_far:
            arcpy.AddWarning("Not snapped (check location or raise the distance): " + "; ".join(too_far[:25]) + (" ..." if len(too_far) > 25 else ""))
        if preview or not moved:
            if preview: arcpy.AddMessage("Preview only: no edits made. Uncheck 'Preview Only' to apply.")
            return

        # Move the end vertices of attached reaches with their nodes (interior traced vertices kept)
        n_edges = 0
        with arcpy.da.UpdateCursor(edges_fc, ["FromNodeId", "ToNodeId", "SHAPE@"], where) as cur:
            for f_id, t_id, geom in cur:
                if f_id not in moved and t_id not in moved or geom is None:
                    continue
                parts = [[pt for pt in part if pt is not None] for part in geom]
                if not parts or not parts[0]:
                    continue
                if f_id in moved: parts[0][0] = arcpy.Point(*moved[f_id])
                if t_id in moved: parts[-1][-1] = arcpy.Point(*moved[t_id])
                cur.updateRow([f_id, t_id, arcpy.Polyline(arcpy.Array([arcpy.Array(p) for p in parts]), target_sr)])
                n_edges += 1
        arcpy.AddMessage(f"Updated the end vertices of {n_edges} attached AccountingReaches.")
        arcpy.AddMessage("Tip: run Tool #3 (Snap & Trace Accounting Reaches Along NHD Flowlines) to retrace the reaches between the snapped nodes, then Tool #4 to validate.")


class ConvertOffRiverDiversionsToStubs(object):
    def __init__(self):
        self.label = "6. Convert Off-River Inline Diversions to Lateral Stubs"
        self.description = "Finds Diversion nodes wired inline on MainstemReach edges that sit farther than the threshold from the mainstem river, inserts a Junction node on the river, routes the mainstem cleanly through the junction, and connects the diversion via a BranchDiversionChannel (ReachSubtype=3) lateral stub."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"

        p_nhd = arcpy.Parameter(displayName="NHD Flowlines Feature Class or Layer", name="nhd_flowlines", datatype=["GPFeatureLayer", "DEFeatureClass"], parameterType="Required", direction="Input")
        p_nhd.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb\Payette_NHDFlowline"

        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "payette_wd65"

        p_dist = arcpy.Parameter(displayName="Off-River Threshold Distance (Meters)", name="off_river_m", datatype="GPDouble", parameterType="Required", direction="Input")
        p_dist.value = 150.0

        return _apply_active_context([p_gdb, p_nhd, p_basin, p_dist])

    def execute(self, parameters, messages):
        import math
        gdb_path = parameters[0].valueAsText
        nhd_fc = parameters[1].valueAsText
        basin_id = (parameters[2].valueAsText or "").strip()
        thresh_m = float(parameters[3].value)

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        target_sr = arcpy.Describe(edges_fc).spatialReference
        where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"

        jct_sub = 5  # Confluence/junction (export subtype map); replaced by the domain's junction code when one exists
        for dom in arcpy.da.ListDomains(gdb_path):
            if "node" in dom.name.lower() and dom.domainType == "CodedValue":
                for k, v in dom.codedValues.items():
                    if any(w in str(v).lower() for w in ("junction", "confluence")):
                        jct_sub = k
                        break

        nhd_fnames = {fld.name.upper(): fld.name for fld in arcpy.ListFields(nhd_fc)}
        ftype_fld, fcode_fld, gnis_fld = nhd_fnames.get("FTYPE"), nhd_fnames.get("FCODE"), nhd_fnames.get("GNIS_NAME")
        read_cols = ["SHAPE@"] + [c for c in (ftype_fld, fcode_fld, gnis_fld) if c]

        river_segs = []
        skip_ft = ("428", "334", "566", "420", "336", "pipeline", "connector", "coastline", "underground", "canal", "ditch")
        with arcpy.da.SearchCursor(nhd_fc, read_cols, spatial_reference=target_sr) as cur:
            for row in cur:
                if not row[0]: continue
                ci = 1
                ft = str(row[ci]).lower().strip() if ftype_fld and row[ci] is not None else ""
                if ftype_fld: ci += 1
                fc = str(row[ci]).lower().strip() if fcode_fld and row[ci] is not None else ""
                if fcode_fld: ci += 1
                if any(ft.startswith(s) or s in ft for s in skip_ft) or fc.startswith("46006"): continue
                gn = str(row[ci]).strip() if gnis_fld and row[ci] is not None else ""
                if any(w in gn.lower() for w in ("canal", "ditch", "slough", "drain", "wasteway", "lateral")): continue
                for part in row[0]:
                    pts = [pt for pt in part if pt is not None]
                    for a, b in zip(pts[:-1], pts[1:]):
                        river_segs.append((a.X, a.Y, b.X, b.Y, gn))

        grid = {}
        for idx, (x1, y1, x2, y2, gn) in enumerate(river_segs):
            for gx in range(int(min(x1, x2)//2000)-1, int(max(x1, x2)//2000)+2):
                for gy in range(int(min(y1, y2)//2000)-1, int(max(y1, y2)//2000)+2):
                    grid.setdefault((gx, gy), []).append(idx)

        def nearest_river_pt(px, py):
            best_d, best_xy, best_gn = float("inf"), None, ""
            for rad in (1, 3):
                gx0, gy0 = int(px//2000), int(py//2000)
                for gx in range(gx0-rad, gx0+rad+1):
                    for gy in range(gy0-rad, gy0+rad+1):
                        for idx in grid.get((gx, gy), []):
                            x1, y1, x2, y2, gn = river_segs[idx]
                            dx, dy = x2 - x1, y2 - y1
                            l2 = dx*dx + dy*dy
                            t = max(0.0, min(1.0, ((px-x1)*dx + (py-y1)*dy)/l2)) if l2 > 0 else 0.0
                            qx, qy = x1 + t*dx, y1 + t*dy
                            d = math.hypot(px - qx, py - qy)
                            if d < best_d:
                                best_d, best_xy, best_gn = d, (qx, qy), gn
                if best_xy is not None:
                    break
            return best_d, best_xy, best_gn

        nodes = {}
        with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "NodeName", "NodeSubtype", "ReachIndex", "IsOutlet", "SHAPE@XY"], where) as cur:
            for nid, nm, sub, ridx, outl, xy in cur:
                if xy and xy[0] is not None:
                    nodes[nid] = (nm, sub, ridx, outl, xy[0], xy[1])

        in_main, out_main = {}, {}
        with arcpy.da.SearchCursor(edges_fc, ["OBJECTID", "EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype"], where) as cur:
            for oid, eid, fn, tn, sub in cur:
                if sub == 1:
                    out_main.setdefault(fn, []).append((oid, eid, fn, tn))
                    in_main.setdefault(tn, []).append((oid, eid, fn, tn))

        candidates = []
        for nid, (nm, sub, ridx, outl, px, py) in nodes.items():
            if sub != 3 or outl == 1: continue
            if nid not in in_main or nid not in out_main: continue
            dist_m, snap_xy, gn = nearest_river_pt(px, py)
            if snap_xy and thresh_m < dist_m <= 15000.0:
                candidates.append((nid, nm, ridx, px, py, snap_xy[0], snap_xy[1], dist_m, gn))

        if not candidates:
            arcpy.AddMessage(f"No off-river inline diversions found > {thresh_m:.0f}m from mainstem rivers.")
            return

        new_nodes, stub_edges, rewire_to, rewire_from = [], [], {}, {}
        for nid, nm, ridx, px, py, qx, qy, dist_m, gn in candidates:
            jct_id = f"JCT_{nid}"
            if jct_id in nodes: continue
            jct_name = f"{nm or nid} River Turnout"[:120]
            new_nodes.append((jct_id, jct_name, basin_id, jct_sub, ridx, 0, arcpy.PointGeometry(arcpy.Point(qx, qy), target_sr)))
            stub_line = arcpy.Polyline(arcpy.Array([arcpy.Point(qx, qy), arcpy.Point(px, py)]), target_sr)
            stub_edges.append((f"STUB_{nid}", jct_id, nid, basin_id, 3, ridx, 0, 1.0, 0.0, (gn or "Lateral Turnout")[:120], stub_line))
            rewire_to[nid] = (jct_id, qx, qy)
            rewire_from[nid] = (jct_id, qx, qy)

        with arcpy.da.InsertCursor(nodes_fc, ["NodeId", "NodeName", "BasinId", "NodeSubtype", "ReachIndex", "IsOutlet", "SHAPE@"]) as ic:
            for row in new_nodes: ic.insertRow(row)

        with arcpy.da.UpdateCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "SHAPE@"], where) as uc:
            for eid, fn, tn, sub, geom in uc:
                if sub == 1 and (fn in rewire_from or tn in rewire_to):
                    new_fn = rewire_from[fn][0] if fn in rewire_from else fn
                    new_tn = rewire_to[tn][0] if tn in rewire_to else tn
                    p1 = arcpy.Point(*rewire_from[fn][1:]) if fn in rewire_from else arcpy.Point(*nodes[fn][4:])
                    p2 = arcpy.Point(*rewire_to[tn][1:]) if tn in rewire_to else arcpy.Point(*nodes[tn][4:])
                    uc.updateRow([eid, new_fn, new_tn, sub, arcpy.Polyline(arcpy.Array([p1, p2]), target_sr)])

        with arcpy.da.InsertCursor(edges_fc, ["EdgeId", "FromNodeId", "ToNodeId", "BasinId", "ReachSubtype", "ReachIndex", "LagDays", "Efficiency", "ReturnFraction", "ReachName", "SHAPE@"]) as ic:
            for row in stub_edges: ic.insertRow(row)

        arcpy.AddMessage(f"Converted {len(new_nodes)} off-river inline diversions (>{thresh_m:.0f}m from river) into river Junctions + BranchDiversionChannel stubs.")
        arcpy.AddMessage("Tip: Run Tool #3 (Snap & Trace Accounting Reaches Along NHD Flowlines) next to trace the updated mainstem and stub geometries.")

class TraceAndAddNewNhdReach(object):
    def __init__(self):
        self.label = "7. Trace & Add New Reach Between Two Nodes"
        self.description = "Selects a FromNodeId and ToNodeId from AccountingNodes, traces the shortest path along NHDFlowline, and inserts a new AccountingReaches feature with all required attributes."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"D:\WRA\c4Basins\gis\Payette.gdb"

        p_nhd = arcpy.Parameter(displayName="NHD Flowlines Layer or Feature Class", name="nhd_flowlines", datatype=["GPFeatureLayer", "DEFeatureClass"], parameterType="Required", direction="Input")

        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "payette_wd65"

        p_from = arcpy.Parameter(displayName="From Node ID (Upstream)", name="from_node_id", datatype="GPString", parameterType="Required", direction="Input")
        p_to = arcpy.Parameter(displayName="To Node ID (Downstream)", name="to_node_id", datatype="GPString", parameterType="Required", direction="Input")

        p_sub = arcpy.Parameter(displayName="Reach Subtype", name="reach_subtype", datatype="GPString", parameterType="Required", direction="Input")
        p_sub.filter.type = "ValueList"
        p_sub.filter.list = ["1 - MainstemReach", "2 - TributaryReach", "3 - BranchDiversionChannel"]
        p_sub.value = "3 - BranchDiversionChannel"

        p_eid = arcpy.Parameter(displayName="New Edge ID (Optional - Auto-Generated if Blank)", name="edge_id", datatype="GPString", parameterType="Optional", direction="Input")
        p_ridx = arcpy.Parameter(displayName="Reach Index", name="reach_index", datatype="GPLong", parameterType="Optional", direction="Input")
        p_ridx.value = 1

        return _apply_active_context([p_gdb, p_nhd, p_basin, p_from, p_to, p_sub, p_eid, p_ridx])

    def updateParameters(self, parameters):
        gdb_path = parameters[0].valueAsText
        basin_id = parameters[2].valueAsText
        if gdb_path and basin_id and arcpy.Exists(os.path.join(gdb_path, "AccountingNodes")):
            nodes_fc = os.path.join(gdb_path, "AccountingNodes")
            where = f"BasinId = '{basin_id}' AND (IsActive = 1 OR IsActive IS NULL)"
            nids = sorted({r[0] for r in arcpy.da.SearchCursor(nodes_fc, ["NodeId"], where) if r[0]})
            parameters[3].filter.type = "ValueList"
            parameters[3].filter.list = nids
            parameters[4].filter.type = "ValueList"
            parameters[4].filter.list = nids

    def execute(self, parameters, messages):
        import heapq, math
        gdb_path = parameters[0].valueAsText
        nhd_fc = parameters[1].valueAsText
        basin_id = parameters[2].valueAsText.strip()
        from_id = parameters[3].valueAsText.strip()
        to_id = parameters[4].valueAsText.strip()
        rsub = int(parameters[5].valueAsText.split("-")[0].strip())
        edge_id = (parameters[6].valueAsText or "").strip() or f"WRA_E_TR_{from_id.split('_')[-1]}_{to_id.split('_')[-1]}"
        ridx = int(parameters[7].value or 1)

        nodes_fc = os.path.join(gdb_path, "AccountingNodes")
        edges_fc = os.path.join(gdb_path, "AccountingReaches")
        sr = arcpy.Describe(edges_fc).spatialReference

        pts_map = {}
        with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@"], f"BasinId = '{basin_id}' AND NodeId IN ('{from_id}', '{to_id}')") as cur:
            for nid, geom in cur:
                if geom: pts_map[nid] = geom.firstPoint
        if from_id not in pts_map or to_id not in pts_map:
            arcpy.AddError(f"Could not locate {from_id} and {to_id} in {nodes_fc}.")
            return
        p_start, p_end = pts_map[from_id], pts_map[to_id]

        pad = 15000.0
        xmin, xmax = min(p_start.X, p_end.X) - pad, max(p_start.X, p_end.X) + pad
        ymin, ymax = min(p_start.Y, p_end.Y) - pad, max(p_start.Y, p_end.Y) + pad

        adj, verts = {}, {}
        def vkey(pt):
            k = (round(pt.X, 1), round(pt.Y, 1))
            verts[k] = pt
            return k

        nhd_fields = {f.name.upper(): f.name for f in arcpy.ListFields(nhd_fc)}
        gnis_fld = nhd_fields.get("GNIS_NAME")
        cols = ["SHAPE@"] + ([gnis_fld] if gnis_fld else [])
        with arcpy.da.SearchCursor(nhd_fc, cols, spatial_reference=sr) as cur:
            for row in cur:
                geom = row[0]
                if not geom: continue
                ext = geom.extent
                if ext.XMax < xmin or ext.XMin > xmax or ext.YMax < ymin or ext.YMin > ymax: continue
                gn = str(row[1]).strip() if (gnis_fld and row[1]) else ""
                for part in geom:
                    pts = [pt for pt in part if pt is not None]
                    if len(pts) < 2: continue
                    k0, k1 = vkey(pts[0]), vkey(pts[-1])
                    w = geom.length
                    adj.setdefault(k0, []).append((k1, w, gn, pts))
                    adj.setdefault(k1, []).append((k0, w, gn, list(reversed(pts))))

        traced_line = arcpy.Polyline(arcpy.Array([p_start, p_end]), sr)
        rname = f"{from_id} -> {to_id}"[:120]
        if verts:
            ks = min(verts.keys(), key=lambda k: math.hypot(k[0] - p_start.X, k[1] - p_start.Y))
            ke = min(verts.keys(), key=lambda k: math.hypot(k[0] - p_end.X, k[1] - p_end.Y))
            dist, prev, pq = {ks: 0.0}, {}, [(0.0, ks)]
            while pq:
                d, u = heapq.heappop(pq)
                if u == ke: break
                if d > dist.get(u, float("inf")): continue
                for v, w, gn, seg in adj.get(u, []):
                    if d + w < dist.get(v, float("inf")):
                        dist[v] = d + w; prev[v] = (u, gn, seg); heapq.heappush(pq, (d + w, v))
            if ke in prev:
                chain, cur = [], ke
                while cur != ks:
                    u, gn, seg = prev[cur]; chain.append((gn, seg)); cur = u
                ordered = [p_start]
                names = []
                for gn, seg in reversed(chain):
                    if gn: names.append(gn)
                    for pt in seg:
                        if math.hypot(pt.X - ordered[-1].X, pt.Y - ordered[-1].Y) > 0.5:
                            ordered.append(pt)
                if math.hypot(p_end.X - ordered[-1].X, p_end.Y - ordered[-1].Y) > 0.5:
                    ordered.append(p_end)
                traced_line = arcpy.Polyline(arcpy.Array(ordered), sr)
                if names: rname = names[0][:120]

        field_types = {f.name: f.type for f in arcpy.ListFields(edges_fc)}
        avail = set(field_types.keys())
        sub_label = {1: "StreamReach", 2: "TributaryReach", 3: "DiversionTurnout"}.get(rsub, "StreamReach")
        wra_sub_val = 0 if field_types.get("WraEdgeSubtype") in ("SmallInteger", "Integer") else sub_label
        row_dict = {
            "SHAPE@": traced_line, "EdgeId": edge_id, "FromNodeId": from_id, "ToNodeId": to_id,
            "BasinId": basin_id, "ReachSubtype": rsub, "WraEdgeSubtype": wra_sub_val,
            "ReachIndex": ridx, "LagDays": 0, "Efficiency": 1.0, "ReturnFraction": 0.0,
            "ReachName": rname, "IsActive": 1
        }
        ins_fields = [k for k in row_dict if k == "SHAPE@" or k in avail]
        with arcpy.da.InsertCursor(edges_fc, ins_fields) as icur:
            icur.insertRow([row_dict[k] for k in ins_fields])
        arcpy.AddMessage(f"Added traced reach {edge_id}: {from_id} -> {to_id} ({traced_line.length:,.1f} m, ReachName='{rname}').")








class FilterChartToSelectedNode(object):
    def __init__(self):
        self.label = "8. Filter Chart to Selected Map Node"
        self.description = "Filters StationDaily standalone table(s) to the selected AccountingNodes feature, titles the chart with the node name, and forces an immediate chart redraw."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_mode = arcpy.Parameter(displayName="Reservoir Chart (when a reservoir node is selected)", name="reservoir_mode", datatype="GPString", parameterType="Optional", direction="Input")
        p_mode.filter.type = "ValueList"
        p_mode.filter.list = ["Reservoir contents", "Reservoir storage account (all accounts in the reservoir)", "User storage accounts in the reservoir"]
        p_mode.value = "Reservoir contents"
        p_acct = arcpy.Parameter(displayName="Storage Account (accounts held in the selected reservoir)", name="account_filter", datatype="GPString", parameterType="Optional", direction="Input")
        p_acct.filter.type = "ValueList"
        p_acct.filter.list = ["All accounts"]
        p_acct.value = "All accounts"
        p_max = arcpy.Parameter(displayName="Largest User Accounts to Show Individually (the rest are summed)", name="max_accounts", datatype="GPLong", parameterType="Optional", direction="Input")
        p_max.value = 10
        return [p_mode, p_acct, p_max]

    @staticmethod
    def _reservoir_accounts():
        """Accounts held in the reservoir node selected on the active map: ["USER_x__T# - name (space AF)", ...], largest space first."""
        try:
            import json as _json
            m = arcpy.mp.ArcGISProject("CURRENT").activeMap
            if m is None: return []
            basin_id = next((t.name.split("_", 1)[1] for t in m.listTables() if t.name.lower().startswith(("storagedaily_", "stationdaily_", "reservoirdaily_"))), "")
            stn = None
            for lyr in m.listLayers():
                if not (lyr.isFeatureLayer and lyr.supports("DATASOURCE") and lyr.getSelectionSet()): continue
                f_names = {f.name.lower(): f.name for f in arcpy.ListFields(lyr.dataSource)}
                if "nodeid" not in f_names or "stationorgageid" not in f_names: continue
                oid_fld = arcpy.Describe(lyr).OIDFieldName
                sql = f"{oid_fld} IN ({','.join(str(o) for o in lyr.getSelectionSet())})"
                for nid, sv in arcpy.da.SearchCursor(lyr.dataSource, [f_names["nodeid"], f_names["stationorgageid"]], sql):
                    if str(nid).upper().startswith("RES"): stn = str(sv).strip(); break
                if stn: break
            if not stn or not basin_id: return []
            stn = {"11669": "13057950"}.get(stn, stn)
            bj = _json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), basin_id, "basin.json"), encoding="utf-8-sig"))
            mp = bj.get("ReservoirAccountTiers") or {}
            tiers = [str(t) for t in (mp.get(stn) or [r.get("PriorityTier") for r in bj.get("Reservoirs", []) if str(r.get("StationId")) == stn])]
            names = bj.get("StationNames", {})
            acc = []
            for sp in bj.get("Spaceholders", []):
                for t, cap in (sp.get("TierCapacitiesAf") or {}).items():
                    if t in tiers and cap:
                        acc.append((cap, f"{sp['Name']}__T{t} - {names.get(str(sp['StationId']), '')} ({cap:,.0f} AF)"))
            return [a for _, a in sorted(acc, reverse=True)]
        except Exception:
            return []

    def updateParameters(self, parameters):
        if len(parameters) > 1:
            lst = ["All accounts"] + self._reservoir_accounts()
            parameters[1].filter.list = lst
            if parameters[1].value not in lst: parameters[1].value = "All accounts"
        return

    def execute(self, parameters, messages):
        res_mode = (parameters[0].valueAsText or "Reservoir contents") if parameters else "Reservoir contents"
        _acct_val = (parameters[1].valueAsText or "").strip() if len(parameters) > 1 else ""
        acct_filter = "" if (not _acct_val or _acct_val.startswith("All")) else _acct_val.split(" - ")[0].strip().upper()   # an exact account name
        max_accts = int(parameters[2].value or 10) if len(parameters) > 2 and parameters[2].value else 10
        m = arcpy.mp.ArcGISProject("CURRENT").activeMap
        if m is None:
            arcpy.AddError("No active map found.")
            return

        sel_nodes, sel_edges = [], []
        # Check all feature layers with an active selection, prioritizing node layers
        cand_layers = [l for l in m.listLayers() if l.isFeatureLayer and l.supports("DATASOURCE") and l.getSelectionSet()]
        cand_layers.sort(key=lambda l: 0 if "node" in l.name.lower() or "node" in l.dataSource.lower() else 1)
        for lyr in cand_layers:
            oids = lyr.getSelectionSet()
            f_names = {f.name.lower(): f.name for f in arcpy.ListFields(lyr.dataSource)}
            if "nodeid" not in f_names:
                if "edgeid" in f_names:
                    oid_fld = arcpy.Describe(lyr).OIDFieldName
                    oid_sql = f"{oid_fld} IN ({','.join(str(o) for o in oids)})"
                    r_cols = [f_names["edgeid"], f_names.get("reachname", f_names["edgeid"])]
                    for row in arcpy.da.SearchCursor(lyr.dataSource, r_cols, oid_sql):
                        if row[0]: sel_edges.append((str(row[0]), str(row[1] or row[0])))
                    if sel_edges: arcpy.AddMessage(f"Read {len(sel_edges)} selected reach(es) from layer '{lyr.name}'")
                continue
            oid_fld = arcpy.Describe(lyr).OIDFieldName
            oid_sql = f"{oid_fld} IN ({','.join(str(o) for o in oids)})"
            stn_f = f_names.get("stationorgageid")
            read_cols = [f_names["nodeid"], f_names.get("nodename", f_names["nodeid"]), f_names.get("nodesubtype", f_names["nodeid"])] + ([stn_f] if stn_f else [])
            for row in arcpy.da.SearchCursor(lyr.dataSource, read_cols, oid_sql):
                if row[0]:
                    sel_nodes.append((str(row[0]), str(row[1] or row[0]), row[2], str(row[3]).strip() if (stn_f and row[3]) else ""))
            if sel_nodes:
                arcpy.AddMessage(f"Read {len(sel_nodes)} selected node(s) from layer '{lyr.name}' (OIDs={sorted(oids)})")
        if not sel_nodes and not sel_edges:
            arcpy.AddWarning("No node selected in AccountingNodes. Clearing filter.")
            for tbl in m.listTables():
                if tbl.name.lower().startswith(("stationdaily_", "edgedaily_")):
                    if hasattr(tbl, "updateDefinitionQueries"):
                        tbl.updateDefinitionQueries([])
                    tbl.definitionQuery = ""
            return

        toks = []
        for nid, _, _, sv in sel_nodes:
            toks.extend([nid] + (["GAGE_13077000", "13077000"] if nid == "WRA_10990" else []) + ([sv, f"GAGE_{sv}", f"DIV_{sv}"] if sv else []))
        node_ids = list(dict.fromkeys(toks))
        title_str = ", ".join(f"{nm} ({nid})" for nid, nm, _, _ in sel_nodes[:3])
        if len(sel_nodes) > 3:
            title_str += f" (+{len(sel_nodes) - 3} more)"
        sql = "NodeId IN (" + ",".join(f"'{nid}'" for nid in node_ids) + ")"

        # Pick appropriate Y-axis fields: StreamflowAf for gages (Subtype 6), Diversion fields for canals (Subtype 3)
        is_gage = all(sub == 6 or nid == "WRA_10990" or any(t.startswith("GAGE_") for t in node_ids) for nid, _, sub, _ in sel_nodes)
        y_fields = ["StreamflowAf"] if is_gage else ["MeasuredDiversionAf", "NaturalFlowAllocAf", "StorageDrawAf"]

        updated = 0
        for tbl in m.listTables():
            if tbl.name.lower().startswith("stationdaily_"):
                tf_map = {f.name.lower(): f.type for f in arcpy.ListFields(tbl.dataSource)}
                in_csv = ",".join(f"\x27{x}\x27" for x in node_ids)
                num_ids = [x for x in node_ids if x.isdigit()]
                if "stationorgageid" in tf_map and tf_map["stationorgageid"] in ("Integer", "SmallInteger", "BigInteger") and num_ids:
                    sql = f"(NodeId IN ({in_csv}) OR StationOrGageId IN ({','.join(num_ids)}))"
                elif "stationorgageid" in tf_map and tf_map["stationorgageid"] == "String":
                    sql = f"(NodeId IN ({in_csv}) OR StationOrGageId IN ({in_csv}))"
                else:
                    sql = f"NodeId IN ({in_csv})"
                if hasattr(tbl, "updateDefinitionQueries"):
                    tbl.updateDefinitionQueries([{"name": "SelectedNode", "sql": sql, "isActive": True}])
                tbl.definitionQuery = sql

                # Update existing chart CIM definition directly so ArcGIS Pro redraws the title immediately
                try:
                    existing_charts = tbl.listCharts() if hasattr(tbl, "listCharts") else []
                    targets = existing_charts if existing_charts else [arcpy.Chart(f"NodeChart_{tbl.name}")]
                    for ch in targets:
                        if not existing_charts:
                            ch.type = "line"
                            ch.xAxis.field = "ChartDate"
                            ch.xAxis.title = "Date"
                            ch.yAxis.title = "Daily Volume (AF/day)"
                            ch.line.aggregation = "MEAN"
                            ch.line.timeIntervalSize = 1
                            ch.line.timeIntervalUnits = "DAYS"
                        ch.title = title_str
                        ch.yAxis.field = y_fields
                        ch.definitionQuery = sql
                        if not existing_charts:
                            ch.addToLayer(tbl)
                        try:
                            cim = ch.getDefinition("V3")
                            if hasattr(cim, "title") and cim.title is not None:
                                cim.title.text = title_str
                                if hasattr(cim.title, "visible"):
                                    cim.title.visible = True
                            ch.setDefinition(cim)
                        except Exception:
                            pass
                except Exception as ex:
                    arcpy.AddWarning(f"Chart update note ({ex})")
                updated += 1
                arcpy.AddMessage(f"Updated chart '{title_str}' on {tbl.name}")

        # Render non-blocking multi-panel PNG with Agg backend and open in default Windows viewer
        try:
            import matplotlib, datetime as _dt
            matplotlib.use("Agg")
            import matplotlib.pyplot as plt
            stn_tbl_obj = next((t for t in m.listTables() if t.name.lower().startswith("stationdaily_")), None)
            stor_tbl_obj = next((t for t in m.listTables() if t.name.lower().startswith("storagedaily_")), None)
            resv_tbl_obj = next((t for t in m.listTables() if t.name.lower().startswith("reservoirdaily_")), None)
            edge_tbl_obj = next((t for t in m.listTables() if t.name.lower().startswith("edgedaily_")), None)
            if True:
                dedup_nodes, seen_n = [], set()
                for nid, nm, sub, sv in sel_nodes:
                    if nid not in seen_n:
                        seen_n.add(nid)
                        dedup_nodes.append((nid, nm, int(sub or 3), sv))
                for eid, rnm in sel_edges:
                    if eid not in seen_n:
                        seen_n.add(eid)
                        dedup_nodes.append((eid, f"Reach: {rnm}", 100, ""))
                n_sub = len(dedup_nodes)
                fig, axes = plt.subplots(n_sub, 1, figsize=(10.5, max(4.2, 2.7 * n_sub)), dpi=130, sharex=True)
                if n_sub == 1:
                    axes = [axes]
                plotted_any = False
                for ax, (nid, nm, sub, sv) in zip(axes, dedup_nodes):
                    if sub == 2:
                        # reservoir: its contents, its storage account (all accounts held in it) or the user accounts in it
                        any_tbl = stor_tbl_obj or resv_tbl_obj or stn_tbl_obj
                        basin_id = any_tbl.name.split("_", 1)[1] if any_tbl is not None and "_" in any_tbl.name else ""
                        def _res_rows(stn_txt):
                            """(date, contents, account total, natural accrual) for a reservoir: the ReservoirDaily table, else the run's CSV
                            (written also by Live Plot Only runs, which do not save .gdb tables)."""
                            out_rows = []
                            if resv_tbl_obj is not None:
                                rf_low = {f.name.lower(): f.name for f in arcpy.ListFields(resv_tbl_obj.dataSource)}
                                rdt = rf_low.get("chartdate") or rf_low.get("simdate")
                                for r in arcpy.da.SearchCursor(resv_tbl_obj.dataSource, [rdt, "ContentsAf", "AccountTotalAf", "NaturalAccrualAf"], f"ReservoirStn = {int(stn_txt)}"):
                                    if r[0]:
                                        dv = r[0] if isinstance(r[0], (_dt.date, _dt.datetime)) else _dt.date.fromisoformat(str(r[0])[:10])
                                        out_rows.append((dv, float(r[1] or 0), float(r[2] or 0), float(r[3] or 0)))
                            if not out_rows:
                                cpath = os.path.join(os.path.dirname(os.path.abspath(__file__)), "gis_export", f"{basin_id}_reservoir_timeseries.csv")
                                if os.path.exists(cpath):
                                    with open(cpath, encoding="utf-8-sig") as _cf:
                                        for r in csv.DictReader(_cf):
                                            if r.get("ReservoirStn") == stn_txt:
                                                out_rows.append((_dt.date.fromisoformat(r["SimDate"][:10]), float(r["ContentsAf"] or 0), float(r["AccountTotalAf"] or 0), float(r["NaturalAccrualAf"] or 0)))
                                    if out_rows: arcpy.AddMessage(f"Reservoir data read from {os.path.basename(cpath)} (last run; no ReservoirDaily table).")
                            out_rows.sort()
                            return out_rows
                        tiers, res_name = [], nm
                        alias = {"11669": "13057950"}   # Ririe Lake node carries an IDWR network number; the reservoir record is 13057950
                        rs = str(alias.get(sv, sv))
                        try:
                            import json as _json
                            bj = _json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), basin_id, "basin.json"), encoding="utf-8-sig"))
                            mp = bj.get("ReservoirAccountTiers") or {}
                            tiers = list(mp.get(rs) or ([] if any(not k.startswith("_") for k in mp) else [r.get("PriorityTier") for r in bj.get("Reservoirs", []) if str(r.get("StationId")) == rs]))
                        except Exception as _bx:
                            arcpy.AddWarning(f"basin.json not read for {basin_id}: {_bx}")
                        if res_mode.startswith("Reservoir contents"):
                            rows_r = _res_rows(rs) if rs.isdigit() else []
                            if True:
                                if rows_r:
                                    plotted_any = True
                                    rd = [x[0] for x in rows_r]; cum, acc = [], 0.0
                                    for x in rows_r:
                                        acc += x[3]; cum.append(acc)
                                    ax.plot(rd, [x[1] for x in rows_r], color="#1a73e8", linewidth=1.6, label="Contents, measured (AF)")
                                    if any(x[2] for x in rows_r):
                                        ax.plot(rd, [x[2] for x in rows_r], color="#f9ab00", linewidth=1.2, label="Storage accounts held in it (AF)")
                                    ax.plot(rd, cum, color="#188038", linestyle="--", linewidth=1.1, label="Natural flow accrued, cumulative (AF)")
                                    ax.legend(loc="upper left", fontsize=8)
                                    nm = f"{nm}: contents"
                                else:
                                    arcpy.AddWarning(f"No reservoir data for {rs}: run tool 1 once (the run writes {basin_id}_reservoir_timeseries.csv).")
                        elif not res_mode.startswith("User") and not acct_filter and rs.isdigit() and _res_rows(rs):
                            rows_r = _res_rows(rs); plotted_any = True
                            ax.plot([x[0] for x in rows_r], [x[2] for x in rows_r], color="#1a73e8", linewidth=1.5, label="Reservoir storage account: all accounts held in it (AF)")
                            ax.legend(loc="upper right", fontsize=8)
                            nm = f"{nm}: reservoir storage account (account columns T{','.join(str(t) for t in tiers)})"
                        elif not tiers:
                            arcpy.AddWarning(f"No storage accounts known for {nm} ({sv}).")
                        else:
                            sfxs = tuple(f"__T{t}" for t in tiers); tier = ",".join(str(t) for t in tiers)
                            by_acct = {}
                            if stor_tbl_obj is not None:
                                sdt = {f.name.lower(): f.name for f in arcpy.ListFields(stor_tbl_obj.dataSource)}
                                sdt = sdt.get("chartdate") or sdt.get("simdate")
                                for r in arcpy.da.SearchCursor(stor_tbl_obj.dataSource, [sdt, "AccountName", "BalanceAf"], " OR ".join(f"AccountName LIKE '%T{t}'" for t in tiers)):
                                    if not r[0] or not r[1] or not str(r[1]).endswith(sfxs): continue
                                    dv = r[0] if isinstance(r[0], (_dt.date, _dt.datetime)) else _dt.date.fromisoformat(str(r[0])[:10])
                                    by_acct.setdefault(str(r[1]), {})[dv] = r[2] or 0.0
                            if not any(b for v in by_acct.values() for b in v.values()):
                                # no table, or a stale all-zero table: the last run's storage CSV (Live Plot Only runs write the watched reservoir's accounts)
                                cpath = os.path.join(os.path.dirname(os.path.abspath(__file__)), "gis_export", f"{basin_id}_storage_timeseries.csv")
                                csv_acct = {}
                                if os.path.exists(cpath):
                                    with open(cpath, encoding="utf-8-sig") as _cf:
                                        for r in csv.DictReader(_cf):
                                            a = r.get("AccountName", "")
                                            if a.endswith(sfxs):
                                                csv_acct.setdefault(a, {})[_dt.date.fromisoformat(r["SimDate"][:10])] = float(r["BalanceAf"] or 0)
                                if any(b for v in csv_acct.values() for b in v.values()):
                                    by_acct = csv_acct
                                    arcpy.AddMessage(f"Account balances read from {os.path.basename(cpath)} (last run)" + (f"; {stor_tbl_obj.name} balances are all 0 (old load)" if stor_tbl_obj is not None else "") + ".")
                                elif by_acct or stor_tbl_obj is not None:
                                    arcpy.AddWarning(f"No account balances for {nm}: {stor_tbl_obj.name if stor_tbl_obj else 'StorageDaily'} is all 0 and the last run's CSV has none. Rerun tool 1 with this reservoir selected (Live Plot Only is fine) or with Live Plot Only off.")
                                    by_acct = {}
                            if acct_filter:
                                by_acct = {a: v for a, v in by_acct.items() if a.upper() == acct_filter}
                            if by_acct:
                                plotted_any = True
                                s_dates = sorted({d for v in by_acct.values() for d in v})
                                if res_mode.startswith("User"):
                                    ranked = sorted(by_acct, key=lambda a: -max(by_acct[a].values()))
                                    top, rest = ranked[:max_accts], ranked[max_accts:]
                                    series = [[by_acct[a].get(d, 0.0) for d in s_dates] for a in top]
                                    labels = [a for a in top]
                                    if rest:
                                        series.append([sum(by_acct[a].get(d, 0.0) for a in rest) for d in s_dates]); labels.append(f"{len(rest)} other accounts")
                                    cmap = plt.get_cmap("tab20")
                                    ax.stackplot(s_dates, *series, labels=labels, colors=[cmap(i % 20) for i in range(len(series))], alpha=0.9)
                                    ax.legend(loc="upper left", fontsize=7, ncol=2)
                                    res_name = f"{nm}: user storage accounts (account columns T{tier})"
                                else:
                                    tot = [sum(v.get(d, 0.0) for v in by_acct.values()) for d in s_dates]
                                    ax.plot(s_dates, tot, color="#1a73e8", linewidth=1.5, label=f"Reservoir storage account: {len(by_acct)} accounts (AF)")
                                    ax.legend(loc="upper right", fontsize=8)
                                    res_name = f"{nm}: " + (f"account {acct_filter}" if acct_filter else f"reservoir storage account (account columns T{tier})")
                                nm = res_name
                            else:
                                arcpy.AddWarning(f"No storage accounts ending in {sfxs}" + (f" matching '{acct_filter}'" if acct_filter else "") + f" in {stor_tbl_obj.name}.")
                        ax.set_ylabel("Storage (AF)", color="#1a73e8")
                    elif sub == 100 and edge_tbl_obj:
                        ef_low = {f.name.lower(): f.name for f in arcpy.ListFields(edge_tbl_obj.dataSource)}
                        edt = ef_low.get("chartdate") or ef_low.get("simdate")
                        if edt:
                            erows = []
                            for r in arcpy.da.SearchCursor(edge_tbl_obj.dataSource, [edt, "NaturalFlowRoutedAf", "NaturalFlowLossAf", "StoredFlowLossAf"], f"EdgeId = \x27{nid}\x27"):
                                if not r[0]: continue
                                dv = r[0] if isinstance(r[0], (_dt.date, _dt.datetime)) else _dt.date.fromisoformat(str(r[0])[:10])
                                erows.append((dv, r[1] or 0.0, r[2] or 0.0, r[3] or 0.0))
                            erows.sort(key=lambda r: r[0])
                            if erows:
                                plotted_any = True
                                edates = [r[0] for r in erows]
                                ax.plot(edates, [r[1] for r in erows], color="#1a73e8", linewidth=1.2, label="Routed Natural Flow (AF/d)")
                                ax.plot(edates, [r[2] for r in erows], color="#d93025", linestyle="--", linewidth=0.9, label="Natural Flow Loss (AF/d)")
                                ax.plot(edates, [r[3] for r in erows], color="#f9ab00", linestyle=":", linewidth=1.0, label="Stored Flow Loss (AF/d)")
                                ax.legend(loc="upper right", fontsize=8)
                        ax.set_ylabel("AF / day")
                    elif stn_tbl_obj:
                        tf_low = {f.name.lower(): f.name for f in arcpy.ListFields(stn_tbl_obj.dataSource)}
                        tf_typ = {f.name.lower(): f.type for f in arcpy.ListFields(stn_tbl_obj.dataSource)}
                        tdt = tf_low.get("chartdate") or tf_low.get("simdate")
                        if tdt:
                            read_flds = [tdt, "MeasuredDiversionAf", "NaturalFlowAllocAf", "StorageDrawAf", "StreamflowAf"]
                            norm_rows = []
                            ntoks = list(dict.fromkeys([nid] + (["GAGE_13077000", "13077000"] if nid == "WRA_10990" else []) + ([sv, f"GAGE_{sv}", f"DIV_{sv}"] if sv else [])))
                            nin = ",".join(f"\x27{x}\x27" for x in ntoks)
                            nnum = [x for x in ntoks if x.isdigit()]
                            if "stationorgageid" in tf_typ and tf_typ["stationorgageid"] in ("Integer", "SmallInteger", "BigInteger") and nnum:
                                nw = f"(NodeId IN ({nin}) OR StationOrGageId IN ({','.join(nnum)}))"
                            elif "stationorgageid" in tf_typ and tf_typ["stationorgageid"] == "String":
                                nw = f"(NodeId IN ({nin}) OR StationOrGageId IN ({nin}))"
                            else:
                                nw = f"NodeId IN ({nin})"
                            for r in arcpy.da.SearchCursor(stn_tbl_obj.dataSource, read_flds, nw):
                                if not r[0]: continue
                                dv = r[0] if isinstance(r[0], (_dt.date, _dt.datetime)) else _dt.date.fromisoformat(str(r[0])[:10])
                                norm_rows.append((dv, r[1] or 0.0, r[2] or 0.0, r[3] or 0.0, r[4] or 0.0))
                            by_dt = {}
                            for dv, c1, c2, c3, c4 in norm_rows:
                                if dv in by_dt:
                                    p1, p2, p3, p4 = by_dt[dv]
                                    by_dt[dv] = (max(p1, c1), max(p2, c2), max(p3, c3), max(p4, c4))
                                else:
                                    by_dt[dv] = (c1, c2, c3, c4)
                            norm_rows = [(dv, *vals) for dv, vals in sorted(by_dt.items())]
                            if norm_rows:
                                plotted_any = True
                                dates = [r[0] for r in norm_rows]
                                if sub == 6:
                                    ax.plot(dates, [r[4] for r in norm_rows], color="#1a73e8", linewidth=1.2, label="Streamflow (AF/day)")
                                else:
                                    ax.stackplot(dates, [r[2] for r in norm_rows], [r[3] for r in norm_rows], labels=["Natural Flow Alloc (AF)", "Storage Draw (AF)"], colors=["#1a73e8", "#f9ab00"], alpha=0.85)
                                    ax.plot(dates, [r[1] for r in norm_rows], color="#202124", linestyle="--", linewidth=1.0, label="Measured Diversion (AF)")
                                ax.legend(loc="upper right", fontsize=8)
                        ax.set_ylabel("AF / day")
                    ax.set_title(f"{nm} ({nid})", fontweight="bold", fontsize=11)
                    ax.grid(True, linestyle=":", alpha=0.5)
                if plotted_any:
                    plt.tight_layout()
                    out_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), "gis_export")
                    os.makedirs(out_dir, exist_ok=True)
                    png_path = os.path.join(out_dir, "_active_node_chart.png")
                    fig.savefig(png_path)
                    os.startfile(png_path)
                plt.close(fig)
        except Exception as _pex:
            arcpy.AddWarning(f"Chart image note: {_pex}")
        if sel_edges:
            e_in = ",".join(f"\x27{eid}\x27" for eid, _ in sel_edges)
            esql = f"EdgeId IN ({e_in})"
            for tbl in m.listTables():
                if tbl.name.lower().startswith("edgedaily_"):
                    if hasattr(tbl, "updateDefinitionQueries"): tbl.updateDefinitionQueries([{"name": "SelectedReach", "sql": esql, "isActive": True}])
                    tbl.definitionQuery = esql; updated += 1
        if updated == 0:
            arcpy.AddWarning("No StationDaily_* or EdgeDaily_* standalone table found in Contents.")

class PlotBasinMassBalance(object):
    def __init__(self):
        self.label = "9. Plot Basin Mass Balance Chart (Daily & Water-Year)"
        self.description = "Renders a 3-panel Basin Mass Balance chart (daily components, closure residual, and water-year summary bars) and opens it immediately."
        self.canRunInBackground = False

    def getParameterInfo(self):
        p_gdb = arcpy.Parameter(displayName="Accounting File Geodatabase", name="gdb_path", datatype="DEWorkspace", parameterType="Required", direction="Input")
        p_gdb.value = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting_WRA.gdb"
        p_basin = arcpy.Parameter(displayName="Basin ID", name="basin_id", datatype="GPString", parameterType="Required", direction="Input")
        p_basin.filter.type = "ValueList"
        p_basin.filter.list = ["boise_wd63", "payette_wd65", "snake_wd01", "bear_wd11", "biglost_wd34"]
        p_basin.value = "boise_wd63"
        p_swy = arcpy.Parameter(displayName="Start Water Year (Optional)", name="start_wy", datatype="GPLong", parameterType="Optional", direction="Input")
        p_ewy = arcpy.Parameter(displayName="End Water Year (Optional)", name="end_wy", datatype="GPLong", parameterType="Optional", direction="Input")
        return _apply_active_context([p_gdb, p_basin, p_swy, p_ewy])

    def execute(self, parameters, messages):
        basin_id = (parameters[1].valueAsText or "boise_wd63").strip()
        start_wy = int(parameters[2].value) if (len(parameters) > 2 and parameters[2].value is not None) else 0
        end_wy = int(parameters[3].value) if (len(parameters) > 3 and parameters[3].value is not None) else 0
        base_dir = os.path.dirname(os.path.abspath(__file__))
        gis_dir = os.path.join(base_dir, "gis_export")
        script_py = os.path.join(base_dir, "mass_balance_chart.py")
        mb_csv = os.path.join(gis_dir, f"{basin_id}_mass_balance_timeseries.csv")
        if not os.path.exists(mb_csv):
            arcpy.AddError(f"Missing {mb_csv}. Run Tool #1 first.")
            return
        png_out = os.path.join(gis_dir, f"{basin_id}_mass_balance_closure.png")
        ns = {"__name__": "__main__"}
        import sys
        old_argv = sys.argv
        try:
            sys.argv = [script_py, "--basin", basin_id, "--gis-dir", gis_dir, "--save-png", png_out, "--no-gui"]
            if start_wy > 0: sys.argv.extend(["--start-wy", str(start_wy)])
            if end_wy > 0: sys.argv.extend(["--end-wy", str(end_wy)])
            with open(script_py, "r", encoding="utf-8", errors="replace") as sf:
                exec(compile(sf.read(), script_py, "exec"), ns)
        finally:
            sys.argv = old_argv
        if os.path.exists(png_out):
            os.startfile(png_out)
            arcpy.AddMessage(f"Saved and opened Basin Mass Balance chart -> {png_out}")
