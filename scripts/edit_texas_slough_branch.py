"""UpperSnake.gdb (user, 2026-12-17): Texas Slough (DIV_9680 -> Texas & Liberty 13038434 -> Reid 13038431 -> sink WRA_14820) is a branch off
the Snake, not a river fork: WRA_E_250, WRA_E_251, WRA_E_252 retyped BranchDiversionChannel (3).
    python scripts/edit_texas_slough_branch.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; IDS = ("WRA_E_250", "WRA_E_251", "WRA_E_252")
with arcpy.da.SearchCursor(GDB + "/AccountingReaches", ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype"], f"EdgeId IN {IDS}") as c: print(list(c))
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(GDB + "/AccountingReaches", ["EdgeId", "ReachSubtype"], f"EdgeId IN {IDS}") as c:
        for r in c: c.updateRow([r[0], 3])
print("written")
