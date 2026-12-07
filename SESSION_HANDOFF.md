# Session Handoff ? Payette River (`payette_wd65`) GIS Network & Water Accounting

## Current State (2026-12-06)
- **Active Project:** `D:\WRA\c4Basins\gis\PayetteWRA.aprx`
- **Canonical Geodatabase:** `D:\WRA\c4Basins\gis\Payette.gdb` (156 active nodes; 176 total reaches = 160 active + 16 inactive legacy branches)
- **Canonical Python Toolbox:** `basins/IdwrWaterAccounting.pyt`
- **Canonical .NET 8 Solution:** `IdwrWaterAccounting.slnx` (`src/Idwr.WaterAccounting.Core`, `src/Idwr.WaterAccounting.Cli`)

## Key Changes Completed
1. **Connected All 14 Orphan Diversion Nodes in `Payette.gdb`:**
   - Kept all 14 diversions active (`IsActive = 1`) so historical diversions (including `DIV_13249425` Black Canyon South Side and `DIV_13249300` Emmett ID Northside) route in the GIS network.
   - Split mainstem reach `WRA_E_44` (`DIV_13248957` -> `RES_13249450`) at `DIV_13248965` (Curtis-Mcconnel) into `WRA_E_44` (`DIV_13248957` -> `DIV_13248965`) and `WRA_E_44B` (`DIV_13248965` -> `RES_13249450`).
   - Added 13 active turnout reaches (`ReachSubtype = 3`, `WraEdgeSubtype = 3`, `IsActive = 1`):
     - `WRA_E_BC_01`?`WRA_E_BC_08` from `RES_13249450` (Black Canyon Reservoir) to `DIV_13249425`, `DIV_13249300`, `DIV_13248975`, `DIV_13249270`, `DIV_13249275`, `DIV_13249280`, `DIV_13249285`, and `DIV_13248980`.
     - `WRA_E_PL_01`?`WRA_E_PL_05` from `RES_13238500` (Payette Lake At Mccall Id) to `DIV_13238575`, `DIV_13238580`, `DIV_13238590`, `DIV_13238600`, and `DIV_13238650`.
   - Verified **Tool #4 (`4. Validate Edited Accounting Network Topology`)** passes with zero warnings or errors (`Total Nodes: 156 | Total Reaches: 160`).
   - Restored `AccountingReaches` layer definition query in `PayetteWRA.aprx` to `BasinId = 'payette_wd65' AND (ReachSubtype <> 4 OR ReachSubtype IS NULL)` so all 176 physical reaches display cleanly.

2. **Configurable Flood-Control Cutoff & Threshold in .NET 8 Engine + Toolbox:**
   - **`BasinConfiguration.cs`, `FloodControlAndSpillEngine.cs`, `StorageAllocator.cs`, `UnifiedAccountingEngine.cs`:**
     - Added `UseAllocationPeakCutoff` (default `true`: cuts off `FloodReleaseAf` on each water year's `DayOfAllocationPeak`, matching legacy FORTRAN pre-peak vs. post-peak behavior) and fixed-window fallback (`FloodControlStartMonth/Day` `12-01` to `FloodControlEndMonth/Day` `06-30`).
     - Added `FloodControlStorageThresholdRatio` (default `0.65`) to exclude low-pool non-flood drawdowns while still reconciling paper balances against physical storage.
   - **`Program.cs` & `basins/IdwrWaterAccounting.pyt`:**
     - Added `--flood-cutoff` (`peak` or `MM-DD:MM-DD`) and `--flood-threshold` (`0`?`100`%) CLI flags and exposed them in **Tool #1 (`Sync Edited Network & Run IDWR Water Accounting`)** with dynamic enable/disable via `updateParameters`.
   - **`WatermasterReportWriter.cs`:** Fixed the 8-column header alignment in Section 1 (`Annual Reservoir & Natural Flow Summary`).

3. **Validated `payette_wd65` Against Official IDWR Storage Reports (`D:\Data\PayetteRiver`):**
   - Verified October 31 ending storage (`Table 6 TOTAL` in `PAYA*.STORPT` / `PAYSTO.RPT`) matches within **0.03% to 1.6%** across all complete water years (`2000`?`2009`).
   - Documented October 31 `.HST` input caveat in WY 2010 and WY 2011 where Cascade Reservoir (~389k AF) drops out on the final day of the `.HST` record (`104,340.0 AF` and `128,106.4 AF`) while WY 2011's opening `2010-10-31` record shows `493,232.2 AF`.

## Next Steps
1. Run **Tool #1 (`Sync Edited Network & Run IDWR Water Accounting`)** with **`Peak Storage Allocation Date`** mode selected to generate updated `payette_wd65` results using the dynamic peak-date cutoff.
2. Optionally audit individual spaceholder ending balances (`PAYA*.STORPT` Table 5 vs. `basins/reports/payette_wd65_watermaster_report.md` Section 2) or run a regression check on `boise_wd63`.
