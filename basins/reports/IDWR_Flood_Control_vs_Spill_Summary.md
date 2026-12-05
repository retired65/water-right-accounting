# IDWR Water Right Accounting: Flood Control Releases vs. System Spill

## 1. Flood Release vs. Spill
- **Flood Release (`FloodReleaseAf`):** Pre-runoff storage evacuation driven by USACE/USBR flood-control operations while empty space remains. Reduces stored paper balances in reverse priority order (`Tier 99` -> `98` -> `3` -> `2` -> `1`), creating refillable space or a flood-control shortfall.
- **Spill (`PassThroughAf`):** Uncaptured natural flow passing the reservoir at full physical capacity or exiting the system outlet (`PassThroughAtOutletAf`). Leaves stored spaceholder balances untouched.

## 2. Multi-Reservoir Priority Evacuation ("One Big Reservoir" Rule)
1. **Uncontracted Space (`Tier 99`) First:** `99999901 CASCADE UNCONTR` (~27,750 AF in Payette) and `99999080 ANDSN_UNCONTRACTED` (41,000 AF in Boise) drain to `0.0 AF` before any contracted spaceholder is reduced.
2. **Reverse Priority (`Tier 98` -> `Tier 3` -> `Tier 2` -> `Tier 1`):** Junior storage rights evacuate before senior rights across linked reservoirs (e.g., Cascade Junior `RES_T3` -> Cascade Senior `RES_T2` -> Deadwood/Payette Lake `RES_T1`; Lucky Peak `1963` -> Anderson Ranch `1940` -> Arrowrock `1911`).
3. **Pro-Rata Within Tied Priorities:** Spaceholders sharing the same priority date absorb reductions proportionally.
4. **Physical Dam Boundaries Still Apply To:** Natural-flow reach gains between dams, individual dam physical capacity caps, per-reservoir evaporation, and tributary delivery limits.

## 3. Codebase Updates Applied
- `StorageAllocator.cs`: Added `Tier 99` overflow fill accrual, reverse-tier flood evacuation (`Tier 99` -> `1`), and `LastFloodReleaseAf`.
- `UnifiedAccountingEngine.cs` & `AccountingEngine.cs`: Wired `DailyLedgerEntry.FloodReleaseAf`.
- `Program.cs` & `WatermasterReportWriter.cs`: Exported `FloodReleaseAf` to `StorageDaily_<basin>` CSVs and Markdown reports.
