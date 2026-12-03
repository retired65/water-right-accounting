# IDWR Multi-Basin Water Right Accounting Engine (.NET 8 + ArcGIS Pro) — Project Handoff

## 1. Current Solution Status
- **Core & CLI (`Idwr.WaterAccounting.Core`, `Idwr.WaterAccounting.Cli`):** Builds cleanly in .NET 8 (`0` errors). All 5 Idaho water districts (`boise_wd63`, `payette_wd65`, `snake_wd01`, `bear_wd11`, `biglost_wd34`) achieve **exact `0.0 AF` routing parity** between `LegacyReach` mode and `UnifiedGisNetwork` directed-graph mode (`basins/reports/cross_basin_validation_2005.md`).
- **WPF Desktop (`Idwr.WaterAccounting.Desktop`):** Builds cleanly in .NET 8 (`0` errors) after fixing `ExportGraphMl_Click` control bindings in `MainWindow.xaml.cs`.
- **ArcGIS Pro Toolbox (`basins/IdwrWaterAccounting.pyt`):**
  - **Tool 1 (`SyncAndRunWaterAccounting`):** Verified end-to-end against `basins/IdwrWaterAccounting.gdb`.
  - **Tool 2 (`ApplyBasinMapSymbology`):** Updated to repair missing `AccountingReaches` polylines (`135` repaired), safely handle headless vs. active ArcGIS Pro map execution, filter by `BasinId`, style subtypes, and export `.lyrx` layer files.
  - **Tool 3 (`TraceReachesAlongNhd`):** Snaps and traces reach polylines along `NHDFlowline`.

## 2. Key Recent Enhancements
1. **Fixed-Width Fortran `R`-Record Parser (`LegacyFortranParser.cs`):** Fixed concatenated storage+elevation tokens with trailing evaporation columns (e.g., `3710365551.73          0.01` -> `371,036 AF` at Palisades), restoring `1,300,134.2 AF` ending physical storage in `snake_wd01` WY 2005.
2. **Real Spaceholder Contracts & Sequential Tier Fill (`LegacySpaceholderLoader.cs`, `StorageAllocator.cs`):** Imported contracted spaceholder capacities from `.STORPT` / `SNKSTO05.RPT` and updated daily storage fill to allocate sequentially by priority tier (`Tier 1 -> Tier 2 -> ... -> Tier 99`).
3. **Uncontracted Active Pool (`UNCONTRACTED_SYSTEM__T99`):** Resolves 100% of Day-1 usable active reservoir storage (`sum(AllAccounts) == initialPhysStorageAf`) without distorting individual `.STOCRY` user balances.
4. **Rule-Based Watermaster Adjustment Ledger (`WatermasterLedger.cs`, `WatermasterLedgerRules.cs`):**
   - Opt-in CLI flag `--adjustments <path.json>` (e.g., `basins/boise_wd63/boise_wd63_2005_adjustments.json`).
   - Enforces zero-sum conservation, multi-tier descending donor draws (`USER_<Stn>__ALL_TIERS`), non-negative balance clamping, optional Last-to-Fill (`Tier 90`) priority shifts, automatic season-end reversion of unused `RentalPoolLease` water (`AUTO_REVERTED_UNUSED_LEASE`), and exports `basins/reports/<basinId>_adjustment_audit.csv`.

## 3. Key Reports & Data Artifacts (`basins/reports/`)
- `cross_basin_validation_2005.md` & `cross_basin_2005_summary.csv` — WY 2005 `LegacyReach` vs. `UnifiedGis` `0.0 AF` parity table and `STORPT`/`SNKSTO` carryover audit.
- `legacy_starting_condition_audit.md`, `legacy_starting_condition_audit.csv`, & `negative_starting_carryover_spaceholders.csv` — Forensic audit of historical Fortran `.STOCRY`/`.CRY` starting conditions (`1985–2014`) and `.NET 8` engine resolution rules.
- `boise_wd63_adjustment_audit.csv` — Line-by-line rule engine audit log from `boise_wd63_2005_adjustments.json`.

## 4. Build & CLI Quick Reference
- Build CLI (if `bin\Release` is locked by an open process, use `-o bin\TestOut`):
  `dotnet build src\Idwr.WaterAccounting.Cli -c Release -o bin\TestOut --nologo`
- Run WY 2005 Verification with Rule-Based Watermaster Adjustments:
  `.\bin\TestOut\Idwr.WaterAccounting.Cli.exe --basin boise_wd63 --dir D:\Data\BoiseRiver --verify-storpt --year 2005 --adjustments basins\boise_wd63\boise_wd63_2005_adjustments.json`

---
## Forensic Audit & Watermaster Adjustment JSON Milestone (Dec 2026)
* Added ForensicAuditEngine (--forensic-audit), SNKSTO Oct 31 anchor fix, missing R-record carry-forward, multi-year WD63/WD65/WD01 adjustment JSONs, IdwrWaterAccounting.pyt --adjustments wiring, ForensicAuditLauncher.cs, and 25/25 passing unit tests.
