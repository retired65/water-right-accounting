# Handoff — Snake WD01 network mode, legacy port, GIS network (2026-12-14)

Branch `boise-legacy-validation`. The earlier session overview is in `SESSION_HANDOFF.md`; this file covers the Snake work since.
The project's two modes:
- **Legacy mode** reproduces each basin's historical Fortran output, to show one code can run every basin.
- **Network mode** routes water on the GIS graph. It replaces the Fortran special-case rules, which were patches for having no
  true network.

## Where things stand

| Snake WY | Legacy mode (port of SNKWRAPC) | Network mode (`--use-gis-network`) | Fortran output |
|---|---|---|---|
| 2011 storage use | 846,125 AF (−12) | 873,786 AF (+3.3%), 258/276 canal groups within 10% | 846,137 AF |
| 2010 storage use | 2,425,856 AF (−43) | 2,472,006 AF (+1.9%), 260/277 | 2,425,900 AF |

Boise: legacy-reach mode +916 AF (unchanged). Boise network mode is −44,731 AF; see open items.
Tests: 43 of 44 pass. The failure is the existing `FloodControlAndSpillTests` case (it predates this work).

## How to run (from the repo root)
- Legacy mode, through the engine: `dotnet run --project src/Idwr.WaterAccounting.Cli -c Release --no-build -- --dir D:/Data/SnakeRiver --basin snake_wd01 --verify-rpt --year 2011`
- Network mode: add `--use-gis-network`. The deriver report prints each reach, canal channel and turnout.
  - It writes `basins/reports/snake_wd01_<yr>_rpt_*_compare.csv` and `..._instream.csv`.
  - Those files are overwritten by every run, so copy them before running the other mode.
- Port alone: `--snkwra --year 2011 [--detail stn,...]`. SNKSTO: `--snksto --year 2011`.
- GraphML of the model's network: `--export-graphml --use-gis-network --basin snake_wd01 --dir D:/Data/SnakeRiver --year 2011`
  → `basins/snake_wd01/snake_wd01_gis_network_2011.graphml`. It contains:
  - reach definitions;
  - the allocator's main-path edges;
  - basin.json rule tags;
  - off-graph stations;
  - legacy reach and NHD stream names.
- If the user's Pro-launched run locks the CLI DLL, build to a scratch folder with `dotnet build ... -o <dir>` and run that exe.
  Do not kill their process.

## GIS network (`D:\WRA\c4Basins\gis\UpperSnake.gdb`)
- Network mode reads `basins/gis_export/snake_wd01_nodes.csv` / `_edges.csv`, exported from the gdb. Tool 1 of
  `basins/IdwrWaterAccounting.pyt` does the export (`export_like_tool1.py` logic). The CSVs are tracked in git.
- Every edit made with Pro's Python is logged in `basins/snake_wd01/network_edits_20261214.json`. Backups:
  `UpperSnake_backup_20261214.gdb`, `..._20261214b` … `..._20261214e.gdb` (in the same folder; each taken before a batch).
- Edits this session:
  - Great Western Canal chain → canal (3), spillback → return (4).
  - Reservation → Sand Creek → canal.
  - Moran gage `GAGE_13011000` added.
  - South Fork Teton gage `GAGE_13055340` added.
  - Renumbered to legacy stations:
    - Crosscut head `DIV_9553` → 13049560
    - Teton Irrigation `DIV_9607` → 13055040
    - Idaho Falls Power `WRA_15211` → 13059050
    - Fall River `DIV_9590` → 13048560
    - Idaho Canal `DIV_14071` → 13057145
  - 12 diversions added at their water-right PODs, each with a junction and branch.
  - 16B on `DIV_14938` and `DIV_15353` (station intentionally on two nodes).
  - South Branch Fall River gages `GAGE_13050102`/`GAGE_13050108`, with crossing and sink.
  - Dry Bed gage `GAGE_13038000`.
- User's conventions:
  - A diversion node stays at the IDWR headgate and joins the river through a `JCT_` junction plus a branch edge.
  - Return-flow nodes need no From edge.
  - Inactive reaches are kept for display.
  - Keep all sinks; ask before deleting any.

## Network-mode engine (what replaced the Fortran rules)
- **Reaches from the graph** (`NetworkReachDeriver`):
  - a reach ends at a measured node that drains to the outlet;
  - outlet (Milner) time: each reach is shifted by its `OutletLagDays` (SNKWRA.IND LAG);
  - signed reach gains;
  - reservoir evaporation from the port (`ReservoirEvaporationFrom`).
- **Found from the graph, no basin.json entry:**
  - forked reaches with two outlets (Teton forks, `CoOutflowStns`);
  - canal returns whose head has no record (Great Western spill, `CanalOutflowStns`);
  - canal channels with a measured head (Dry Bed);
  - unmeasured turnouts between canal measurements (Crosscut 16B, `ComputedTurnouts`);
  - exchange wells as inflow.
- **Allocator:**
  - instream and power rights are non-consumptive; unmeasured power counts only at Minidoka (`UnmeasuredInstreamRightsKeptAt`);
  - equal-priority rights share in 8 rounds;
  - rate schedules (Res Dist #2) and right transfers (SWID);
  - one shared main-path rule (`WaterRightAllocator.PrimaryOutEdges`).
- **Starting fill:** fill counters start from the Nov 1 SNKSYS file. With no file (WY2010), from the port's starting state
  (`LegacySnkwraModel.InitialFillCounters`).
- **Still basin.json rules for Snake:**
  - canal-delivery credits (Crosscut to the Teton, Eagle Rock to the Willow Creek canals);
  - Sand Creek diversion split;
  - American Falls gain model;
  - Res Dist #2 schedules;
  - SWID transfers;
  - instream settings;
  - combined-canal groups;
  - Snake starts its year on Nov 1 (`AccountingYearStartMonth` 11).

## Reference data and scripts
- `basins/snake_wd01/legacy_reaches_2011.csv` — the 2011 SNKWRAPC reach network. Columns: name, gage, downstream reach, type
  (gaged / computed outflow / record-only = ICF 0/1/2), USGS coordinates, and `AddedToReach` for record-only stations. The Grassy
  Lake location (44.1291, −110.8188) was supplied by the user.
- `scripts/trace_legacy_reaches_nhd.py` (Pro Python) traces the legacy reaches along the NHD →
  `LegacyReaches_snake_wd01_2011_fullNHD` in UpperSnake.gdb. 36 of 36 traced.
  - NHD inputs: the Idaho state GDB plus the HU8 GDBs for 17040101 and 17040102, all in Downloads. 17040202 duplicates the state
    file.
- `scripts/node_legacy_reaches.py` writes `basins/snake_wd01/node_legacy_reaches_2011.csv`: legacy reach and NHD stream per
  node and edge. The graphml export reads it.
- `scripts/offgraph_station_table.py` writes `basins/snake_wd01/offgraph_stations_2011.csv`, the review table for stations still
  off the graph.
  - It uses the 2012 rights summary `D:\Data\Snake\2012-08-22 Sorted WaterRightsSummary.xlsx` and
    `Downloads\WaterRightPods.csv`.

## Open items (roughly in priority order)
1. **Snake network residual (+3.3% / +1.9%):**
   - a May–June 2010 natural shortfall from Willow Creek to Milner;
   - the Milner canals (Twin Falls South, Res Dist #2, A&B);
   - Sand Creek / Idaho Canal +6 kAF;
   - Northside −3.6 kAF, from the Jul 29 2011 operational reset (footnote it, don't model it).
2. **Off-graph stations (31):** see `offgraph_stations_2011.csv`.
   - Fort Hall Michaud (40.7 kAF) needs a node at its pump plant on American Falls Reservoir.
   - `DIV_13076400` is named "Michaud" but carries 13076400 = Falls Irrigation; check it.
   - The remaining pumps need placing from the user's map.
   - The combined secondaries (18B–G, 25C, 29B, 33B) can stay off.
3. **Fort Hall tribal / non-tribal split** of the Reservation Canal (SNKWRAPC 36-1 part 4) is not in network mode. It is a rights
   rule: the 13 cfs first, the 390 cfs cap, and the 100,000 / 60,000 AF volumes counted from the drop gage 13065500. The user
   will review this before any work.
4. **Remaining Fortran-patch candidates to replace with network structure:** the canal-delivery credits (Crosscut, Eagle Rock) and
   the Sand Creek split.
5. **Boise network mode −44.7 kAF.** Boise reach gains are injected at the upstream gage node. The old consumptive instream
   rule had offset this. Also: the Riverside/Dixie canal edges are typed mainstem, and Sink 14724 is flagged as an outlet in
   Boise.gdb.
6. **Housekeeping:**
   - `DIV_13057415` "Idaho" carries a likely transposed 13057145; no records; left as is.
   - Stations on two nodes that the validator flags: 13038392, 13055045, 13088000 (aliased).
   - Exchange-well records (E) are handled.
   - The flood-control unit test is still failing.
   - Model rights were not changed. Boise 2015+ RTS waits on the user.

## Update 2026-12-15
- **Gooding measurement** is network-native: edge efficiency 0.985 on J Brune -> North Side Crosscut gives `MeasuredDiversionEfficiency`
  (the measurement is grossed up to the river withdrawal). The Milner-Gooding canal chain is retyped canal.
- **Reach losses** (basin.json switches):
  - `LosingReachLossSharing` (Snake default true): the loss is shared in proportion to natural, stored and canal water.
  - `ProportionalLossReaches`: reaches that share even with the switch off.
  - `ReservoirReachLossEnabled` + per-reservoir `ReachLossShare` (default 1.0).
  - Sharing off = WD01 manual 3.7/3.11 practice. Willow Creek is not special-cased (user's decision).
- **Canal deliveries:** delivery gages come from the graph. Eagle Rock receivers stay listed until 13058015, 13058340, 13058519 and
  13058515 are fixed on the map. The Anderson Canal branch is retyped canal (backup `UpperSnake_backup_20261215b.gdb`).
- **Spring Creek:** `ReachGainModel.Enabled` switch (on by default).
- **Reference:** WD01 manual (Olenichak 2024) at `Downloads/water-accounting-manual.pdf`. Chapter 10 documents each special calculation.
  10.8 shows the 1891 Fort Hall dates are deliberate (Mitigation Inc. exchange), so there is no priority override.
- **Snake network vs Fortran:** WY2010 -34,777 AF (264/277 groups within 10%), WY2011 +2,084 AF (264/276).
  Legacy -43 / -12 AF; Boise +916 AF.
- **Next:**
  - November start-of-year dip;
  - Fort Hall split rights rule;
  - map fixes (Eagle Rock receivers, Idaho Canal into Sand Creek, Fort Hall Michaud);
  - rule-effect report;
  - Boise network mode.
