# IDWR Water Right Accounting Suite — Session Handoff

## Repository & Local Paths
- **Repo:** `https://github.com` (`main` branch, 20/20 xUnit tests passing)
- **Project Root:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting`
- **File Geodatabase:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting.gdb`
- **ArcGIS Pro Toolbox:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting\basins\IdwrWaterAccounting.pyt`
- **Historical Data Root:** `D:\Data` (`BoiseRiver`, `SnakeRiver`, `PayetteRiver`, `BearRiver`, `BigLostRiver`)
- **Reference Snake GDB:** `C:\t\network.gdb` (`testds\IDWR_NodeFeatures`, `testds\IDWR_ReachFeatures`)

## Completed Milestones
1. **.NET 8 Core Engine (`src/Idwr.WaterAccounting.Core`):**
   - Universal recursive branch routing (`WaterRightAllocator.cs`), multi-reservoir & spaceholder accounting (`StorageAllocator.cs`), polymorphic water bank / rental leases (`RentalPoolManager.cs`), optional `ClimateEvaporationCalculator` (`--climate-csv`) with tabulated `AreaCapacityCurve` piecewise-linear interpolation across all 18 reservoirs in all 5 `basin.json` files.
   - Enriched 173 `USER_*` station names across all 5 `basin.json` files and `AccountingNodes` from legacy `*.TTL` catalogs.
2. **ArcGIS Pro `.pyt` 3-Tool Suite (`basins/IdwrWaterAccounting.pyt`):**
   - `1. Sync Edited Network & Run IDWR Water Accounting` (exports `.gdb` edits -> runs .NET CLI -> imports `StorageDaily_<basin>`, `StationDaily_<basin>`, `EdgeDaily_<basin>` with `ChartDate` + Relationship Classes).
   - `2. Symbolize Network & Repair Polylines on Active Map`.
   - `3. Snap & Trace Accounting Reaches Along NHD Flowlines` (optimized whole-polyline graph + 1km spatial bucket + `StreamRiver` vs. `CanalDitch` routing priority).
3. **Recent Network Updates in `IdwrWaterAccounting.gdb`:**
   - **Snake River (`snake_wd01`):** Imported 591 active nodes and 547 NHD-traced reaches from `C:\t\network.gdb\testds` (`IDWR_NodeFeatures` / `IDWR_ReachFeatures`), including Crosscut Canal, Dry Bed, Sand Creek, Butte Market Lake, Idaho Canal, Riverside Branch, and Great Western Canal.
   - **Payette River (`payette_wd65`):** Removed separate `DIV_13999999` return reach and spliced single `ReturnFlowInflow` (`NodeSubtype=4`) node onto active reach.
4. **Combined Diversions & Legacy FORTRAN Audit (`SNKWRA.DPL`, `SNKWRA.RTS`, `SNKWRA05-1.FOR`):**
   - Extracted all **33 combined diversion groups (90 stations)** from `SNKWRA.DPL` (`(1A)/(1B)` through `(33A)/(33B)`) to `basins\snake_wd01\combined_groups.csv` and `basins\snake_wd01\combined_groups.json`.
   - Verified that all direct water rights in `SNKWRA.RTS` sit on the primary `A` station while secondary `B+` diversions have `0` direct rights of their own and share the `A` right/storage pool (`FORMAT 327`).
   - Documented exact fixed-width `*.RTS` format `FORMAT(I6,I2,I2,5X,F10.3,I10,2I5,F6.0,2I5)` (`Priority`, `RateCfs`, `ICN`, `IV`, `JR` where `>=1` storage, `0` diversion, `-1/-2` instream flow, `SVL` seasonal volume limit AF, `KBG`/`KEN` Julian season window).

## Immediate Next Steps (Resume Here)
1. **Wire Combined Diversion Groups & Legacy `.RTS` Fields into .NET 8 Engine (`src/Idwr.WaterAccounting.Core`):**
   - Load `combined_groups.json` (or `CombinedGroupId` on `DiversionNode` / `Spaceholder`) in `WaterRightAllocator.cs` and `StorageAllocator.cs` so primary `A` water rights and storage accounts pool across all `A/B/C...` group members up to the shared `MaxRateCfs` and `SVL` seasonal volume cap.
   - Update `LegacyFortranParser.ParseRts` to parse `SVL` (seasonal AF cap), `KBG`/`KEN` (Julian DOY window), `JR < 0` (instream flow rights), and `IV` special/transfer rules (`SNKWRA05-1.FOR` Section 29-3).
   - Run `dotnet test` to confirm all existing + new combined-diversion xUnit tests pass.
2. **GIS Coordinate & NHD Trace Sync (`IdwrWaterAccounting.gdb`):**
   - Run `update_diversion_coords.py` (`IDWR_Diversion_Sites.csv`) across `boise_wd63`, `payette_wd65`, `bear_wd11`, and `biglost_wd34` (skipping `snake_wd01` to preserve imported NHD traces).
   - Re-run Tool `3. Snap & Trace Accounting Reaches Along NHD Flowlines` on those 4 basins, then run Tool `1. Sync Edited Network & Run IDWR Water Accounting` on `snake_wd01` and `payette_wd65`, and rebuild `IdwrWaterAccounting_Complete_Suite.zip`.
