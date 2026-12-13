import os, csv, datetime as dt, arcpy

gdb_path = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting.gdb"
gis_dir  = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\gis_export"
basins   = ["snake_wd01", "boise_wd63", "payette_wd65", "bear_wd11", "biglost_wd34"]

for basin_id in basins:
    for suffix, prefix in [("storage_timeseries.csv", "StorageDaily"), ("station_timeseries.csv", "StationDaily"), ("edge_timeseries.csv", "EdgeDaily")]:
        csv_path = os.path.join(gis_dir, f"{basin_id}_{suffix}")
        if not os.path.exists(csv_path):
            continue
        tbl_name = f"{prefix}_{basin_id}"
        tbl_path = os.path.join(gdb_path, tbl_name)
        if not arcpy.Exists(tbl_path):
            arcpy.TableToTable_conversion(csv_path, gdb_path, tbl_name)
            f_map = {f.name: f.type for f in arcpy.ListFields(tbl_path)}
            f_lower = {k.lower(): k for k in f_map}
            date_src = next((f_lower[c] for c in ("simdate", "date", "date_", "obsdate", "recorddate", "datestr") if c in f_lower), None)
            if date_src and "chartdate" not in f_lower:
                arcpy.AddField_management(tbl_path, "ChartDate", "DATE")
                with arcpy.da.UpdateCursor(tbl_path, [date_src, "ChartDate"]) as uc:
                    for s, _ in uc:
                        if s:
                            uc.updateRow([s, dt.date.fromisoformat(str(s)[:10])])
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
            with open(csv_path, "r", encoding="utf-8-sig") as cf:
                rdr = csv.DictReader(cf)
                csv_cols = rdr.fieldnames or []
                ins_cols = [c for c in csv_cols if c in f_info]
                date_col = next((c for c in csv_cols if c.lower() in ("simdate", "date", "date_", "obsdate", "recorddate", "datestr")), None)
                has_chart = "ChartDate" in f_info and date_col is not None
                if has_chart:
                    ins_cols.append("ChartDate")
                with arcpy.da.InsertCursor(tbl_path, ins_cols) as ic:
                    for row in rdr:
                        vals = []
                        for c in ins_cols:
                            if c == "ChartDate":
                                vals.append(dt.date.fromisoformat(str(row[date_col])[:10]) if row.get(date_col) else None)
                            elif f_info[c] in ("Double", "Single"):
                                vals.append(float(row[c]) if row.get(c) not in (None, "") else 0.0)
                            elif f_info[c] in ("Integer", "SmallInteger"):
                                vals.append(int(float(row[c])) if row.get(c) not in (None, "") else 0)
                            else:
                                vals.append(row.get(c))
                        ic.insertRow(vals)
        cnt = int(arcpy.management.GetCount(tbl_path)[0])
        print(f"Synced {tbl_name}: {cnt:,} rows")
