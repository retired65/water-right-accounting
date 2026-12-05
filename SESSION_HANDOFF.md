# Session Handoff — `IdwrWaterAccounting` (.NET 8, WPF Desktop & ArcGIS Pro)
**Repository:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting`  
**Date:** December 5, 2026

## 1. Completed Work & Architecture State

### A. Core Accounting Engine (`src\Idwr.WaterAccounting.Core`)
- **`FloodControlAndSpillEngine.cs`:**
  - Centralizes flood-control evacuation, uncontracted overflow accrual (`AccrueUncontractedOverflow`), and outlet spill attribution (`ReconcileFloodAndSpill`), returning `DailyFloodAndSpillResult(OutletSpillAf, FloodReleaseAf, UncontractedEvacuatedAf, ContractedEvacuatedAf, RemainingExcessFillAf)`.
  - Routes leftover physical fill after contracted tiers (`Tier < 98`) are satisfied into `UNCONTRACTED_SYSTEM__T99` (`99999901 CASCADE UNCONTR` in Payette; `99999080 ANDSN_UNCONTRACTED` in Boise).
  - Evacuates storage when `paperSum > curPhysStorageAf` in strict reverse priority order (`Tier 99` Uncontracted -> `Tier 98` -> `Tier 3` -> `Tier 2` -> `Tier 1`, pro-rata within tied tiers) while keeping `FloodReleaseAf` separate from uncaptured outlet spill (`PassThroughAf`).
- **`RiverNetwork.cs` & `WaterRightAllocator.cs`:**
  - Verified directed graph topological sorting (`GetTopologicalOrder` via Kahn's algorithm), primary river spine routing (`onPrimarySpine`), demand-driven lateral canal stub routing (`IsCanalNode` / `ResolveSourceRiverNode`), and `ToGraphMl()` yEd export.
- **`WatermasterReportWriter.cs` & CLI (`Program.cs`):**
  - Added `FloodReleaseAf` to `{basinId}_storage_timeseries.csv` and `{basinId}_watermaster_report.md`.
  - Updated `--export-graphml` in `Program.cs` to export `{basin}_gis_network.graphml` when `--use-gis-network` is passed and `{basin}_fortran_order.graphml` otherwise.

### B. WPF Desktop Application (`src\Idwr.WaterAccounting.Desktop`)
- **`MainWindow.xaml` & `MainWindow.xaml.cs`:**
  - Organized top toolbar into a clean **two-row ribbon** (Row 1: Basin, Folder, Build Model, Calibrate Lags, Year, Mode, Solver; Row 2: Routing checkboxes + Run Year, Run Batch, Export CSV, **Export GraphML**, Save SQL, Load SQL, Forensic Audit).
  - Fixed `TryLoadGisNetwork` to pass `(gisDir, basinId)` to `RiverNetwork.LoadFromGisCsvs` and updated `SummaryText` to explicitly indicate **`Routing: GIS Network (N nodes, E edges)`** vs. **`Routing: Legacy Fortran Reaches`**.
  - Updated **`Export GraphML`** button to export `{basin}_gis_network.graphml` when `GIS Net` is checked and `{basin}_fortran_order.graphml` when unchecked.

### C. ArcGIS Pro Geodatabase & Python Toolbox (`basins\IdwrWaterAccounting_WRA.gdb` & `basins\IdwrWaterAccounting.pyt`)
- **`IdwrWaterAccounting_WRA.gdb` (`NAD_1983_Idaho_TM`):**
  - Rebuilt **`Payette_NHDFlowline`** from `NHD_H_Idaho_State_GDB.gdb\Hydrography\NHDFlowline` clipped to `payette_wd65` (+15 km buffer) with all three core hydrography subtypes intact: **`460` StreamRiver (12,371)**, **`558` ArtificialPath mainstem/reservoir centerlines (3,684)**, and **`336` CanalDitch (1,621)**.
  - Promoted physical Payette reservoirs (`DIV_13236000`, `DIV_13238300`, `DIV_13238500`, `DIV_13244500`) to `NodeSubtype = 2` (`Reservoir`), removed obsolete seed nodes (`HW_13123800`, `RES_T1`), snapped Payette Lake shoreline pumps to `DIV_13238500` and river pumps to nearest connected river nodes, re-snapped 18 long (>10 km) spokes, and interpolated 6 WRPOD outlier spike nodes (`DIV_13250926`, `13238872`, `13238876`, `13239500`, `13240050`, `13245150`) between their clean river anchors.
- **`IdwrWaterAccounting.pyt`:**
  - Updated all tools (`#1`–`#5`) to default to **`IdwrWaterAccounting_WRA.gdb`**.
  - Added **Tool #5 (`LocateDiversionsFromWrpod`)** to match `AccountingNodes` diversions to `D:\Data\wrpod\wrpod.shp` via `unified_rights.json` (`OfficialWaterRightNumbers`) with reach-median outlier filtering.
  - Updated **Tool #3 (`TraceReachesAlongNhd`)** to accept both map layers and `.gdb` feature classes (`Payette_NHDFlowline`) and added a `4x` detour guard (`straight_d * 4.0`) to prevent short segments from looping around NHD polygons.
  - Maintained `_sync_return_flow_toggle_layer` in **Tools #1 & #2** for the dashed **`Return Flow Links (Conceptual)`** toggle layer (`ReachSubtype = 4 AND ReturnFraction > 0`).

## 2. Exact Next Steps to Resume
1. In **ArcGIS Pro**, ensure **Settings -> Options -> Display -> Rendering engine** is set to **DirectX 11**.
2. Right-click **`IdwrWaterAccounting.pyt`** in **Catalog -> Toolboxes** -> **Refresh**.
3. Run **Tool #3 (`3. Snap & Trace Accounting Reaches Along NHD Flowlines`)** on `IdwrWaterAccounting_WRA.gdb` (`NHD Flowlines = Payette_NHDFlowline`, `Basin ID = payette_wd65`) to snap the newly interpolated nodes onto the NHD river curve.
4. Run **Tool #4 (`4. Validate Edited Accounting Network Topology`)** (`Basin ID = payette_wd65`) to verify `PASSED` with zero orphans or outliers.
5. Run **Tool #1 (`SyncAndRunWaterAccounting`)** on `IdwrWaterAccounting_WRA.gdb` (`Basin ID = payette_wd65`, `Data Folder = D:\Data\PayetteRiver`, `Model = GIS Network Routing (Edited Geodatabase)`) to sync the cleaned network to `basins\gis_export`, populate `StorageDaily_payette_wd65` with `FloodReleaseAf`, and add the **`Return Flow Links (Conceptual)`** toggle layer.
