import arcpy

gdb = r"C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting.gdb"
nodes_fc = f"{gdb}\\AccountingNodes"
edges_fc = f"{gdb}\\AccountingReaches"
basin_filter = "BasinId = 'snake_wd01'"

# 1. Repair any null polyline geometries on AccountingReaches from AccountingNodes endpoints
sr = arcpy.Describe(nodes_fc).spatialReference
coords = {}
with arcpy.da.SearchCursor(nodes_fc, ["NodeId", "SHAPE@XY"]) as cur:
    for nid, xy in cur:
        if xy and xy[0] is not None and xy[1] is not None:
            coords[nid] = arcpy.Point(xy[0], xy[1])

repaired = 0
with arcpy.da.UpdateCursor(edges_fc, ["FromNodeId", "ToNodeId", "SHAPE@"]) as cur:
    for f_id, t_id, geom in cur:
        if geom is None and f_id in coords and t_id in coords:
            cur.updateRow([f_id, t_id, arcpy.Polyline(arcpy.Array([coords[f_id], coords[t_id]]), sr)])
            repaired += 1
print(f"Repaired {repaired} AccountingReaches polyline geometries.")

# 2. Style active map layers in ArcGIS Pro (when run inside ArcGIS Pro Python Window)
try:
    aprx = arcpy.mp.ArcGISProject("CURRENT")
    m = aprx.activeMap
    if m is not None:
        node_colors = {
            1:,   # HeadwaterInflow - Green
            2:,   # Reservoir - Blue
            3:,   # Diversion - Orange
            4:,   # ReturnFlowInflow - Teal
            5:,  # Confluence - Gray
            6:,   # StreamGage - Purple
        }
        reach_colors = {
            1:,    # MainstemReach - Deep Blue
            2:,     # TributaryReach - Forest Green
            3:,    # BranchDiversionChannel - Amber
            4:,    # ReturnFlowPath - Cyan
        }
        for lyr in m.listLayers():
            if not lyr.supports("DATASOURCE"):
                continue
            ds = lyr.dataSource
            if ds.endswith("AccountingNodes"):
                lyr.definitionQuery = basin_filter
                sym = lyr.symbology
                if hasattr(sym, "updateRenderer"):
                    sym.updateRenderer("UniqueValueRenderer")
                    sym.renderer.fields = ["NodeSubtype"]
                    for grp in sym.renderer.groups:
                        for item in grp.items:
                            code = int(item.values[0][0])
                            if code in node_colors:
                                item.symbol.color = {"RGB": node_colors[code]}
                                item.symbol.size = 11 if code == 2 else 8
                    lyr.symbology = sym
                lyr.showLabels = True
            elif ds.endswith("AccountingReaches"):
                lyr.definitionQuery = basin_filter
                sym = lyr.symbology
                if hasattr(sym, "updateRenderer"):
                    sym.updateRenderer("UniqueValueRenderer")
                    sym.renderer.fields = ["ReachSubtype"]
                    for grp in sym.renderer.groups:
                        for item in grp.items:
                            code = int(item.values[0][0])
                            if code in reach_colors:
                                item.symbol.color = {"RGB": reach_colors[code]}
                                item.symbol.width = 2.5 if code == 1 else 1.5
                    lyr.symbology = sym
        print("Applied Snake River (snake_wd01) definition query and subtype symbology to active map.")
except Exception as ex:
    print(f"Map styling skipped (run inside ArcGIS Pro Python Window to style active map): {ex}")
