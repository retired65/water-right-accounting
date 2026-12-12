# Session Handoff — IDWR Water Accounting (ArcGIS Pro & .NET CLI)
**Date:** December 11, 2026
**Active Test Basins:** Upper Snake (`snake_wd01` / `D:\Data\SnakeRiver`) & Boise River (`boise_wd63` / `D:\WRA\c4Basins\gis\Boise.gdb` / `D:\Data\BoiseRiver`)
**Repository Root:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting`

## 1. Completed & Verified Changes
- **`src\Idwr.WaterAccounting.Core\UnifiedAccountingEngine.cs`:**
  - Added `Action<DailyLedgerEntry>? onDaySolved = null` callback parameter to `RunYear(...)` and invoked it on every simulated day inside the daily accounting loop.
- **`src\Idwr.WaterAccounting.Cli\Program.cs` (Rebuilt Release CLI):**
  - Wired `onDaySolved` to stream `station_timeseries.csv` and `storage_timeseries.csv` incrementally (`FileShare.ReadWrite`, `AutoFlush = true`) as each simulation day solves.
  - Added `--watch-only` and `--watch-nodes <ids>` so live-plot runs stream only selected nodes (~1 row/day/node instead of 180+ MB full-basin exports) and emit `0.0` placeholder rows on non-irrigation days for strict 1-to-1 daily date alignment across diversions, gages, and reservoirs.
  - Added `--start-year <YYYY>` and `--end-year <YYYY>` range parameters alongside `--year <YYYY>`.
- **`basins\live_node_chart.py` (Detached Multi-Panel Live Daily Chart Watcher):**
  - Built a standalone Tkinter + Matplotlib (`FigureCanvasTkAgg`) detached GUI window launched automatically by **Tool #1** whenever one or more `AccountingNodes` features are selected on the map.
  - Supports multi-node stacked subplots (`sharex=True`) with date-locked progression (`cutoff_date`) across:
    - **Reservoirs (`NodeSubtype = 2`):** Dual-axis `Physical Storage (AF)` + `Flood Release (AF/day)` from `storage_timeseries.csv`.
    - **Stream Gages (`NodeSubtype = 6`):** `Streamflow (AF/day)` with automatic `NodeId` and `StationOrGageId` resolution (including `WRA_10990` -> `GAGE_13077000`).
    - **Diversions (`NodeSubtype = 3`):** `Natural Flow + Storage Draw (AF)`, `Natural Flow Alloc (AF)`, and `Measured Diversion (AF)`.
  - Snaps immediately to completion when Tool #1 finishes (`done_flag`).
- **`basins\IdwrWaterAccounting.pyt`:**
  - **Tool #1 (`SyncAndRunWaterAccounting`):**
    - Auto-adds and populates `ChartDate` (`DATE`) when truncating/inserting into pre-existing basin geodatabases (e.g., `UpperSnake.gdb`).
    - Added **Live Plot Only (Plot Selected Nodes On-the-Fly Without Saving .gdb Tables)** checkbox (`True` by default, positioned at parameter index 3) for instant on-the-fly plotting without `.gdb` table writes.
    - Replaced single `Water Year` dropdown with **Start Water Year** and **End Water Year** dropdowns (`ALL` or valid archive years).
    - Updated `snake_wd01` default data folder to `D:\Data\SnakeRiver`.
    - Added `subprocess.Popen` + `arcpy.env.isCancelled` checks in both the `.NET` runner loop and the `.gdb` `InsertCursor` loop for instant cancellation.
  - **Tool #8 (`FilterChartToSelectedNode`):**
    - Updated PNG renderer to generate multi-panel `sharex=True` subplots when multiple nodes are selected, supporting Reservoirs (`StorageDaily_*`), Stream Gages, and Diversions (`StationDaily_*`) with `ChartDate`/`SimDate` fallback.
  - **Upper Snake Geodatabase Fix:** Updated `WRA_10990` (*At Neeley*) `StationOrGageId` to `13077000`.

## 2. Planned Next Session Tasks
- Update **Tool #8** (`FilterChartToSelectedNode`) `StationDaily_*` definition query / lookup so `WRA_10990` also resolves `GAGE_13077000` in native ArcGIS Pro table charts and multi-panel PNGs.
- Optional: Add **Edge Reach (`AccountingReaches` / `EdgeDaily_*`)** selection support to the multi-panel live chart watcher and a **Save PNG** button on the Tkinter toolbar.

## Missing Archive Years by Basin (`.HST` & `.RTS` Audit ? 2026-12-11)

| Basin | Folder | Span Checked | Missing `.HST` Years (Flow/Diversion Data) | Missing `.RTS` Years (Using Nearest Fallback) |
| :--- | :--- | :---: | :--- | :--- |
| **Boise River (WD63)** (`boise_wd63`) | `D:\Data\BoiseRiver` | 1986-2011 | 1996, 1997, 1998 | 1986, 1987, 1988, 1996, 1997, 1998 |
| **Upper Snake River (WD01)** (`snake_wd01`) | `D:\Data\SnakeRiver` | 1998-2014 | 2012, 2013 | 1999, 2012, 2013 |
| **Big Lost River (WD34)** (`biglost_wd34`) | `D:\Data\BigLostRiver` | 1993-2005 | None | 1997, 1999, 2000 |
| **Payette River (WD65)** (`payette_wd65`) | `D:\Data\PayetteRiver` | 1985-2011 | 1986, 1987, 1988, 1989, 1990, 1991, 1993 | 1985, 1986, 1987, 1988, 1989, 1990, 1991, 1992, 1996, 1997, 1998, 2000, 2011 |
| **Bear River (WD11)** (`bear_wd11`) | `D:\Data\BearRiver` | 1977-2011 | 1978, 1980, 1982, 1983, 1984, 2011 | 1977, 1978, 1979, 1980, 1981, 1982, 1983, 1984, 1985, 1986, 1987, 1988, 1989, 1990, 1991, 1992, 1993, 1994, 1995, 1996, 1997, 1998, 1999, 2000, 2001, 2002, 2003, 2004 |

---

## Session Update ? Late Evening (2026-12-11)

### Completed Features & Fixes
- **Live Reach Plotting (`WRA_E_*`) & Deduplication:** Populated GIS `EdgeId`s in `RiverNetwork.LoadFromGisCsvs`, routed mainstem natural flow across `primaryOutEdge` in `WaterRightAllocator.cs`, added reach edge streaming to `basins/live_node_chart.py` and Tool #8 (`FilterChartToSelectedNode`), and deduplicated same-date gage points.
- **Toolbar `Save PNG` & Water-Year Range Filter:** Added **Save PNG** buttons to `live_node_chart.py` and `mass_balance_chart.py`, plus optional **Start Water Year** / **End Water Year** range filter parameters (`--start-wy`, `--end-wy`) to **Tool #9 (`PlotBasinMassBalance`)** and `NaN` line breaks across multi-year archive gaps.
- **Multi-Basin Mass Balance Closure & Legacy Archive Parsing:**
  - Fixed basin-boundary mass balance closure (`ObservedResidualAf` = `0.0` across multi-headwater and un-gaged outlet basins) and reservoir storage accrual accounting (`AccountingResidualAf`) in `UnifiedAccountingEngine.cs`.
  - Added OpenVMS variable-length `.RTS;1` record splitting and 2-space column alignment in `LegacyFortranParser.ParseRts` (`1986?1995` Boise `NF_Div` restored to ~1.5?1.7M AF/yr).
  - Updated `LegacyBasinBuilder.EnumerateLegacyFiles` to prefer root-level full-basin files over sub-basin folders (`ABVRES/` / `BLWRES/` in Big Lost, `SherylFiles/` in Payette).
  - Added root-level `BARyy.HST` discovery in `UnifiedAccountingEngine.FindAnyExtForYear` for Bear River (`1977?2004`).
  - Fixed multi-outlet canal tail double-counting and un-gaged intermediate reach deduplication in `WaterRightAllocator.cs` for Payette (`payette_wd65`).

### Missing Archive Years by Basin (`.HST` & `.RTS` Audit ? 2026-12-11)

| Basin | Folder | Span Checked | Missing `.HST` Years (Flow/Diversion Data) | Missing `.RTS` Years (Using Nearest Fallback) |
| :--- | :--- | :---: | :--- | :--- |
| **Boise River (WD63)** (`boise_wd63`) | `D:\Data\BoiseRiver` | 1986-2011 | 1996, 1997, 1998 | 1986, 1987, 1988, 1996, 1997, 1998 |
| **Upper Snake River (WD01)** (`snake_wd01`) | `D:\Data\SnakeRiver` | 1998-2014 | 2012, 2013 | 1999, 2012, 2013 |
| **Big Lost River (WD34)** (`biglost_wd34`) | `D:\Data\BigLostRiver` | 1993-2005 | None | 1997, 1999, 2000 |
| **Payette River (WD65)** (`payette_wd65`) | `D:\Data\PayetteRiver` | 1985-2011 | 1986, 1987, 1988, 1989, 1990, 1991, 1993 | 1985, 1986, 1987, 1988, 1989, 1990, 1991, 1992, 1996, 1997, 1998, 2000, 2011 |
| **Bear River (WD11)** (`bear_wd11`) | `D:\Data\BearRiver` | 1977-2011 | 1978, 1980, 1982, 1983, 1984, 2011 | 1977, 1978, 1979, 1980, 1981, 1982, 1983, 1984, 1985, 1986, 1987, 1988, 1989, 1990, 1991, 1992, 1993, 1994, 1995, 1996, 1997, 1998, 1999, 2000, 2001, 2002, 2003, 2004 |
