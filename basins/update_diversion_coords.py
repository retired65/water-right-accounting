import argparse
import csv
import os
import arcpy


def main():
    base_dir = os.path.dirname(os.path.abspath(__file__))
    default_csv = os.path.join(base_dir, "IDWR_Diversion_Sites.csv")
    default_gdb = os.path.join(base_dir, "IdwrWaterAccounting.gdb")

    parser = argparse.ArgumentParser(
        description="Update AccountingNodes coordinates from IDWR_Diversion_Sites.csv."
    )
    parser.add_argument("--csv", default=default_csv, help="Path to IDWR_Diversion_Sites.csv")
    parser.add_argument("--gdb", default=default_gdb, help="Path to IdwrWaterAccounting.gdb")
    parser.add_argument(
        "--skip-basins",
        default="",
        help="Comma-separated BasinIds to skip (default: snake_wd01 to preserve imported NHD traces; pass '' to update all).",
    )
    args = parser.parse_args()

    skip_basins = {b.strip() for b in args.skip_basins.split(",") if b.strip()}
    nodes_fc = os.path.join(args.gdb, "AccountingNodes")
    edges_fc = os.path.join(args.gdb, "AccountingReaches")

    wgs84 = arcpy.SpatialReference(4326)
    target_sr = arcpy.Describe(nodes_fc).spatialReference

    # 1. Load official HydrologyID -> (Projected Point, DiversionName, Inactive, Lon, Lat)
    sites = {}
    with open(args.csv, "r", encoding="utf-8-sig", newline="") as fp:
        reader = csv.DictReader(fp)
        for row in reader:
            hid_raw = (row.get("HydrologyID") or "").strip()
            lon_raw = (row.get("Longitude") or "").strip()
            lat_raw = (row.get("Latitude") or "").strip()
            if not (hid_raw.isdigit() and lon_raw and lat_raw):
                continue
            try:
                hid = int(hid_raw)
                lon = float(lon_raw)
                lat = float(lat_raw)
            except ValueError:
                continue
            if not (-118.0 <= lon <= -110.5 and 41.5 <= lat <= 49.5):
                continue

            inactive = (row.get("Inactive") or "0").strip() == "1"
            name = (row.get("DiversionName") or "").strip()
            # Prefer active records if duplicate HydrologyIDs exist
            if hid in sites and not sites[hid][2] and inactive:
                continue

            pt_proj = arcpy.PointGeometry(arcpy.Point(lon, lat), wgs84).projectAs(target_sr).firstPoint
            sites[hid] = (pt_proj, name, inactive, lon, lat)

    print(f"Loaded {len(sites)} valid Idaho spatial sites from {os.path.basename(args.csv)}.")
    if skip_basins:
        print(f"Skipping basins: {', '.join(sorted(skip_basins))}")

    # 2. Update AccountingNodes coordinates
    flds = {f.name for f in arcpy.ListFields(nodes_fc)}
    has_lonlat = {"LonX", "LatY"}.issubset(flds)
    upd_cols = ["NodeId", "BasinId", "StationOrGageId", "NodeName", "SHAPE@XY"] + (
        ["LonX", "LatY"] if has_lonlat else []
    )

    updated_by_basin = {}
    new_xy_by_node = {}
    with arcpy.da.UpdateCursor(nodes_fc, upd_cols) as cur:
        for row in cur:
            nid, b_id, sid, nm = row[0], row[1], row[2], row[3]
            if b_id in skip_basins or sid is None:
                continue
            try:
                sid_int = int(sid)
            except (ValueError, TypeError):
                continue
            if sid_int <= 0 or sid_int not in sites:
                continue

            pt_proj, div_name, _, lon, lat = sites[sid_int]
            row[4] = (pt_proj.X, pt_proj.Y)
            if has_lonlat:
                row[5], row[6] = lon, lat
            if (
                div_name
                and not div_name.isdigit()
                and nm
                and ("USER_" in nm or nm.startswith("Diversion_") or nm.startswith("Gage_"))
            ):
                row[3] = f"{div_name} ({sid_int})"

            cur.updateRow(row)
            updated_by_basin[b_id] = updated_by_basin.get(b_id, 0) + 1
            new_xy_by_node[nid] = (pt_proj.X, pt_proj.Y)

    for b_id, cnt in sorted(updated_by_basin.items()):
        print(f"  {b_id}: updated coordinates for {cnt} nodes.")

    # 3. Refresh schematic reach endpoint vertices where a connected node moved (before NHD trace)
    all_xy = {nid: xy for nid, xy in arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"])}
    edge_updates = 0
    with arcpy.da.UpdateCursor(edges_fc, ["FromNodeId", "ToNodeId", "SHAPE@"]) as cur:
        for f_id, t_id, _ in cur:
            if (f_id in new_xy_by_node or t_id in new_xy_by_node) and f_id in all_xy and t_id in all_xy:
                p1, p2 = all_xy[f_id], all_xy[t_id]
                new_line = arcpy.Polyline(arcpy.Array([arcpy.Point(*p1), arcpy.Point(*p2)]), target_sr)
                cur.updateRow([f_id, t_id, new_line])
                edge_updates += 1

    print(f"Updated {edge_updates} connected AccountingReaches geometries to match new node locations.")


if __name__ == "__main__":
    main()
