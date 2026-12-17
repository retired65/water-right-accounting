"""Draft water-user table (Snake WD01): who owns which diversions, rights and storage space.
A water user = an owner of rights and/or storage space that diverts through one or more diversions. Seeded from the Fortran
combined groups, then checked against the evidence for each diversion:
  - measured in WY2011 (HST D diversion and P pump records), map node
  - its own legacy rights (2011 SNKWRA.RTS lines filed at the station) and the IDWR rights linked to it, with their owners
  - its own storage space (spaceholders) and its 2011 Fortran storage allocation (SNKCAN final)
Flags where a group member looks like a separate user (own measurement + own rights/space/owner) and where a lead's IDWR right is
also linked to the member (one right listed at both headgates = shared, not additional).
Outputs basins/snake_wd01/water_users_draft.csv (one row per diversion) and water_users_summary.csv (one row per proposed user)."""
import csv, json, os, re, collections
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
B = json.load(open(os.path.join(REPO, "basins/snake_wd01/basin.json"), encoding="utf-8-sig"))
names = B.get("StationNames", {})
groups = collections.defaultdict(list)
for g in B["CombinedGroups"]: groups[g["GroupNum"]].append(g)
grp_of = {str(g["StationId"]): (g["GroupNum"], g["Member"], g["Tag"]) for g in B["CombinedGroups"]}
lead_of_grp = {n: str(sorted(ms, key=lambda m: m["Member"])[0]["StationId"]) for n, ms in groups.items()}
space = {str(s["StationId"]): sum((s.get("TierCapacitiesAf") or {}).values()) for s in B["Spaceholders"]}
# measured 2011
meas = collections.Counter()
for line in open(r"D:/Data/SnakeRiver/2011/SNKWRA.HST", encoding="latin-1"):
    if len(line) > 16 and line[8] in "DP":   # D diversions, P pumps
        try:
            v = float(line[16:].split()[0])
            if v > 0: meas[line[:8]] += v * 1.9835
        except (ValueError, IndexError): pass
# legacy rights 2011
leg = collections.defaultdict(list)
for line in open(r"D:/Data/SnakeRiver/2011/SNKWRA.RTS", encoding="latin-1"):
    t = line.split()
    if len(t) >= 3 and re.fullmatch(r"\d{8}", t[0]):
        try:
            r = int(t[1]) / 1000.0
            if r < 10000: leg[t[2]].append((t[0], r))
        except ValueError: pass
# Fortran storage allocation 2011
alloc = {}
fp = r"D:/Data/SnakeRiver/2011/SNKCAN (2011 Final Storage Allocations from Storage Report).IND"
if os.path.exists(fp):
    for line in open(fp, encoding="latin-1"):
        t = line.split()
        if len(t) >= 3 and t[0].isdigit(): alloc[t[0]] = float(t[2])
# IDWR rights linked per station, owners
idwr = collections.defaultdict(list)
for r in csv.DictReader(open(os.path.join(REPO, "basins/snake_wd01/rights_ledger/idwr_rights.csv"), encoding="utf-8")):
    for s in r["LinkedStation"].split(";"):
        if s: idwr[s].append(r)
def owner_of(stn):
    w = collections.Counter()
    for r in idwr.get(stn, []):
        for o in r["Owner"].split(";"): w[o.strip()] += float(r["RateCfs"] or 0)
    return w.most_common(1)[0][0] if w else ""
nodes = {}
for r in csv.DictReader(open(os.path.join(REPO, "basins/gis_export/snake_wd01_nodes.csv"), encoding="utf-8")):
    if r["SubtypeName"] == "Diversion" and r["StationOrGageId"]: nodes.setdefault(r["StationOrGageId"], r["NodeId"])
stations = sorted(set(nodes) | set(grp_of) | set(leg) | set(space))
rows = []
for s in stations:
    g = grp_of.get(s)
    lead = lead_of_grp[g[0]] if g else s
    own_owner, lead_owner = owner_of(s), owner_of(lead)
    lead_rights = {r["WaterRight"] for r in idwr.get(lead, [])}
    shared = sorted({r["WaterRight"] for r in idwr.get(s, [])} & lead_rights) if g and s != lead else []
    own_only = sorted({r["WaterRight"] for r in idwr.get(s, [])} - lead_rights) if g and s != lead else []
    is_member = bool(g) and s != lead
    sep_reasons = []
    if is_member:
        if leg.get(s): sep_reasons.append(f"own legacy rights ({len(leg[s])}, {sum(r for _, r in leg[s]):.1f} cfs)")
        if own_only: sep_reasons.append("own IDWR rights " + ",".join(own_only[:4]))
        if alloc.get(s, 0) > 0: sep_reasons.append(f"own Fortran storage allocation {alloc[s]:,.0f} AF")
        if own_owner and lead_owner and own_owner != lead_owner and own_only: sep_reasons.append(f"other owner ({own_owner[:30]})")
    if not is_member: proposal = f"user {s}" + (" (lead of group %d)" % g[0] if g else "")
    elif sep_reasons and meas.get(s, 0) > 0: proposal = f"SEPARATE USER? measured, " + "; ".join(sep_reasons)
    elif leg.get(s) or (own_only and own_owner and own_owner != lead_owner): proposal = "SEPARATE USER: own rights (" + "; ".join(sep_reasons) + "), unmeasured: no demand until measured"
    elif sep_reasons: proposal = f"CHECK: unmeasured, " + "; ".join(sep_reasons)
    elif meas.get(s, 0) > 0: proposal = f"part of user {lead}: second measured headgate (rights split by measured use)"
    else: proposal = f"part of user {lead}: unmeasured headgate (inside {lead}'s record)"
    rows.append({"Station": s, "Name": names.get(s, ""), "MapNode": nodes.get(s, ""), "Group": f"{g[2]}" if g else "",
                 "ProposedUser": lead, "MeasuredAf2011": f"{meas.get(s, 0):.0f}", "LegacyRights2011": len(leg.get(s, [])),
                 "LegacyRightsCfs": f"{sum(r for _, r in leg.get(s, [])):.2f}", "IdwrRights": "; ".join(r["WaterRight"] for r in idwr.get(s, [])[:12]),
                 "IdwrOwner": own_owner, "SharedWithLead": "; ".join(shared), "StorageSpaceAf": f"{space.get(s, 0):.0f}",
                 "FortranAlloc2011Af": f"{alloc.get(s, 0):.0f}" if s in alloc else "", "Proposal": proposal})
out = os.path.join(REPO, "basins/snake_wd01/water_users_draft.csv")
with open(out, "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
# per-user summary
users = collections.defaultdict(list)
for r in rows:
    users[r["ProposedUser"] if not r["Proposal"].startswith("SEPARATE") else r["Station"]].append(r)
# users with the same (non-federal) dominant IDWR owner are flagged as merge candidates, not merged
by_owner = collections.defaultdict(list)
for u in list(users):
    o = owner_of(u)
    if o and not o.upper().startswith(("UNITED STATES", "US DEPT", "STATE OF IDAHO")): by_owner[o].append(u)
merged_note = {}
for o, us in by_owner.items():
    if len(us) < 2: continue
    for x in us:   # suggestion only: owners come from location-linked rights and are noisy; the user confirms merges
        merged_note[x] = "same IDWR owner as " + " ".join(y for y in us if y != x) + f" ({o}): merge?"
summ = []
for u, rs in users.items():
    summ.append({"User": u, "Name": names.get(u, ""), "Owner": owner_of(u), "Diversions": len(rs),
                 "MeasuredDiversions": sum(1 for r in rs if float(r["MeasuredAf2011"]) > 0), "MeasuredAf2011": f"{sum(float(r['MeasuredAf2011']) for r in rs):.0f}",
                 "LegacyRightsCfs": f"{sum(float(r['LegacyRightsCfs']) for r in rs):.2f}", "StorageSpaceAf": f"{sum(float(r['StorageSpaceAf']) for r in rs):.0f}",
                 "Stations": " ".join(r["Station"] for r in rs), "Flags": " | ".join(sorted({r["Proposal"].split(':')[0] for r in rs if r["Proposal"].startswith(("SEPARATE", "CHECK"))} | ({merged_note[u]} if u in merged_note else set())))})
# --- owner naming: stable ID, display name (current IDWR owner > storage-report spaceholder > canal name), aliases
dpl_names = collections.defaultdict(set)
reg_p = os.path.join(REPO, "basins/snake_wd01/station_registry.csv")
if os.path.exists(reg_p):
    for r in csv.DictReader(open(reg_p, encoding="utf-8")):
        if r["DplName"]: dpl_names[r["Station"]].add(r["DplName"])
ABBR = [(r"\bIRRIGATION DISTRICT\b", "ID"), (r"\bIRRIGATION DISTRI\w*", "ID"), (r"\bIRRIGATION CO(MPANY)?\b", "IRR CO"), (r"\bCANAL CO(MPANY)?\b", "CANAL CO"),
        (r"\bCOMPANY\b", "CO"), (r"\bINCORPORATED\b", "INC"), (r"\b(LIMITED|LTD)\b", ""), (r"\bUNITED STATES OF AMERICA\b.*", "USA")]
def make_id(name):
    n = name.upper()
    for pat, rep in ABBR: n = re.sub(pat, rep, n)
    n = re.sub(r"[^A-Z0-9]+", "_", n).strip("_")
    return "WU_" + (n[:40] or "UNNAMED")
spaceholder_name = {str(sp["StationId"]): names.get(str(sp["StationId"]), "") for sp in B["Spaceholders"]}
used_ids = collections.Counter()
for u in summ:
    st = u["Stations"].split()
    own = re.sub(r"\s+", " ", u["Owner"]).strip()
    federal = own.upper().startswith(("UNITED STATES", "US DEPT", "STATE OF IDAHO"))
    if own and not federal: disp, src = own.title(), "IDWR owner"
    elif u["User"].startswith("999") and names.get(u["User"]): disp, src = names[u["User"]], "storage-report spaceholder"
    else:
        canal = next(iter(sorted(dpl_names.get(u["User"], []))), "") or names.get(u["User"], "")
        disp, src = (re.sub(r"\s*\(\d+[A-Z]\)", "", canal).strip() or f"Station {u['User']}"), ("canal name (rights owned by the USA: federal project)" if federal else "canal name")
    uid = make_id(disp); used_ids[uid] += 1
    if used_ids[uid] > 1: uid = f"{uid}_{used_ids[uid]}"
    al = set()
    for x in st:
        al.add(x); al |= dpl_names.get(x, set())
        if names.get(x): al.add(names[x])
        if x in spaceholder_name: al.add(f"USER_{x}")
    u["UserId"], u["DisplayName"], u["NameSource"] = uid, disp, src
    u["Aliases"] = "; ".join(sorted(a for a in al if a and a != disp))[:400]
summ = [{k: u[k] for k in ["UserId", "DisplayName", "NameSource"] + [k for k in u if k not in ("UserId", "DisplayName", "NameSource", "Aliases")] + ["Aliases"]} for u in summ]
with open(os.path.join(REPO, "basins/snake_wd01/water_users_summary.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(summ[0])); w.writeheader(); w.writerows(sorted(summ, key=lambda r: -float(r["MeasuredAf2011"])))
c = collections.Counter(r["Proposal"].split(":")[0].split(" (")[0].split(",")[0] for r in rows)
print(len(rows), "diversions ->", len(users), "proposed users"); [print(f"  {n:4d}  {k}") for k, n in c.most_common()]
for r in rows:
    if r["Proposal"].startswith(("SEPARATE", "CHECK")) or (r["Group"] and r["SharedWithLead"]):
        print(f"  {r['Group']:4} {r['Station']} {r['Name'][:22]:22} meas {r['MeasuredAf2011']:>7} legacy {r['LegacyRights2011']} shared[{r['SharedWithLead'][:30]}] -> {r['Proposal'][:90]}")
