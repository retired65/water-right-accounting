"""UpperSnake.gdb (user, 2026-12-18): GAGE_13064500 "Sand Creek to Reservation" (WD1 accounting station: Sand Creek inflow to the Reservation
Canal above the Drop 13065500) on the Sand Creek -> canal stub WRA_E_561 (DIV_14903 -> WRA_14904), at its middle; the stub is split:
WRA_E_561 DIV_14903 -> GAGE_13064500, WRA_E_561_G13064500 GAGE_13064500 -> WRA_14904.
    python scripts/edit_add_13064500.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E = GDB + "/AccountingNodes", GDB + "/AccountingReaches"
nf = [f.name for f in arcpy.ListFields(N) if f.name not in ("OBJECTID", "Shape")]
ef = [f.name for f in arcpy.ListFields(E) if f.name not in ("OBJECTID", "Shape", "Shape_Length")]
with arcpy.da.SearchCursor(N, nf, "NodeId = 'GAGE_13064500'") as c:
    if next(c, None): sys.exit("GAGE_13064500 exists")
with arcpy.da.SearchCursor(N, nf, "NodeId = 'GAGE_13065500'") as c: tmpl = dict(zip(nf, next(c)))
with arcpy.da.SearchCursor(E, ef + ["SHAPE@"], "EdgeId = 'WRA_E_561'") as c:
    r = next(c); att = dict(zip(ef, r[:-1])); g = r[-1]
mid = g.positionAlongLine(0.5, True).firstPoint
up, dn = g.segmentAlongLine(0, g.length / 2), g.segmentAlongLine(g.length / 2, g.length)
print(f"GAGE_13064500 at {mid.X:.0f},{mid.Y:.0f} on WRA_E_561 ({g.length:.0f} m: {up.length:.0f} + {dn.length:.0f})")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.InsertCursor(N, nf + ["SHAPE@XY"]) as c:
        c.insertRow([{**tmpl, "NodeId": "GAGE_13064500", "NodeName": "Sand Creek to Reservation", "StationOrGageId": 13064500}.get(k) for k in nf] + [(mid.X, mid.Y)])
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ToNodeId", "SHAPE@"], "EdgeId = 'WRA_E_561'") as c:
        for rr in c: c.updateRow([rr[0], "GAGE_13064500", up])
    with arcpy.da.InsertCursor(E, ef + ["SHAPE@"]) as c:
        c.insertRow([{**att, "EdgeId": "WRA_E_561_G13064500", "FromNodeId": "GAGE_13064500", "ToNodeId": "WRA_14904"}.get(k) for k in ef] + [dn])
print("written")
