# Multi-Basin GIS Network Setup & Execution Guide

## 1. Basins & Paths
- Boise (`boise_wd63`): `D:\WRA\c4Basins\gis\Boise.aprx` | `Boise.gdb` | `D:\Data\BoiseRiver`
- Payette (`payette_wd65`): `D:\WRA\c4Basins\gis\PayetteWRA.aprx` | `Payette.gdb` | `D:\Data\PayetteRiver` (Completed & backed up)
- Upper Snake (`snake_wd01`): `D:\WRA\c4Basins\gis\UpperSnake.aprx` | `UpperSnake.gdb` | `D:\Data\SnakeRiver`
- Big Lost (`biglost_wd34`): `D:\WRA\c4Basins\gis\BigLost.aprx` | `BigLost.gdb` | `D:\Data\BigLostRiver`
- Bear (`bear_wd11`): `D:\WRA\c4Basins\gis\Bear.aprx` | `Bear.gdb` | `D:\Data\BearRiver`

## 2. Pipeline Used on Payette (Repeat for Each Basin)
1. Copy `WRA_Nodes` & `WRA_Edges` verbatim (`SHAPE@`) into `AccountingNodes` & `AccountingReaches` (`IsActive = 1`).
2. Import `*NotActive` reaches (`EdgeType IN (4,5,6,8)`) from `Legacy_Reaches` and nearby `Legacy_Nodes` (`LEG_*`, `IsActive = 0`, `WraNodeSubtype = 100 + base_sub`).
3. Save original active `.lyrx` symbology, clone active marker JSON into muted gray RGB for `100 + base_sub` `(NotActive)` items, and apply via `ApplySymbologyFromLayer_management`.
4. Run Tool #4 (`Validate Edited Accounting Network Topology`, skip Tool #3), then Tool #1 (`Sync & Run Water Accounting` with `GIS Network Routing`).