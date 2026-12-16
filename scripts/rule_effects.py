"""Rule-effect report: switch each accounting choice off in turn (network mode), record storage use per station vs the base run."""
import json, os, shutil, subprocess, csv, sys, collections
REPO = r"C:/Users/gdnewton/Downloads/IdwrWaterAccounting"
EXE = REPO + "/src/Idwr.WaterAccounting.Cli/bin/Release/net8.0/Idwr.WaterAccounting.Cli.exe"
OUT = REPO + "/basins/reports"

def m_set(key, val):
    def f(b): b[key] = val
    return f
def m_gain_models_off(b):
    for g in b.get("ReachGainModels", []): g["Enabled"] = False
def m_res_loss_share(v):
    def f(b):
        for r in b.get("Reservoirs", []): r["ReachLossShare"] = v
    return f
def m_clear(key):
    def f(b): b[key] = []
    return f

RULES = {
    "snake_wd01": ("D:/Data/SnakeRiver", [
        ("Base (current settings)", None),
        ("Loss sharing off (WD01 practice: reach losses to natural flow)", m_set("LosingReachLossSharing", False)),
        ("Reservoirs bear no reach loss (ReachLossShare 0)", m_res_loss_share(0.0)),
        ("American Falls gain model off (measured gain)", m_gain_models_off),
        ("Eagle Rock/Enterprise spill not routed as Willow Creek flow", m_clear("CanalStreamReturns")),
        ("Fort Hall split off", m_clear("DiversionSplits")),
        ("Sand Creek 12-3 derivation off", m_clear("DiversionDerivations")),
    ]),
    "boise_wd63": ("D:/Data/BoiseRiver", [
        ("Base (current settings)", None),
        ("Flood releases option A (uncontracted only)", m_set("FloodEvacuationMode", "UncontractedOnly")),
        ("Sliding scale +100-year dating (not file order)", m_set("SlidingScaleDecreeOrder", False)),
    ]),
}

def run(basin, data, year):
    r = subprocess.run([EXE, "--dir", data, "--basin", basin, "--verify-rpt", "--year", str(year), "--use-gis-network"],
                       cwd=REPO, capture_output=True, text=True, timeout=900)
    tot = next((l.strip() for l in r.stdout.splitlines() if "TOTAL storage" in l), "?")
    stor, names = collections.Counter(), {}
    with open(f"{OUT}/{basin}_{year}_rpt_diversion_compare.csv", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            stor[row["StationId"]] += float(row["EngineStorCfs"]) * 1.9835
            names[row["StationId"]] = row["Name"]
    return tot, stor, names

rows, summary = [], []
for basin, (data, rules) in RULES.items():
    bj = f"{REPO}/basins/{basin}/basin.json"; keep = bj + ".rulefx.bak"
    shutil.copyfile(bj, keep)
    try:
        base = {}
        for label, mut in rules:
            b = json.load(open(keep, encoding="utf-8-sig"))
            if mut: mut(b)
            json.dump(b, open(bj, "w", encoding="utf-8"), indent=2)
            for year in (2010, 2011):
                tot, stor, names = run(basin, data, year)
                if mut is None: base[year] = stor
                total = sum(stor.values()); btotal = sum(base[year].values())
                summary.append((basin, label, year, round(total), round(total - btotal), tot))
                print(basin, year, label, round(total - btotal), flush=True)
                if mut is not None:
                    for st in set(stor) | set(base[year]):
                        d = stor.get(st, 0) - base[year].get(st, 0)
                        if abs(d) >= 100: rows.append((basin, label, year, st, names.get(st, ""), round(base[year].get(st, 0)), round(stor.get(st, 0)), round(d)))
    finally:
        shutil.copyfile(keep, bj); os.remove(keep)

with open(f"{OUT}/rule_effects_summary.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["Basin", "Rule switched off", "WaterYear", "EngineStorageAf", "ChangeVsBaseAf", "VsFortran"]); w.writerows(summary)
with open(f"{OUT}/rule_effects_by_station.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f); w.writerow(["Basin", "Rule switched off", "WaterYear", "StationId", "Name", "BaseStorageAf", "RuleOffStorageAf", "ChangeAf"]); w.writerows(sorted(rows, key=lambda r: (r[0], r[1], r[2], -abs(r[7]))))
print("done")
