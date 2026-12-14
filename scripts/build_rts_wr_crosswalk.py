"""Cross-walk legacy BOIWRA .RTS flow rights to official IDWR water right numbers (Boise WD63).

Read-only: writes a CSV report and changes no model water rights.

Inputs
  pods_csv   IDWR statewide point-of-diversion export (WaterRightPods.csv: X, Y, WaterRightNumber, PriorityDate,
             OverallMaxDiversionRate, Source, DiversionName, Basis, ...). Only current Active decreed/licensed/statutory-claim
             rights are in it (no permits, no cancelled or transferred rights).
  nodes_csv  basins/gis_export/boise_wd63_nodes.csv (StationOrGageId, NodeName, LonX, LatY in the same Idaho projection).
  rts        a legacy .RTS (priority yyyymmdd, rate x1000 cfs, station, variable code, type, volume, start, end).
  dpl        the same year's .DPL (station names, used for stations without coordinates and for name tie-breaks).

Method (joint assignment)
  Legacy flow rights (type 0) are summed per (priority, station), which recombines the 60/15/25 sliding-scale passes. For each
  priority date, every official right with that priority is a candidate for every legacy station: within RADIUS_M of the
  station node, or, for a station without coordinates, whose diversion name/owner shares a name word with the station. For a
  station, a dynamic program over rates (0.01 cfs steps) finds the subset of unused candidates whose rates sum to the legacy
  rate (within max(0.02 cfs, 1%)) at the lowest cost (distance in km, x0.2 when the diversion name shares a word with the
  station name). Stations are settled one at a time, the one with the cheapest exact subset first, and the rights it takes are
  no longer available to the others, so each official right is assigned to at most one station. Stations still open then
  try an exact single right farther away (MATCH_FAR), then a share of a multi-POD right (SHARED), then a partial subset.

Statuses
  MATCH            nearby official rights (within RADIUS_M) whose rates sum to the legacy rate
  MATCH_FAR        one unused official right with exactly the legacy rate, farther away (shared headgate)
  SHARED           part of one official right with several PODs that the legacy file splits over several stations
                   (OfficialCfs is that right's whole rate)
  PARTIAL          best subset of the remaining nearby rights covers at least half the legacy rate
  NO_MATCH         nearby rights with that priority, but none that cover half the legacy rate
  NO_CANDIDATES    no official right with that priority near the station (or name-matched)
  PLACEHOLDER      legacy 18000102 entries, which are not real water rights

Usage
  python build_rts_wr_crosswalk.py <pods_csv> <nodes_csv> <rts> <dpl> <out_csv>
"""
import collections
import csv
import math
import re
import sys

RADIUS_M = 5000.0
NAME_BONUS = 0.2
PLACEHOLDER_PRIORITY = "18000102"
STOP_WORDS = {"CANAL", "DITCH", "PUMP", "LATERAL", "RIVER", "BOISE", "WATER", "COMPANY", "CO", "INC", "THE", "AND", "LOWER",
              "UPPER", "NEW", "OLD", "NO", "PARK", "CITY", "IRRIGATION", "DISTRICT"}


def words(s):
    return {w for w in re.findall(r"[A-Z]{4,}", s.upper()) if w not in STOP_WORDS}


def load_nodes(path):
    nodes = {}
    for r in csv.DictReader(open(path, encoding="utf-8-sig")):
        try:
            nodes[int(r["StationOrGageId"])] = (float(r["LonX"]), float(r["LatY"]))
        except (ValueError, KeyError):
            pass
    return nodes


def load_dpl_names(path):
    names = {}
    for line in open(path, encoding="latin-1"):
        line = line.rstrip("\r\n")
        if len(line) < 26:
            continue
        try:
            stn = int(line[:10].strip())
        except ValueError:
            continue
        nm = line[25:].strip()
        if nm:
            names.setdefault(stn, nm)
    return names


def load_legacy(path):
    legacy = collections.defaultdict(float)
    for line in open(path, encoding="latin-1"):
        t = line.split()
        if len(t) >= 5 and re.fullmatch(r"\d{8}", t[0]) and t[4] == "0" and int(t[1]) < 100000:
            legacy[(t[0], int(t[2]))] += int(t[1]) / 1000.0
    return legacy


def load_official(path, priorities):
    rights = {}  # (priority, wr) -> dict with rate and list of PODs
    for r in csv.DictReader(open(path, encoding="utf-8-sig", newline="")):
        if r["BasinNumber"].strip() != "63":
            continue
        p = r["PriorityDate"][:10].replace("/", "")
        if p not in priorities:
            continue
        wr = r["WaterRightNumber"].strip()
        e = rights.setdefault((p, wr), {"wr": wr, "rate": float(r["OverallMaxDiversionRate"] or 0), "pods": [],
                                        "source": set(), "names": set(), "basis": r["Basis"]})
        try:
            e["pods"].append((float(r["X"]), float(r["Y"])))
        except ValueError:
            pass
        e["source"].add(r["Source"].strip())
        e["names"] |= words(r["DiversionName"] + " " + r["Owner"])
    by_priority = collections.defaultdict(list)
    for (p, _), e in rights.items():
        by_priority[p].append(e)
    return by_priority


def best_subset(cands, target):
    """cands: [(index, rate_cfs, cost)]. Returns (exact, chosen indices, official cfs, cost)."""
    T = round(target * 100)
    tol = max(2, round(T * 0.01))
    dp = {0: (0.0, ())}
    for i, rate, cost in cands:
        w = round(rate * 100)
        if w <= 0 or w > T + tol:
            continue
        for s, (c, idx) in list(dp.items()):
            ns = s + w
            if ns > T + tol:
                continue
            nc = c + cost
            if ns not in dp or nc < dp[ns][0]:
                dp[ns] = (nc, idx + (i,))
    exact = [(c, s, idx) for s, (c, idx) in dp.items() if abs(s - T) <= tol and idx]
    if exact:
        c, s, idx = min(exact)
        return True, idx, s / 100.0, c
    s = min(dp, key=lambda k: (abs(k - T), dp[k][0]))
    c, idx = dp[s]
    return False, idx, s / 100.0, c


def main(pods_csv, nodes_csv, rts, dpl, out_csv):
    nodes = load_nodes(nodes_csv)
    names = load_dpl_names(dpl)
    legacy = load_legacy(rts)
    official = load_official(pods_csv, {p for p, _ in legacy})
    rows = []
    stats = collections.Counter()
    for p in sorted({p for p, _ in legacy}):
        stations = [s for (pp, s) in legacy if pp == p]
        if p == PLACEHOLDER_PRIORITY:
            for s in stations:
                rows.append([p, s, names.get(s, ""), round(legacy[(p, s)], 3), "", "", "", "", "PLACEHOLDER"])
                stats["PLACEHOLDER"] += 1
            continue
        cands = official.get(p, [])
        # candidate cost per (station, right)
        cost = {}
        for s in stations:
            sw = words(names.get(s, ""))
            for i, e in enumerate(cands):
                named = bool(sw & e["names"])
                if s in nodes and e["pods"]:
                    d = min(math.hypot(x - nodes[s][0], y - nodes[s][1]) for x, y in e["pods"])
                    if d <= RADIUS_M:
                        cost[(s, i)] = (d / 1000.0 + 0.01) * (NAME_BONUS if named else 1.0), d
                elif named:
                    cost[(s, i)] = (0.5, None)
        def emit(s, idx, got, status, dists):
            stats[status] += 1
            rows.append([p, s, names.get(s, ""), round(legacy[(p, s)], 3), ";".join(cands[i]["wr"] for i in idx),
                         round(got, 3) if idx else "", ";".join("name" if d is None else f"{d:.0f}" for d in dists),
                         ";".join(sorted(set().union(*(cands[i]["source"] for i in idx)))) if idx else "", status])

        # Pass A: exact subsets of nearby rights, most confident station first; each right goes to one station.
        remaining = {i: e["rate"] for i, e in enumerate(cands)}
        used = set()
        pending = list(stations)
        while pending:
            trials = []
            for s in pending:
                cs = [(i, cands[i]["rate"], cost[(s, i)][0]) for i in range(len(cands)) if (s, i) in cost and i not in used]
                if cs:
                    exact, idx, got, c = best_subset(cs, legacy[(p, s)])
                    if exact:
                        trials.append((c, s, idx, got))
            if not trials:
                break
            c, s, idx, got = min(trials)
            pending.remove(s)
            used |= set(idx)
            for i in idx:
                remaining[i] = 0.0
            emit(s, idx, got, "MATCH", [cost[(s, i)][1] for i in idx])

        def dist(s, i):
            if s not in nodes or not cands[i]["pods"]:
                return None
            return min(math.hypot(x - nodes[s][0], y - nodes[s][1]) for x, y in cands[i]["pods"])

        tol = lambda r: max(0.02, 0.01 * r)
        # Pass B: a single unused right with exactly the legacy rate anywhere in the basin (shared headgates, e.g. Boise Valley's
        # 1865 right is decreed at the Farmers Union Ditch 8 km from the Boise Valley node).
        for s in list(pending):
            hits = [i for i in range(len(cands)) if i not in used and abs(cands[i]["rate"] - legacy[(p, s)]) <= tol(legacy[(p, s)])]
            if len(hits) >= 1:
                i = min(hits, key=lambda i: dist(s, i) if dist(s, i) is not None else 1e12)
                used.add(i); remaining[i] = 0.0; pending.remove(s)
                emit(s, (i,), cands[i]["rate"], "MATCH_FAR", [dist(s, i)])

        # Pass C: one official right with several PODs shared by several legacy stations (63-199B Ridenbaugh / Surprise Valley /
        # Greenleaf): the nearest right within the radius with enough undivided rate left takes the station's rate.
        for s in sorted(pending, key=lambda s: -legacy[(p, s)]):
            near = [i for i in range(len(cands)) if (s, i) in cost and remaining[i] >= legacy[(p, s)] - tol(legacy[(p, s)])]
            if near:
                i = min(near, key=lambda i: cost[(s, i)][0])
                remaining[i] = max(0.0, remaining[i] - legacy[(p, s)]); used.add(i); pending.remove(s)
                emit(s, (i,), cands[i]["rate"], "SHARED", [cost[(s, i)][1]])

        # Leftovers: best partial subset if it covers at least half the legacy rate, else nothing.
        for s in pending:
            cs = [(i, remaining[i], cost[(s, i)][0]) for i in range(len(cands)) if (s, i) in cost and remaining[i] > 0]
            if not cs:
                emit(s, (), 0.0, "NO_CANDIDATES", [])
                continue
            _, idx, got, _ = best_subset(cs, legacy[(p, s)])
            if got >= 0.5 * legacy[(p, s)]:
                emit(s, idx, got, "PARTIAL", [cost[(s, i)][1] for i in idx])
            else:
                emit(s, (), 0.0, "NO_MATCH", [])
    rows.sort(key=lambda r: (r[0], r[1]))
    with open(out_csv, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["Priority", "Station", "DplName", "LegacyCfs", "WaterRights", "OfficialCfs", "DistanceM", "Source", "Status"])
        w.writerows(rows)
    print(f"{len(legacy)} legacy (priority, station) flow rights -> {out_csv}")
    for k, v in stats.most_common():
        print(f"  {k:14} {v}")


if __name__ == "__main__":
    if len(sys.argv) != 6:
        sys.exit(__doc__)
    main(*sys.argv[1:])
