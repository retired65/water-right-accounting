"""UpperSnake.gdb (user, 2026-12-18): Reservation Canal and Sand Creek at the Drop. The canal runs straight through (DIV_15221 -> WRA_14904 ->
Below Drop 13065500 -> ...), Sand Creek runs straight through to its sink (DIV_14903 -> WRA_15222 -> WRA_14625); each has an unmeasured branch
diversion to the other (WRA_E_541 canal -> Sand Creek, WRA_E_561 Sand Creek -> canal). Types and names only, nothing moves.
    python scripts/edit_drop_exchange.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; E = GDB + "/AccountingReaches"
SET = {"WRA_E_538": (3, "Reservation Canal"), "WRA_E_539": (3, "Reservation Canal"), "WRA_E_563": (3, "Reservation Canal"), "WRA_E_564": (3, "Reservation Canal"),
       "WRA_E_541": (3, "Reservation Canal to Sand Creek (branch)"), "WRA_E_561": (3, "Sand Creek to Reservation Canal (branch)"),
       "WRA_E_551": (3, "Sand Creek"), "WRA_E_552": (3, "Sand Creek")}
with arcpy.da.SearchCursor(E, ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype", "ReachName"], f"EdgeId IN {tuple(SET)}") as c:
    for r in c: print(f"  {r[0]:10} {r[1]:16} -> {r[2]:16} {r[3]} '{r[4]}'  ->  {SET[r[0]]}")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "ReachSubtype", "ReachName"], f"EdgeId IN {tuple(SET)}") as c:
        for r in c: c.updateRow([r[0], *SET[r[0]]])
print("written")
