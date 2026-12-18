"""UpperSnake.gdb (user, 2026-12-17): Sand Creek near Ucon. Sand Creek water that passes the Ucon gage (13053510) plus Keeler (13058508)
is the total diversion from Sand Creek; the rest of Sand Creek flows into the Willow Creek pool WRA_15232.
  - JCT_DIV_13058508 -> GAGE_13053510 (WRA_E_545_J13058508) retyped BranchDiversionChannel: lower Sand Creek is a branch off Sand Creek
  - new WRA_E_545_POOL: JCT_DIV_13058508 -> WRA_15232 (TributaryReach), the Sand Creek remainder into the pool
  - Bean DIV_13058512 and W&O Cooper DIV_13058514 inline on FLOODWAY_E_1 (they lie on it, 11 and 25 m below the pool)
    python scripts/edit_sand_split_willow_ditches.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
sr = arcpy.Describe(N).spatialReference
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
pos, eat, geo = {}, {}, {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"]) as c:
    for n, s in c: pos[n] = s
with arcpy.da.SearchCursor(E, ef + ["SHAPE@"]) as c:
    for r in c: eat[r[0]] = dict(zip(ef, r[:-1])); geo[r[0]] = r[-1]
if "WRA_E_545_POOL" in eat: sys.exit("already edited")
fw = geo["FLOODWAY_E_1"]
mb, db = fw.queryPointAndDistance(pos["DIV_13058512"])[1:3]; mw, dw = fw.queryPointAndDistance(pos["DIV_13058514"])[1:3]
assert mb < mw and db < 2 and dw < 2, (mb, mw, db, dw)
s1, s2, s3 = fw.segmentAlongLine(0, mb), fw.segmentAlongLine(mb, mw), fw.segmentAlongLine(mw, fw.length)
pool_line = arcpy.Polyline(arcpy.Array([pos["JCT_DIV_13058508"].firstPoint, pos["WRA_15232"].firstPoint]), sr)
print(f"FLOODWAY_E_1 split: pool -> Bean {s1.length:.0f} m, Bean -> W&O Cooper {s2.length:.0f} m, W&O Cooper -> JCT_DIV_13058530 {s3.length:.0f} m")
print(f"WRA_E_545_POOL JCT_DIV_13058508 -> WRA_15232 {pool_line.length:.0f} m; WRA_E_545_J13058508 -> branch")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "ReachSubtype", "ReachName", "SHAPE@"], "EdgeId IN ('FLOODWAY_E_1','WRA_E_545_J13058508')") as c:
        for r in c:
            if r[0] == "FLOODWAY_E_1": c.updateRow([r[0], "DIV_13058512", r[2], r[3], s1])
            else: c.updateRow([r[0], r[1], 3, "Sand Creek below the split (to the Ucon gage)", r[4]])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        f = eat["FLOODWAY_E_1"]
        c.insertRow([{**f, "EdgeId": "FLOODWAY_E_1_D13058512", "FromNodeId": "DIV_13058512", "ToNodeId": "DIV_13058514"}.get(k) for k in ef] + [s2])
        c.insertRow([{**f, "EdgeId": "FLOODWAY_E_1_D13058514", "FromNodeId": "DIV_13058514", "ToNodeId": "JCT_DIV_13058530"}.get(k) for k in ef] + [s3])
        c.insertRow([{**eat["WRA_E_545"], "EdgeId": "WRA_E_545_POOL", "FromNodeId": "JCT_DIV_13058508", "ToNodeId": "WRA_15232", "ReachName": "Sand Creek remainder into the Willow Creek pool"}.get(k) for k in ef] + [pool_line])
print("written")
