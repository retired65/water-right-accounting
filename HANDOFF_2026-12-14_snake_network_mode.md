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

## Update 2026-12-15 (afternoon / evening)

### Where things stand
| Snake WY | Legacy mode | Network mode vs Fortran | Canal groups within 10% |
|---|---|---|---|
| 2010 | -43 AF | -81,696 AF | 250 / 277 |
| 2011 | -12 AF | -24,107 AF | 262 / 276 |

- Boise: legacy mode +916 AF; network mode -44,731 AF (unchanged).
- Tests: 43 of 44 pass. The failure is the old FloodControlAndSpill test.
- Last pushed commit: 66b8675 on `boise-legacy-validation`.

### Engine changes today (all in network mode)
- **Warm-up days:** network mode reads the 20 days before Nov 1 (`LegacyFortranParser.NetworkWarmupDays`). They feed the outlet-time shift and the gain averages; nothing is allocated on them. This fixed the November dip of about -1,500 cfs at Milner.
- **Season of use:** checked on the diversion date (outlet day less the reach lag), so late-October diversions on Nov 1-3 stay in season.
- **Fort Hall split:** `DiversionSplits` in basin.json, following WD01 manual 10.8 / SNKWRAPC 36-1 part 4.
  - RESERV MITIG (13060500) takes the next 390 cfs; RESERVATION (13060501) takes the rest.
  - The non-Tribal 260 cfs is delivered before the Tribal 390 cfs, though both are dated 1891.
  - The Tribal 100,000 AF is counted at the Drop (13065500) less RESERVATION's delivery.
  - WY2011 matches the Fortran exactly.
  - WY2010 differs because the Tribal volume reaches 100,000 AF on Sep 21, 2010. The Fortran never got there: its May 22, 2010 restart zeroed the volume totals, a hand step network mode does not reproduce.
- **Spring Creek:** `ReachGainModel.Enabled` switch (on by default). The comparison chart is a private artifact at https://claude.ai/artifact/G3RSScoCfQYnFG5Q6Xv1H8.
- **Canal deliveries:**
  - Delivery gages come from the graph: Crosscut 13050018, Eagle Rock 13037977.
  - Eagle Rock receivers stay listed in basin.json. An empty list derives them from the graph, but that is still worse.
- **Loss settings:** Snake default is `LosingReachLossSharing` true, `ReservoirReachLossEnabled` true, `ReachLossShare` 1.0 per reservoir.
  - Lake Walcott at 100% accounts for about 29 kAF of the WY2010 gap; at 0% WY2010 is -52.7 kAF.
  - The user holds that reservoirs and stored flow should bear reach losses. WD01 practice (losses to natural flow) remains available as an option.

### Map edits today (UpperSnake.gdb; backups `UpperSnake_backup_20261215` and `..._20261215b` through `..._20261215i`; all logged in `basins/snake_wd01/network_edits_20261214.json`)
- **Milner-Gooding canal:** retyped canal; efficiency 0.985 above North Side Crosscut (the Gooding measurement).
- **Anderson Canal branch** into the Eagle Rock canal (WRA_E_375/376/531): retyped canal.
- **Fort Hall Michaud:** DIV_13075900 placed at its USGS location on the Portneuf edge WRA_E_410. DIV_13076400 renamed "Falls Irrigation".
- **Schwendiman #2 Pump (13058340) and Demick (13058519):** placed as estimates. Neither has water rights or a POD on file.
- **Sand Creek:** 13058510 "Sand Creek nr Ucon" (Progressive) moved to the Sand Creek head DIV_14319. The lower node DIV_13058510 now carries 14319. 13058515 diverts from Sand Creek into the Idaho Canal.
  - Before this fix, Progressive drew its water from the Snake at the Reservation Canal head. Fixing it moved network vs Fortran from -38 to -82 kAF (WY2010) and from -4 to -24 kAF (WY2011).
- **Progressive Anderson Canal** (WRA_E_378): traced on the NHD (Anderson Canal 23.4 km + Progressive Canal 4.9 km). Script approach: `scratchpad/trace_pac.py`.
- **Willow Creek / floodway around WRA_15232 (in progress):**
  - Willow Creek runs from the Sand Creek head through Roy Cooper (13058380) to WRA_15232, traced on the NHD.
  - The floodway starts at WRA_15232: FLOODWAY_E_1 -> Demick -> gage 13058520 -> WRA_11661 on the Snake.
  - 13058530 (Progressive Willow) is a headgate off WRA_E_584, the natural channel below WRA_15232, typed canal.
  - The rest of the natural channel to WRA_11661 (WILLOW_NAT_E_2) is inactive, for display only. An active canal end that rejoins the river would be credited back as a 100% return.
  - **The user is redrawing this area in Pro** (their note: "WRA_E_584 should flow through 13058380"). Claude is not to write to the gdb until the user says the edits are saved.
- **Off-map stations:** 29 remain. `basins/snake_wd01/offgraph_stations_fortran_reaches_2011.csv` lists each with its Fortran reach and the nearest on-map stations above and below.

### Reference material found today
- WD01 manual (Olenichak 2024): `Downloads/water-accounting-manual.pdf`. Chapter 10 documents every special calculation.
- `Downloads/water-rights-by-site.pdf`: IDWR 2017 water rights by diversion, in station order. It is a scanned image; render the pages with `scratchpad/wrsite/render.ps1` (Windows PDF API).
- Fort Hall: 1990 Agreement PDF and the SearchResults*.xlsx files. 01-10223 is decreed 1867. The 1891 date in the right file is deliberate (manual 10.8, the Mitigation Inc. exchange).

### Next steps
1. When the user reports their Pro edits: re-export (`scratchpad/export_like_tool1.py`), rerun WY2010/2011 network and legacy, and commit.
2. WY2010 gap (-82 kAF):
   - Lake Walcott share: about 29 kAF, deliberate.
   - Menan to Idaho Falls: +33 cfs natural flow (about 10 kAF).
   - Minidoka to Milner: +19 cfs.
   - The rest is allocation order: Res Dist #2 equal priority, the Milner canals.
3. 13058515 Idaho Fr Sand Ck: +4 to +9 kAF of storage; check after the Sand Creek / Willow redraw.
4. Eagle Rock receivers from the graph, once the Willow / Sand Creek drawing is final.
5. Rule-effect report: each accounting choice switched off in turn, with the storage change for every canal.
6. Boise network mode (-44.7 kAF).

## Update 2026-12-15 (night)

### Where things stand
| Snake WY | Network vs Fortran, loss sharing ON (default) | Loss sharing OFF |
|---|---|---|
| 2010 | -81,445 AF (232 / 277 groups) | -420 AF (241 / 277) |
| 2011 | -35,474 AF (242 / 276) | -12,314 AF (246 / 276) |

- **The remaining gap is almost all deliberate policy.** The full breakdown, the patch-by-patch table and the sources are in
  `basins/snake_wd01/NOTES_loss_sharing_and_fortran_patches.md`.
- Legacy mode is unchanged. Tests: 43 of 44 pass (the old FloodControlAndSpill failure).
- Last commit: fbdf574.

### Map (user edits in Pro plus Claude edits; backups `UpperSnake_backup_20261215j` to `..._20261215n`; all logged)
- **Willow Creek floodway:**
  - Natural-channel edges deleted (by the user).
  - Node DIV_13058530 (Progressive Willow) and node DIV_13058519 (Demick) are separate headgates off the floodway (FLOODWAY_E_1/E_2, stubs).
- **Sand Creek:**
  - Traced on the NHD (56.7 km, Willow Creek head to sink WRA_14625; on the NHD it continues as Blackfoot Slough).
  - Node DIV_14319 is the head turnout (placeholder 14319).
  - Node DIV_13058515 (Idaho, 25-224) sits at its POD.
  - Node DIV_13058510 (Progressive, HST record 13058510 net) is below it. Node GAGE_13053510 = DIV_13058510 + DIV_13058515.
- **Enterprise Canal** (ENTERPRISE_E_1): traced on the NHD from node DIV_13037985 to JCT_ENTERPRISE_ER on the Eagle Rock Canal (WRA_E_205 split), at SE¼SE¼ Sec 6 T3N R40E per claim 1-59.

### Engine
- **New `CanalStreamReturns`** (basin.json):
  - The Eagle Rock end (13037977) rejoins Willow Creek.
  - Its natural share (heads 13037975 + 13037985, previous day) is reach supply, allocated in priority.
  - `ConveyedTo` [13058510, 13058530]: Progressive gets its own Snake water first, so it is not charged twice.
- **Eagle Rock credit:** the CreditReceivers entry for HeadStation 13037975 is removed. Crosscut CreditHead stays.
- **Ririe:** the measured gain is kept (user decision). The Fortran zeroes it.

### Next steps
1. **Small Willow Creek canals:** about 7-10 kAF of storage per year. Options: add them to `ConveyedTo` (needs a Farmer's Friend / Enterprise shareholder list) or leave them under strict priority (user's call).
2. **Rule-effect report:** each choice switched off in turn, per canal.
3. **Boise network mode:** -44.7 kAF.
4. **Uncommitted changes from before this session:** Bear, Payette, `SESSION_HANDOFF.md`, `mass_balance_chart.py`, the Boise scripts, and two `.bak` files in Core. Left untouched; ask the user.

## Update 2026-12-15 (late): charts and flood test
- **Calculated flow at every node** (`NodeFlowRouter.cs`, network mode; `DailyLedgerEntry.NodeFlowAf`):
  - Routed total flow by mass balance. Reach-end gages are anchored to their measurement; reach gain enters at the reach's upstream gage (as the allocator assumes); diversions come off at their nodes; stubs and canals carry the diversions below them; branches that end in sinks carry their diversions (GAGE_13053510 = DIV_13058510 + DIV_13058515); at forks the surplus stays in the mainstem.
  - Live plot charts it for any selected node. The full export writes it for GAGE_/RES nodes only (size). DIV rows carry it as StreamflowAf.
  - The accounting is unaffected.
- **Toolbox:** CLI output now goes to `basins/gis_export/<basin>_run.log`. The old unread pipe filled on ALL-year runs and stalled the live plot.
- **Live plot:** gage lookup rebuilt per year from the graph-derived reaches (it was mapping the wrong gages in network mode). Concise date axis; no 1970 axis before data arrives.
- **Flood evacuation option B** (all tiers junior to senior): tried and reverted. It breaks the Boise STORPT match (WY2011 sum of account differences 3k → 272k AF). IDWR's reports follow A (contracted paper fill is not reduced by flood releases).
  - The failing FloodControlAndSpill test encodes B. The user has not yet decided whether to rewrite it to A.
