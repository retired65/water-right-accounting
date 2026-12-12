# Session Handoff — IDWR Water Accounting (ArcGIS Pro & .NET CLI)
**Date:** December 11, 2026
**Active Test Basin:** Boise River (`boise_wd63` / `D:\WRA\c4Basins\gis\Boise.gdb` / `D:\Data\BoiseRiver`)
**Repository Root:** `C:\Users\gdnewton\Downloads\IdwrWaterAccounting`

## 1. Completed & Verified Changes
- **`basins\IdwrWaterAccounting.pyt` (Tool #1):** Uses `TruncateTable` + `da.InsertCursor` for in-place `.gdb` updates (preserving relationship classes and custom node/reach symbols), populates `ChartDate` (`DATE`) and `DateOnly` (`SimDate`), adds Standalone Tables to Contents, and provides a dynamic `Water Year (ALL or Specific Valid Year)` dropdown (`--year`).
- **`basins\IdwrWaterAccounting.pyt` (Tool #8):** Filters `StationDaily_*` to the selected `AccountingNodes` feature (using the ArcGIS Pro **Select** tool) and opens a non-blocking titled PNG chart (`<NodeName> (<NodeId>)`) via `Agg` + `os.startfile`.
- **`src\Idwr.WaterAccounting.Cli\Program.cs`:** Wired `--year <YYYY>` into `UnifiedBasinRunner` and rebuilt Release CLI (~6.1s single-year run).

## 2. Planned Next Session Task
- Integrate the user's legacy Windows charting example (`--watch-node <NodeId>` + detached Windows GUI process) so selecting a node before running **Tool #1** opens a live-updating titled chart window as the model runs.

## Missing Archive Years by Basin (`.HST` & `.RTS` Audit ? 2026-12-11)

| Basin | Folder | Span Checked | Missing `.HST` Years (Flow/Diversion Data) | Missing `.RTS` Years (Using Nearest Fallback) |
| :--- | :--- | :---: | :--- | :--- |
| **Boise River (WD63)** (`boise_wd63`) | `D:\Data\BoiseRiver` | 1986-2011 | 1996, 1997, 1998 | 1986, 1987, 1988, 1996, 1997, 1998 |
| **Upper Snake River (WD01)** (`snake_wd01`) | `D:\Data\SnakeRiver` | 1998-2014 | 2012, 2013 | 1999, 2012, 2013 |
| **Big Lost River (WD34)** (`biglost_wd34`) | `D:\Data\BigLostRiver` | 1993-2005 | None | 1997, 1999, 2000 |
| **Payette River (WD65)** (`payette_wd65`) | `D:\Data\PayetteRiver` | 1985-2011 | 1986, 1987, 1988, 1989, 1990, 1991, 1993 | 1985, 1986, 1987, 1988, 1989, 1990, 1991, 1992, 1996, 1997, 1998, 2000, 2011 |
| **Bear River (WD11)** (`bear_wd11`) | `D:\Data\BearRiver` | 1977-2011 | 1978, 1980, 1982, 1983, 1984, 2011 | 1977, 1978, 1979, 1980, 1981, 1982, 1983, 1984, 1985, 1986, 1987, 1988, 1989, 1990, 1991, 1992, 1993, 1994, 1995, 1996, 1997, 1998, 1999, 2000, 2001, 2002, 2003, 2004 |
