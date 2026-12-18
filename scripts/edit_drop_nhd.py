"""UpperSnake.gdb (user, 2026-12-18): at the Drop, the Reservation Canal main and the Sand Creek main follow NHD; the two exchanges are short
stubs between them (name edge ids on the command line to redo only those, e.g. WRA_E_537 for the upper canal). Shapes only (connections unchanged; nodes not moved: each edge runs from its node onto the NHD line and back off).
  Reservation Canal (NHD 'Reservation Canal'): WRA_E_538 DIV_15221 -> WRA_14904, WRA_E_539 WRA_14904 -> GAGE_13065500
  Sand Creek (NHD 'Sand Creek'): WRA_E_551 DIV_14903 -> WRA_15222, WRA_E_552 WRA_15222 -> WRA_14625
  Stubs (straight): WRA_E_541 DIV_15221 -> WRA_15222 (canal into Sand Creek), WRA_E_561 DIV_14903 -> WRA_14904 (Sand Creek into the canal)
    python scripts/edit_drop_nhd.py [--write]"""
import sys, arcpy
GDB = r"D:/WRA/c4Basins/gis/UpperSnake.gdb"; N, E, NHD = GDB + "/AccountingNodes", GDB + "/AccountingReaches", GDB + "/NHDFlowline_UpperSnake"
sr = arcpy.Describe(N).spatialReference
P = {}
with arcpy.da.SearchCursor(N, ["NodeId", "SHAPE@"], "BasinId = 'snake_wd01'") as c:
    for n, s in c: P[n] = s
def chain_line(name, start_near):
    L = {}
    with arcpy.da.SearchCursor(NHD, ["OBJECTID", "SHAPE@"], f"gnis_name = '{name}'", spatial_reference=sr) as c:
        for o, s in c: L[o] = s
    lasts = {(round(s.lastPoint.X), round(s.lastPoint.Y)) for s in L.values()}
    # walk upstream from the line nearest start_near to the chain's first line, then downstream to its end (gaps up to 40 m bridged)
    cur = min(L, key=lambda o: L[o].distanceTo(start_near))
    for _ in range(200):
        f = L[cur].firstPoint
        prev = [o for o in L if o != cur and abs(L[o].lastPoint.X - f.X) < 40 and abs(L[o].lastPoint.Y - f.Y) < 40]
        if not prev: break
        cur = prev[0]
    chain = [cur]
    while True:
        t = L[chain[-1]].lastPoint
        nxt = [o for o in L if o not in chain and abs(L[o].firstPoint.X - t.X) < 40 and abs(L[o].firstPoint.Y - t.Y) < 40]
        if not nxt: break
        chain.append(nxt[0])
    return arcpy.Polyline(arcpy.Array([v for o in chain for part in L[o] for v in part]), sr), chain
canal, cchain = chain_line("Reservation Canal", P["DIV_15221"])
sand, schain = chain_line("Sand Creek", P["DIV_14903"])
def trace(line, a, b):
    ma, da = line.queryPointAndDistance(P[a])[1:3]; mb, db = line.queryPointAndDistance(P[b])[1:3]
    if mb <= ma: raise SystemExit(f"{a} is not above {b} on the line ({ma:.0f} / {mb:.0f})")
    s = line.segmentAlongLine(ma, mb)
    return arcpy.Polyline(arcpy.Array([P[a].firstPoint] + [v for part in s for v in part] + [P[b].firstPoint]), sr), da, db
straight = lambda a, b: arcpy.Polyline(arcpy.Array([P[a].firstPoint, P[b].firstPoint]), sr)
NEW = {}
only = [a for a in sys.argv[1:] if a.startswith("WRA_E_")]
for e, (ln, a, b) in {"WRA_E_537": (canal, "DIV_13060500", "DIV_15221"), "WRA_E_538": (canal, "DIV_15221", "WRA_14904"), "WRA_E_539": (canal, "WRA_14904", "GAGE_13065500"),
                      "WRA_E_551": (sand, "DIV_14903", "WRA_15222"), "WRA_E_552": (sand, "WRA_15222", "WRA_14625")}.items():
    if only and e not in only: continue
    g, da, db = trace(ln, a, b); NEW[e] = g
    print(f"  {e}: {a} -> {b} on NHD, {g.length:,.0f} m (nodes {da:.0f} / {db:.0f} m off the line)")
if not only:
    NEW["WRA_E_541"] = straight("DIV_15221", "WRA_15222"); NEW["WRA_E_561"] = straight("DIV_14903", "WRA_14904")
    for e in ("WRA_E_541", "WRA_E_561"): print(f"  {e}: stub {NEW[e].length:.0f} m")
print(f"  (NHD Reservation Canal lines {cchain}; Sand Creek {len(schain)} lines)")
if "--write" not in sys.argv: sys.exit(0)
with arcpy.da.Editor(GDB):
    with arcpy.da.UpdateCursor(E, ["EdgeId", "SHAPE@"], "EdgeId IN (" + ",".join(f"'{k}'" for k in NEW) + ")") as c:
        for r in c: c.updateRow([r[0], NEW[r[0]]])
print("written")
