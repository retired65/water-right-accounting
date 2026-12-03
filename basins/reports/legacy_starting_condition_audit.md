# IDWR Legacy Fortran Storage Accounting — Forensic Starting-Condition Audit & Engine Resolution

## 1. Executive Summary
A cross-basin audit of historical input/output files (`1985–2014`) across **Boise (`boise_wd63`)**, **Payette (`payette_wd65`)**, **Snake (`snake_wd01`)**, **Bear (`bear_wd11`)**, and **Big Lost (`biglost_wd34`)** identified four recurring starting-condition anomalies in the legacy Fortran storage accounting runs (`.STOCRY` / `.CRY` vs. `.HST` physical reservoir contents on November 1):

1. **Phantom Paper Carryover Exceeding Physical Storage (`PHANTOM_PAPER_OVER_PHYS`):**
   - **Snake River WY 2008 (`SNK08.CRY`):** Started November 1 with **1,106,932.6 AF** of paper carryover (`1,003,109.9 AF` contract + `103,822.7 AF` uncontracted) when actual physical contents across all Upper Snake reservoirs totaled **802,880.6 AF** (**-304,052.0 AF** phantom paper water).
   - **Snake River WY 2014 (`SNK2014.CRY`):** Started November 1 with **1,100,282.3 AF** of paper carryover against **763,614.7 AF** of actual physical water (**-336,667.6 AF** phantom paper water).
2. **Stale / Recycled Carryover File (`STALE_REUSED_CRY`):**
   - **Snake River WY 2009:** Reused **`SNK08.CRY`** verbatim (**1,106,932.6 AF**) from WY 2008 instead of generating an updated carryover file at the close of WY 2008, even though physical storage on November 1, 2008 was **1,806,262.0 AF**.
3. **Negative Starting Carryover Balances (`NEG_CARRYOVER`):**
   - **Boise River (every year 2001–2011):** Between **1 and 14 spaceholder accounts** began the accounting year with negative carryover balances. In **2006 (`-40,643.7 AF`)**, **2007 (`-26,464.9 AF`)**, **2010 (`-45,434.6 AF`)**, and **2011 (`-30,064.6 AF`)**, the entire contracted spaceholder pool summed to a net negative carryover on Day 1.
   - **Payette River (1993 & 2001–2011):** Up to **21 accounts** started with negative carryover (`PAYA93.STOCRY` contracted users summed to **`-65,237.2 AF`**; `PAYA2002.STOCRY` contracted users summed to **`-41,125.6 AF`**).
4. **Unreconciled Physical Surplus (`UNACCOUNTED_PHYS_SURPLUS`):**
   - Even after accounting for explicit `99999*` uncontracted accounts in `.STOCRY`/`.CRY`, November 1 physical contents exceeded total `.STOCRY` balances by **115,601 to 397,275 AF** in Boise (`2002–2011`), **23,192 to 193,689 AF** in Payette (`2001–2011`), and **246,714 to 980,959 AF** in Snake (`1998–2011`).

---

## 2. How the New `.NET 8` Engine Works (`UnifiedAccountingEngine` & `StorageAllocator`)

To eliminate phantom paper water, stale carryover files, and negative starting balances while maintaining exact mass balance with physical reservoir gauges, the new `.NET 8` engine executes a deterministic daily accounting pipeline:

### 2.1 Day-1 Account Initialization (`StorageAllocator.InitializeAccounts`)
On the first day of each water year (`initPhys` = sum of active usable reservoir contents from `.HST` / `.ALC` `R` records):
1. **Contract & System Capacity Discovery:**
   - Sums all contracted spaceholder tier capacities (`contractedCap`) plus any Winter Water Savings cap (`WinterWaterSavingsCapAf`).
   - Computes total active reservoir capacity (`reservoirCap`) and explicit uncontracted capacity (`uncontractedCap = Math.Max(0.0, reservoirCap - contractedCap)`).
2. **Two Initialization Modes (Both Enforcing `sum(AllAccounts) == initPhys`):**
   - **Mode A — Unadjusted / Pure Priority Run (Default when `.STOCRY` is omitted):**
     - Computes `fillRatio = Math.Clamp(initPhys / (contractedCap + uncontractedCap), 0.0, 1.0)`.
     - Seeds every spaceholder sub-account (`USER_<Stn>__T<Tier>`) to `Cap * fillRatio`.
     - Places any remaining physical storage (`initPhys - sum(AssignedBalances)`, including uncontracted pool share or flood surcharge) into **`UNCONTRACTED_SYSTEM__T99`**.
   - **Mode B — Historical `.STOCRY` Seeded Run (`LoadInitialCarryoverFromStocry`):**
     - Reads each spaceholder's prior-year carryover by `(StationId, Tier)` and strictly clamps it to `[0.0, ContractSpace]` (`Math.Clamp(val, 0.0, cap)`), eliminating negative starting debt.
     - Places the exact physical residual `uncontractedInit = Math.Max(0.0, initPhys - sum(UserCarryovers))` into **`UNCONTRACTED_SYSTEM__T99`** (Tier 99, lowest fill priority).
     - Preserves every individual spaceholder's exact non-negative starting carryover without distorting or rescaling their accounts, while guaranteeing **`sum(AllAccounts) == initPhys`** to `0.0 AF` on Day 1.

### 2.2 Daily 6-Step Execution Loop (`UnifiedAccountingEngine.RunYear` & `StepDailyStorage`)
For every day $t$ in the water year (`Oct 1` through `Oct 31` of the following calendar year):
1. **Natural Flow Allocation (`WaterRightAllocator`):**
   - Reconciles unmeasured reach gains/losses (`ReachGainAf`) and routes natural flow through the basin network (either via `LegacyReach` or `UnifiedGisNetwork` directed graph) in strict **water-right priority date order** (`PriorityDate`, with senior rights satisfied before junior rights).
   - Computes each diversion's natural-flow allocation (`AllocatedByStationAf[stn]`).
2. **Winter Water Savings (WWS) & Seasonal Evaporation (`PALISADES_WWS__T2`):**
   - During winter months (`Nov–Mar`), accrues WWS water up to `WinterWaterSavingsCapAf` from outlet pass-through flow (`PassThroughAtOutletAf`).
   - During summer months (`May–Sep`), applies seasonal evaporation shrinkage (`1.43%` over 153 days).
3. **Storage Diversion Draws (Junior-Tier-First Burn Order):**
   - Any measured diversion exceeding a station's natural-flow allocation (`usedAf = Math.Max(0.0, divAf - nfAlloc)`) is rolled up to the primary spaceholder (`CanalRollups`) and debited from its storage sub-accounts in **descending tier order** (`OrderByDescending(a => a.Tier)` — junior/last-fill tiers burn first, protecting senior carryover).
4. **Sequential Priority Tier Fill (`deltaPhysStorageAf > 0`):**
   - When total physical reservoir storage increases (`deltaPhysStorageAf = curPhys - prevPhys > 0`), new accrual fills storage accounts in **ascending priority tier order** (`Tier 1 -> Tier 2 -> ... -> Tier 99`):
     $$\text{fillThisTier} = \min(\text{remFill}, \sum \max(0, \text{Cap}_i - \text{Bal}_i))$$
   - Each account in the active filling tier receives a proportional share of `fillThisTier` based on its remaining unfilled space (`shortfall / tierShortfall`), ensuring all contracted senior rights fill completely before `UNCONTRACTED_SYSTEM__T99` receives water.
5. **Static Reservoir Evaporation Shrinkage:**
   - In `ReconciliationMode.StaticShrinkage` (matching legacy IDWR `BOISTO`/`PAYSTO`/`SNKSTO` rules), river reach transit losses stay in natural-flow reconciliation and only reservoir surface evaporation (`StaticShrinkageRate / 365.0`) is deducted from active storage accounts. (Opt-in `ReconciliationMode.NestedDownstream` remains available for alluvial seepage attribution.)
6. **Daily Physical Mass-Balance Reconciliation:**
   - Verifies `paperSum = sum(AllAccounts)` against observed physical gauge contents (`curPhysStorageAf`). Any residual evaporation/gauge rounding (`|paperSum - curPhysStorageAf| > 0.01 AF`) is reconciled proportionally (`scale = curPhysStorageAf / paperSum`) while strictly capping contracted accounts (`Tier < 99`) at `ContractSpace`.

### 2.3 Legacy Fortran vs. New `.NET 8` Engine Comparison

| Accounting Dimension | Legacy Fortran (`BOISTO` / `PAYSTO` / `SNKSTO`) | New `.NET 8` Unified Engine |
| :--- | :--- | :--- |
| **Day-1 Physical vs. Paper Balance** | Frequently mismatched (`-336k AF` phantom paper to `+981k AF` unaccounted surplus). | **Exact `0.0 AF` variance** on Day 1 via `UNCONTRACTED_SYSTEM__T99`. |
| **Negative Starting Carryover** | Allowed negative balances (`-65k AF` in Payette, `-45k AF` in Boise) to persist across years. | Strictly clamped (`>= 0.0 AF`) at initialization; excess use tracked separately. |
| **Stale Carryover File Risk** | Manual file copying allowed stale `.CRY` files (`SNK08.CRY` reused in 2009). | Automated `.HST`/`.ALC` gauge seeding or validated `.STOCRY` ingestion. |
| **Routing Topology Parity** | Separate basin-specific Fortran programs with hardcoded reach arrays. | Single data-driven engine (`LegacyReach` == `UnifiedGisNetwork` to **`0.0 AF`** across all 5 basins). |
| **Administrative Transfers & Rentals** | Hardcoded or manually edited inside year-end `.STORPT`/`.CRY` ledgers. | Isolated in external adjustment tables (`--rental-leases`), keeping physical/priority accounting transparent. |

---

## 3. Supporting Forensic CSV Artifacts
- `basins/reports/legacy_starting_condition_audit.csv` — Year-by-year November 1 physical storage vs. `.STOCRY`/`.CRY` carryover and anomaly flags across all 5 basins.
- `basins/reports/negative_starting_carryover_spaceholders.csv` — Complete listing of every individual spaceholder account with a negative starting balance in historical `.STOCRY`/`.CRY` files.

---

## 4. Specific Spaceholders with Negative Starting Carryover (`.STOCRY` / `.CRY`)

- **Snake River (`snake_wd01`):** **0 accounts** (WD 01 tracks excess storage use separately in `SNKSTO*.RPT` rather than writing negative starting carryovers into `.CRY`).
- **Boise River (`boise_wd63`) & Payette River (`payette_wd65`):** Recurring negative starting balances appear across 23 accounts in Boise and 35 accounts in Payette—many entered as exact static or round-number Watermaster debits repeated across consecutive years:

| Basin | Station ID | Spaceholder | Negative Years | Worst Start (AF) | Affected Water Years |
| :--- | :---: | :--- | :---: | ---: | :--- |
| `boise_wd63` | `13203000` | NEW YORK | 5 | -44,994.0 | 2004, 2006, 2007, 2010, 2011 |
| `boise_wd63` | `13201991` | USBR INSTREAM | 10 | -44,004.0 | 2002–2011 |
| `boise_wd63` | `99999090` | USBR UNCONTRACTED | 3 | -40,261.2 | 2002, 2003, 2004 |
| `boise_wd63` | `13201990` | F & G INSTREAM | 1 | -10,342.1 | 2002 |
| `boise_wd63` | `13205515` | SETTLERS | 4 | -6,000.0 | 2006, 2008, 2009, 2010 |
| `boise_wd63` | `13205640` | FARMERS UNION | 2 | -3,000.0 | 2009, 2010 |
| `boise_wd63` | `13208710` | MIDDLETON | 2 | -2,500.0 | 2009, 2010 |
| `boise_wd63` | `13209990` | CANYON COUNTY | 5 | -2,500.0 | 2006, 2007, 2009, 2010, 2011 |
| `boise_wd63` | `13205641` | BOISE VALLEY | 10 | -2,200.0 | 2002–2011 |
| `boise_wd63` | `13210992` | SEBREE | 10 | -1,064.1 | 2002–2011 |
| `boise_wd63` | `99999100` | EAGLE IS CANALS | 3 | -1,044.6 | 2007, 2008, 2009 |
| `boise_wd63` | `13209482` | EUREKA #1 | 2 | -1,000.0 | 2006, 2011 |
| `boise_wd63` | `13206090` | NEW DRY CREEK | 1 | -1,000.0 | 2009 |
| `payette_wd65` | `99999901` | CASCADE UNCONTR | 1 | -79,780.9 | 1993 |
| `payette_wd65` | `99999902` | DEADWOOD UNCNTR | 1 | -39,829.6 | 1993 |
| `payette_wd65` | `13249535` | FARMERS COOP | 11 | -32,646.0 | 1993, 2002–2011 |
| `payette_wd65` | `13250552` | LOWER PAYETTE | 12 | -14,763.0 | 1993, 2001–2011 |
| `payette_wd65` | `13250220` | NOBLE | 10 | -12,423.7 | 1993, 2002–2003, 2005–2011 |
| `payette_wd65` | `13249425` | BLACK CANYON ID | 2 | -11,424.5 | 1993, 2002 |
| `payette_wd65` | `13249300` | EMMETT IRR DIST | 5 | -9,999.9 | 1993, 2002–2003, 2006, 2008 |
| `payette_wd65` | `99999908` | L PAYETTE LAKE | 5 | -2,106.0 | 2006–2008, 2010–2011 |
| `payette_wd65` | `13250232` | NICHOLS | 4 | -1,432.9 | 2001–2004 |
| `payette_wd65` | `13249736` | ENTERPRISE | 7 | -685.0 | 1993, 2001–2004, 2008–2009 |
| `payette_wd65` | `13249808` | SEITZ | 3 | -515.8 | 2002–2004 |
