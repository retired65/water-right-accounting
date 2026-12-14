"""Run Tool #4 (Validate Edited Accounting Network Topology) of basins/IdwrWaterAccounting.pyt without ArcGIS Pro, on the GIS export
CSVs (basins/gis_export/<basin>_nodes.csv / _edges.csv) through a minimal stand-in for arcpy. Map selection is skipped.
"""
import csv, sys, types, os

if len(sys.argv) < 4:
    sys.exit("usage: python check_network_offline.py <repo_root> <basin_id> <legacy_data_dir> [water_year]")
repo, basin, data_dir, year = sys.argv[1], sys.argv[2], sys.argv[3], (int(sys.argv[4]) if len(sys.argv) > 4 else None)
gis = os.path.join(repo, "basins", "gis_export")
nodes = list(csv.DictReader(open(os.path.join(gis, f"{basin}_nodes.csv"), encoding="utf-8-sig")))
edges = list(csv.DictReader(open(os.path.join(gis, f"{basin}_edges.csv"), encoding="utf-8-sig")))

arcpy = types.ModuleType("arcpy")
class Field:
    def __init__(self, n): self.name = n
def ListFields(fc):
    cols = ["NodeId", "NodeName", "NodeSubtype", "ReachIndex", "StationOrGageId", "IsOutlet"] if fc.endswith("AccountingNodes") else ["EdgeId", "FromNodeId", "ToNodeId", "ReachSubtype"]
    return [Field(c) for c in cols]
def num(v):
    try: return int(float(v))
    except Exception: return None
class SearchCursor:
    def __init__(self, fc, cols, where=None):
        rows = []
        if fc.endswith("AccountingNodes"):
            for r in nodes:
                d = {"NodeId": r["NodeId"], "NodeName": r["NodeName"], "NodeSubtype": num(r["NodeSubtype"]), "ReachIndex": num(r["ReachIndex"]),
                     "SHAPE@XY": (float(r["LonX"] or 0), float(r["LatY"] or 0)), "StationOrGageId": num(r["StationOrGageId"]), "IsOutlet": num(r["IsOutlet"])}
                rows.append(tuple(d[c] for c in cols))
        else:
            for r in edges:
                d = {"EdgeId": r["EdgeId"], "FromNodeId": r["FromNodeId"], "ToNodeId": r["ToNodeId"], "ReachSubtype": num(r["ReachSubtype"])}
                rows.append(tuple(d[c] for c in cols))
        self.rows = rows
    def __enter__(self): return iter(self.rows)
    def __exit__(self, *a): return False
arcpy.da = types.SimpleNamespace(SearchCursor=SearchCursor)
arcpy.ListFields = ListFields
arcpy.AddMessage = lambda m: print(m)
arcpy.AddWarning = lambda m: print("WARNING: " + m)
arcpy.AddError = lambda m: print("ERROR: " + m)
class _NoMap:
    def __init__(self, *a): raise OSError("no Pro")
arcpy.mp = types.SimpleNamespace(ArcGISProject=_NoMap)
arcpy.Exists = lambda p: False
sys.modules["arcpy"] = arcpy

src = open(os.path.join(repo, "basins", "IdwrWaterAccounting.pyt"), encoding="utf-8").read()
ns = {}
exec(compile(src, "IdwrWaterAccounting.pyt", "exec"), ns)
class P:
    def __init__(self, v): self.value = v; self.valueAsText = None if v is None else str(v)
tool = ns["ValidateAccountingNetwork"]()
tool.execute([P(r"C:\fake.gdb"), P(basin), P(False), P(True), P(data_dir), P(year)], None)
