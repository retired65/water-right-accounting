# Session Handoff — `IdwrWaterAccounting` (.NET 8, WPF Desktop & ArcGIS Pro)
**Repository:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting`  
**Date:** December 4, 2026

## 1. Completed Work & Architecture State

### A. Core Accounting Engine (`src\Idwr.WaterAccounting.Core`)
- **`FloodControlAndSpillEngine.cs` (New Dedicated Class):**
  - Centralizes flood-control evacuation, uncontracted overflow accrual (`AccrueUncontractedOverflow`), and outlet spill attribution (`ReconcileFloodAndSpill`), returning `DailyFloodAndSpillResult(OutletSpillAf, FloodReleaseAf, UncontractedEvacuatedAf, ContractedEvacuatedAf, RemainingExcessFillAf)`.
  - Routes leftover physical fill after contracted tiers (`Tier < 98`) are satisfied into `UNCONTRACTED_SYSTEM__T99` (`99999901 CASCADE UNCONTR` in Payette; `99999080 ANDSN_UNCONTRACTED` in Boise).
  - Evacuates storage when `paperSum > curPhysStorageAf` in strict reverse priority order (`Tier 99` Uncontracted -> `Tier 98` -> `Tier 3` -> `Tier 2` -> `Tier 1`, pro-rata within tied tiers) while keeping `FloodReleaseAf` separate from uncaptured outlet spill (`PassThroughAf`).
- **`StorageAllocator.cs`, `UnifiedAccountingEngine.cs`, & `AccountingEngine.cs`:**
  - Delegates overflow accrual and flood evacuation to `FloodControlAndSpillEngine` and populates `DailyLedgerEntry.FloodReleaseAf`.
- **`WatermasterReportWriter.cs`:**
  - Added `Flood Release (AF)` column alongside `Outlet Pass-Through (AF)` in `{basinId}_watermaster_report.md`.
- **Technical Reference (`basins\reports\IDWR_Flood_Control_vs_Spill_Summary.md`):**
  - Documents Flood Release vs. Spill mechanics, multi-reservoir priority evacuation ("One Big Reservoir" rule), and physical dam boundary rules.

### B. CLI & Automated Tests (`src\Idwr.WaterAccounting.Cli` & `tests\Idwr.WaterAccounting.Tests`)
- **`Program.cs`:** Added `FloodReleaseAf` to `{basinId}_storage_timeseries.csv` (`SimDate,BasinId,PhysStorageAf,PassThroughAf,FloodReleaseAf,AccountName,BalanceAf`).
- **`FloodControlAndSpillTests.cs`:** Added `FloodControlAndSpillEngine_EvacuatesInReversePriorityOrder_AndSeparatesSpill` verifying reverse-tier evacuation (`T99` -> `T3` -> pro-rata `T2`, `T1` untouched) and `FloodReleaseAf` vs. `OutletSpillAf` separation (**30 / 30 xUnit tests passing**).
- **`basins\reports\forensic_audit_all_basins_summary.md`:** Confirmed raw legacy `.HST` Oct 31 `R`-record drop glitches on `2010-10-31` (`-387,992.5 AF`) and `2011-10-31` (`-431,883.4 AF`) in `payette_wd65`.

### C. WPF Desktop Application (`src\Idwr.WaterAccounting.Desktop`)
- **`MainWindow.xaml` & `MainWindow.xaml.cs`:**
  - Converted `Folder` (`DirBox`) into an editable `ComboBox` pre-populated with all 5 basin paths (`D:\Data\BoiseRiver`, `D:\Data\PayetteRiver`, `D:\Data\SnakeRiver`, `D:\Data\BearRiver`, `D:\Data\BigLostRiver`) and auto-linked to `BasinBox`.
  - Wired `SolverBox` (`DirectPass` / `Iterative`) and added **`GIS Net`** (`UseGisCheck`) to load `basins\gis_export\{basin}_nodes.csv` and `_edges.csv` into `UnifiedAccountingEngine.RunYear`.
  - Added **`SpillAF` (`BasinSpillAF`)** and **`FloodReleaseAF` (`BasinFloodReleaseAF`)** columns to both **Run Year** and **Run Batch** `ResultsGrid` views, status bar summaries, and CSV exports.

### D. ArcGIS Pro Geodatabase & Python Toolbox (`basins\IdwrWaterAccounting_WRA.gdb` & `basins\IdwrWaterAccounting.pyt`)
- **`IdwrWaterAccounting_WRA.gdb`:** Verified intact (**1,274 nodes**, **1,209 reaches**); snapped `RET_R*` return-flow discharge points onto their physical river junction/gage nodes (`RET_R5` at Cascade `13245000`, `RET_R6` at Banks `13246000`) and zeroed out `ReturnFraction` on gage/reservoir stubs (`OBJECTID 384`, `399`).
- **`IdwrWaterAccounting.pyt`:** Added `_sync_return_flow_toggle_layer(gdb_path, basin_filter)` to **Tool #1 (`SyncAndRunWaterAccounting`)** and **Tool #2 (`ApplyBasinMapSymbology`)** to automatically maintain a dashed **`Return Flow Links (Conceptual)`** toggle layer (`ReachSubtype = 4 AND ReturnFraction > 0`, unchecked by default) while filtering main `AccountingReaches` to physical reaches (`ReachSubtype <> 4`).

## 2. Exact Next Steps to Resume
1. In **ArcGIS Pro**, ensure **Settings -> Options -> Display -> Rendering engine** is set to **DirectX 11** (avoids Pro 3.7 dual-monitor crash on RTX 3080 Ti).
2. Right-click **`IdwrWaterAccounting.pyt`** in **Catalog -> Toolboxes** -> **Refresh**.
3. Run **Tool #1 (`SyncAndRunWaterAccounting`)** on `IdwrWaterAccounting_WRA.gdb` (`Basin ID = payette_wd65`, `Data Folder = D:\Data\PayetteRiver`, `Model = GIS Network Routing (Edited Geodatabase)`) to populate `StorageDaily_payette_wd65` with `FloodReleaseAf` and add the **`Return Flow Links (Conceptual)`** toggle layer.
4. Run `dotnet test` and `git status` / `git commit` to checkpoint all updates.
