# IDWR Unified Water Right Accounting Suite — Session Handoff
**Date:** December 3, 2026  
**Repository:** `retired65/water-right-accounting` (`main`)  
**Runtime / Build:** .NET 8 Release (`Core`, `Cli`, `Desktop`, `Tests` — **29/29 xUnit tests passing**)

## Completed Milestones
1. **5-Basin Forensic Audit & `SNKSTO` Verification (`ForensicAuditEngine.cs`, `LegacyStorptValidator.cs`):**
   - Multi-decade archive audit (`1985–2025`) comparing `.STOCRY`/`.CRY`, `.HST`, `.RTS`, and `.STORPT`/`SNKSTO` outputs across `boise_wd63`, `payette_wd65`, `snake_wd01`, `bear_wd11`, and `biglost_wd34`.
   - **Day-1 Bear Lake Startup Filter (`LegacyFortranParser.cs`):** Pre-seeds Day-1 reservoir contents from the first non-zero `R`-record when winter `R`-records are omitted, bringing `bear_wd11` and `biglost_wd34` to **0 flagged anomalies**.
2. **True Multi-Year Continuous Simulation (`--continuous`):**
   - **CLI (`Program.cs`) & Core (`UnifiedAccountingEngine.cs`):** Chains Oct 31 ending user storage accounts (`SpaceholderAccount`) and active water rights (`List<WaterRight>`) directly into Nov 1 of the next water year without annual `.STOCRY` or `.RTS` resets.
   - **WPF Desktop (`MainWindow.xaml` / `MainWindow.xaml.cs`):** Added `Continuous` multi-year checkbox, optional `WR Changes` and `Storage Changes` JSON file pickers (`WrChangesBox` / `StorageChangesBox`), and wired `ForensicAuditLauncher.OpenAuditReport()`.
   - **ArcGIS Pro Toolbox (`basins/IdwrWaterAccounting.pyt`):** Added `continuous_mode` (`GPBoolean`), `water_right_changes` (`DEFile`), and `storage_changes` (`DEFile`) parameters to `SyncAndRunWaterAccounting`.
3. **Daily Water-Right & Storage Change Ledgers (`WaterRightLedger.cs`, `StorageHistoryTracker.cs`):**
   - **Water Right Changes (`--water-right-changes` / `--export-wr-changes`):** Applies `AddRight`, `ModifyRight`, `RemoveRight`, and `TransferRight` on any `EffectiveDate` and persists changes across years in `--continuous` mode. Extracted historical `.RTS` change ledgers (`*_water_right_changes.json`) for Boise (`WD63`), Payette (`WD65`), and Snake (`WD01`).
   - **Storage Account & Transfer Changes (`--storage-changes` / `--export-storage-changes`):** Applies `AddUserSpace`, `ModifyUserSpace`, `RemoveUserSpace`, and `StorageTransfer` on any `EffectiveDate`. Extracted historical `STORPT` Table 2 space changes and Table 4 transfers/rental pool trades (`*_storage_changes.json`) for Boise (`WD63`), Payette (`WD65`), and Snake (`WD01` — 1,749 historical events).
   - **Snake River (`snake_wd01`) & Payette (`payette_wd65`) Continuous Benchmarks:** Verified `0.0 AF` physical storage drift across `1998–2014` on `snake_wd01` (`--no-sliding-scale --storage-report-mode`) and exported `basins/reports/payette_wd65_continuous_vs_reset.csv`.
4. **Chapter 9 `StorageReport` & Configurable Fall Reset (`StorageAllocator.cs`, `BasinConfiguration.cs`):**
   - Added `ReconciliationMode.StorageReport` (`--storage-report-mode` in CLI, `StorageReport` in Desktop `ModeBox`) implementing WD1 Manual Section 9.4 iterative pro-rata spaceholder fill with 100% cap redistribution, Section 9.5 easiest-to-fill usage deduction, and Section 8.15 late-season fill holdback (`LATE_SEASON_FILL__T98`).
   - Made late-season holdback start and fall reset dates configurable per basin in `BasinConfiguration.cs` (`LateSeasonHoldbackStartMonth/Day = 9/15`, `LateSeasonResetMonth/Day = 11/1`, `IsLateSeasonHoldbackDate(DateOnly)`), draining `LATE_SEASON_FILL__T98` pro-rata into spaceholder accounts on the configured fall reset date (verified by `StorageReportMode_AllocatesProRataWithCapAndLateFillHoldback`).

## Key CLI Commands
```powershell
# Run full test suite (29/29 passing)
dotnet test --configuration Release --nologo

# Run continuous multi-year replay with historical water-right & storage change ledgers (Boise)
.\bin\TestOut\Idwr.WaterAccounting.Cli.exe --basin boise_wd63 --dir D:\Data\BoiseRiver --continuous --water-right-changes basins\boise_wd63\boise_wd63_water_right_changes.json --storage-changes basins\boise_wd63\boise_wd63_storage_changes.json

# Run continuous multi-year replay for Snake River (WD01) or Payette (WD65)
.\bin\TestOut\Idwr.WaterAccounting.Cli.exe --basin snake_wd01 --dir D:\Data\SnakeRiver --no-sliding-scale --continuous --water-right-changes basins\snake_wd01\snake_wd01_water_right_changes.json --storage-changes basins\snake_wd01\snake_wd01_storage_changes.json --storage-report-mode
```

## Suggested Next Steps
- Set `LateSeasonResetMonth = 11` and `LateSeasonResetDay = 16` in `basins/snake_wd01/basin.json` when benchmarking post-SRBA WD01 accounting years (`2020–2025`), and run an account-level comparison against historical `STORPT` carryover tables.
- Add a basin-specific `DefaultSlidingScale` flag to `BasinConfiguration` so CLI, Desktop, and ArcGIS Pro automatically disable the Boise 60/15/25 sliding scale for `snake_wd01`, `payette_wd65`, `bear_wd11`, and `biglost_wd34` without requiring `--no-sliding-scale`.