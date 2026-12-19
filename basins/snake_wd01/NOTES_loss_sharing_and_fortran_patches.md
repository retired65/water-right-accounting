# Snake (WD01) network accounting: reach-loss sharing and the Fortran patches it replaces

*Notes, 2026-12-15. Network mode (`--use-gis-network`) compared against the final SNKWRAPC accounting (`SNKWRA.NAL`) for WY2010 and WY2011.*

## Summary

The GIS network model reproduces the Fortran's water accounting when it is given the Fortran's loss rule. The remaining
differences come from a short list of named policy choices. Each is a Fortran "special condition" that the network replaces
with physical routing, legal priority and natural-flow allocation.

| Storage use, network vs Fortran | Loss sharing ON (Snake default) | Loss sharing OFF (WD01 practice) |
|---|---|---|
| WY2010 | −81.4 kAF (232/277 canal groups within 10%) | **−0.4 kAF** (241/277) |
| WY2011 | −35.5 kAF (242/276) | **−12.3 kAF** (246/276) |

| Cause | WY2010 | WY2011 |
|---|---|---|
| Reach-loss sharing (natural and stored water share losses pro rata) | ≈ −81 kAF | ≈ −23 kAF |
| Ririe reach gain kept, Eagle Rock/Enterprise natural water routed, pooled credit removed | ≈ 0 (offsets) | ≈ −12 kAF |
| Everything else (structure, allocation) | ≤ 0.5 kAF | small |

These patches were not legal requirements. Most were added to fix symptoms of having no network, often after water-user
complaints. They became de facto practice because they were in the program, and each basin model did them differently.

## 1. Reach-loss sharing

**Fortran.** A losing reach's loss is a negative gain. It reduces natural flow and nothing else, even when most of the water
in the channel is stored water passing through.

Example, the May 2010 flood, Heise to Lorenzo:
- The Fortran reach 4 (Heise–Dry Bed) gain is 0 every day.
- Reach 32 (Dry Bed–Lorenzo) takes the whole loss, averaging up to **−1,363 cfs**.
- Natural flow at Lorenzo falls to 2,452 cfs while actual flow is 11,600 cfs, mostly Palisades storage.

**Network (default for the Snake).** `LosingReachLossSharing` is on. A losing reach's loss is shared in proportion to the
water carried:
- natural flow;
- stored water passing through;
- canal water entering the reach.

In the same May 2010 flood, natural flow bears about −450 to −470 cfs and storage bears the rest. Stored water seeps like
natural water. Charging the whole loss to natural users is a model convention, not a rule of law.

**Options kept in basin.json:**
- `LosingReachLossSharing`: on or off;
- `ProportionalLossReaches`: share only in the listed reaches;
- `ReservoirReachLossEnabled` and a per-reservoir `ReachLossShare`.

**Effect:** storage holders are charged about 35–80 kAF more per year than in the Fortran, and natural users downstream gain
the same amount. This is the main policy difference left.

## 2. Fortran patches replaced by network structure

| Fortran patch (SNKWRAPC) | Why it existed | Network replacement |
|---|---|---|
| **Eagle Rock credit (24-1 pt 2, 37-2; `ERC`, `RWCEX`)**. Sutter design, memo of Dec 17, 1982; identical code 2005–2014 | Willow Creek canals living on Eagle Rock water showed up as storage users. The credit was pooled, handed out in downstream order to the "miscellaneous" canals first, then Progressive Sand, then Progressive Willow. Idaho (13058515) was excluded by index. | `CanalStreamReturns`: the measured Eagle Rock end (13037977) rejoins Willow Creek. Its natural share (Eagle Rock 13037975 plus Enterprise 13037985 heads) is Willow Creek flow, allocated in priority. Progressive (13058510, 13058530) gets its own Snake water (1-156, 1-202, 1-322, 1-4006) conveyed, so it is not charged twice. |
| **Willow Creek loss split (24-1 pt 2)**: loss below Ririe split among Eagle Rock (`ERL`), natural (`WCNL`) and stored (`WCSL`); the stored part was totaled and **subtracted by hand at year end** | To stop large losses below Ririe from wiping out small summer natural flows (1982 memo) | Loss sharing in every losing reach, charged daily. No year-end hand entry. |
| **Ririe gain zeroed (`RIRL`)**: reach 24 gain set to 0 each day; season total subtracted by hand from "presumably unallocated" storage | The gain was "consistently negative" (1982) | The measured gain is kept (user decision, 2026-12-15). Losses are shared under the reservoir-loss option. Positive gain is natural inflow: WY2011 May–June, about +16 kAF. |
| **`RWCEX` cap in priority allocation**: Willow Creek natural flow capped for every reach-25 canal except Idaho | Made the pooled credit "work" | None. All Willow Creek rights take natural flow in priority. Station 13058515 storage use is now 5,235 AF vs the Fortran's 5,605 AF (WY2011). |
| **Sand Creek 12-3**: HST record 13058510 net of 13058515 | Both shares are measured at one headgate | Kept as `DiversionDerivations`. Node DIV_13058510 (Progressive) and node DIV_13058515 (Idaho) sit on Sand Creek below the head (node GAGE_13053510 = DIV_13058510 + DIV_13058515). |
| **Crosscut to Teton (24-1 pt 1, 38-1)**, **Dry Bed channel (23-1)**, **Great Western spill**, **Teton forks** | No network | Found from the graph: canal typing, channel heads, co-outflows. |
| **American Falls reach gain from Spring Creek (25-2)** | Reservoir storage change swamps the measured gain | Kept as a gain model; can be switched off (`ReachGainModels.Enabled`). |
| **Reservation Canal split (36-1 pt 4)**: 1891 non-Tribal first, then the 1867 Tribal right; Tribal volume measured at the Drop (13065500) | Decreed administration (manual 10.8) | Kept as `DiversionSplits`. WY2011 matches exactly. |

## 3. What the historical record shows

- **Sutter memo to Carlson, Dec 17, 1982** (WD01 letters binder 1977–1982, pp. 61–63). It describes the Willow Creek
  procedure:
  - the reach 25 loss split;
  - the Eagle Rock credit, given to the "miscellaneous" users first because they hold **Enterprise and Farmer's Friend** water;
  - Ririe gain zeroed and settled by hand at year end;
  - the floodway (reach 28) assumed lossless.

  It also says the deputy watermaster had to check that the Enterprise and Farmer's Friend water was really there, or
  Progressive would be overcharged.
- **Enterprise claim A01-00059 (right 1-59, 1989).** Enterprise is a separate canal from the Snake to SE¼SE¼ Sec 6 T3N R40E,
  where it **enters the Eagle Rock Canal**. It is dumped into Willow Creek and delivered by the Progressive system, and the
  lower shareholders take it from the **McGill Ditch** (SE¼SW¼ Sec 19 T3N R39E).

  In the model, the McGill Ditch is a lateral of the Progressive Willow Creek diversion (HST record 13058530). It has no
  right or record of its own.
- **Farmer's Friend.** Rights 1-10504, 1-10701 and 1-10714 (1888, about 17.5 cfs) are decreed through the Eagle Rock and
  Anderson canals.

## 4. Open items

- **Small Willow Creek canals: decided (user, 2026-12-16).** These are Roy Avery 13058310, Roy Cooper 13058370/13058380,
  Schwendiman #2 13058340, W & O Cooper 13058514, Bean 13058512, Keeler 13058508 and the small pumps.
  - They stay under strict priority. The 7-10 kAF/yr of storage they now show is water beyond their own Willow Creek rights.
  - The 1982 pooled credit and the Enterprise/Farmer's Friend assumption are treated as a no-network special condition, like
    the special conditions in the other basins.
  - Progressive's ConveyedTo stays. It is conveyance of Progressive's own Snake rights through Willow Creek, not a credit.
- **Fortran comparisons with loss sharing on** should be reported with the loss-sharing amount shown separately. The Fortran
  storage-use totals also exclude the year-end hand entries for the Willow Creek stored loss (`GT(7)`: −4,368 AF in 2010,
  −2,236 AF in 2011) and the Ririe total (`GT(6)`), and those printed totals cover only the last run segment.

## 5. Storage fill vs physical storage (user decision, 2026-12-16)

- **Fill counts in priority.** A storage right's fill counts whenever the right is in priority, even if the water is passed
  at once for flood control or another reason. It may be physically held in another (usually upstream) reservoir. If the
  reservoir or user rejects the fill, that is the user's problem, not the water right's.
- **What the model does.** Fill counters accrue in priority and are never reduced by releases; they reset only at the start of
  the year. Account balances follow the counted fill.
- **The paper-minus-physical gap is expected.** On the mass-balance chart it measures fill counted but not held in that
  reservoir. It is not an error. Example, Boise WY2011, legacy mode, monthly mean: about 35k AF in November, about 190k AF
  during the May–June flood releases, about 45k AF in October. The end-of-season gap is accepted in the STORPT reports.
- **Flood releases (option F).** When a flood release physically drops a reservoir, the stored water is taken from accounts
  junior to senior (the users' loss), and later refill that no right can take restores it. Fill counters are not touched.
- **Snake.** Snake runs in the validated storage mode, and paper equals physical storage there. Earlier ordinary runs used
  another mode and drifted about 870 kAF apart; fixed 2026-12-16.

## 6. Legal basis for storage fill: WD63 Final Order (2015) and District Court (2016)

Sources (in Downloads):
- `WD63-20151020-Amended-Final-Order.pdf` (IDWR Director)
- `WD63-20160901-District-Court-Memorandum-Decision-and-Order-re-CV-WA-2015-21376.pdf` (Judge Wildman)

**Affirmed by the court:**
- All natural flow entering a federal on-stream reservoir in priority accrues to the reservoir right. This holds even if
  the water is released for flood control or another purpose; the right is measured at the point of diversion (the dam).
- The right is satisfied at "paper fill" (in-priority accrual equals the decreed volume). After that it cannot call against
  juniors.

**Set aside and remanded:**
- The Director treated water stored after paper fill ("unaccounted for storage") as stored and used without a water right.
- The court held that this conflicts with I.C. 42-201(2). Historic pre-1971 use may have vested a constitutional right; the
  late claims 63-33732, -33733, -33734, -33737 and -33738 are pending (the Director recommended disallowance).

**Practice (Final Order paragraphs 109-111, 140, 146-147):**
- Paper fill does not mean physical fill, and it does not affect reservoir operations.
- Unaccounted-for storage is "credited back to the reservoirs in order of priority on the day of allocation". Spaceholders
  are allocated per the BOR contracts, including the 1954 Supplemental Contracts "Guarantee" (decreed in the Lucky Peak
  right). Spaceholders can receive full allocations despite flood control, and early-season charges can be cancelled.

**How the model compares (option F):**
- Fill counters accrue in priority and are never reduced by releases (affirmed points).
- Flood releases are taken from accounts junior to senior. Refill restores them in reservoir-priority (tier) order, daily
  rather than once on the day of allocation; with full refill the result is the same.
- Not modelled yet: the 1954 Lucky Peak Guarantee and the cancelling of early-season charges.
- Subsequent history (any appeal; the SRBA ruling on the late claims) has not been checked here.

## 7. Rule-effect report (2026-12-16)

`scripts/rule_effects.py` switches each choice off in turn (network mode, WY2010/2011) and writes
`basins/reports/rule_effects_summary.csv` and `rule_effects_by_station.csv`. Storage-use change with the rule off:

| Rule off | WY2010 | WY2011 | Main canals |
|---|---|---|---|
| Loss sharing | +80.4 kAF | +22.3 kAF | Twin Falls South, Aberdeen, Northside, Res Dist #2 |
| Reservoir reach-loss share (0) | +34.6 kAF | +3.4 kAF | Twin Falls South, Northside |
| Eagle Rock spill rule (removes Progressive conveyance) | +152.4 kAF | +126.5 kAF | Progressive Sand / Willow (the double charge prevented) |
| Sand Creek 12-3 derivation | 0 | +13.8 kAF | Progressive Sand |
| American Falls gain model | +8.0 kAF | +1.5 kAF | Northside, Twin Falls South |
| Fort Hall split | 0 net | 0 | 3.0 kAF moved between Reservation and Reserv Mitig |
| Boise flood option A; sliding-scale +100-year dating | 0 | 0 | affect account balances (STORPT), not storage use |

## 8. Returns, unused water and branch tails (decided 2026-12-16)

Both rules are kept; they cover different water.

- **A, user diversions (the WD1 rule).** A user is charged its full measured diversion, natural flow first, then storage. Returns and unused water are not measured. The gages see them, so they count as natural gain where they come back. SNKWRAPC 18-1 says the same: "return flow is considered a part of natural flow and thus not estimated".
- **B, branch water no user diverted.** Examples: the Dry Bed tail (gage 13038000 minus its measured users), the Eagle Rock spill 13037977 beyond Progressive's use, and the Great Western spillback 13057132. Nobody is charged for this water. It is netted out of the reach gain where it rejoins, so uncharged storage never becomes natural flow. The Eagle Rock spill keeps its natural share.
- **Exchange wells** (node subtype 4, now labelled ExchangeWell). Their pumping is netted out of the gain, as in SNKWRAPC 18-1. The Minidoka drain credit (25% of measured returns, 2003–2007) is gone.
- **Sinks** are appropriate only where the water is really used or lost. A canal end whose water returns above a gage should discharge to the river: as B if nobody was charged for it, or as A (reach gain) if it is a user's unused diversion.

## 9. Reservation Canal, Sand Creek and the Drop: Fort Hall rights (decided 2026-12-18)

**Stations.** 13060500 is the Reservation Canal head, its diversion from the Snake. 13064500 measures Sand Creek's inflow into the canal (the Fortran prints it as "SAND CREEK TO RESERVATION" but does nothing else with it). 13065500 is the Drop, the canal below the Sand Creek inflow, carrying Snake plus Sand Creek water on toward the Blackfoot River.

**Map (UpperSnake.gdb).** The canal and Sand Creek each run straight through the crossing along NHD. Each has an unmeasured branch diversion to the other:
- DIV_15221 → WRA_15222 (canal into Sand Creek);
- DIV_14903 → GAGE_13064500 → WRA_14904 (Sand Creek into the canal).

**Rights (IDWR reports).**

| Right | Owner | Priority | Limits | Points of diversion and conditions |
|---|---|---|---|---|
| 1-10223 (Tribal) | Shoshone-Bannock Tribes | 1867-06-14 | 390 cfs, 100,000 AFA (may rise to 115,000) | Snake River at the head and Sand Creek. Volume measured at the Drop. "The available inflow to the Reservation Canal upstream from the Drop, including Sand Creek, shall be counted as part of this water right up to the demand of the North and Main Canals." |
| 1-10248 (non-Tribal) | USA, trustee | 1891-12-14 | 260 cfs | Snake River. Combined with 27-11560 at most 260 cfs and 60,000 AFY. |
| 27-11560 | USA | 1914-04-04 | 260 cfs | POD Sand Creek into the Reservation Canal. Combined with 1-10248 as above. |

- None of the three decrees has a subordination condition; all conditions were searched.
- The rights numbered "1-20065" and "1-2065" in some secondary descriptions do not exist in IDWR's records.

**Decision: the Tribal right is administered at 1891-12-14, as WD1 does (user, 2026-12-18).**
- The decree date of 1-10223 is 1867-06-14, and none of the decrees has a subordination condition.
- WD1 runs the Tribal 390 cfs at 1891-12-14 anyway. The SNKWRAPC comment (36-1, part 4) calls it "THE TRIBAL 1867 RIGHT (390 CFS)", yet the WD1 rights file loads it at 1891-12-14. This is the working arrangement among the users under the 1990 agreement (the "handshake").
- The 1867 decree date remains the legal fallback in a dispute (the "threat").
- The model follows the administered priority, because its job is to reproduce how water is distributed.
- The 1867 event is kept in `rights_ledger/documented_events.csv` as `priority-off`, not applied. Change it to `priority`, and the `DiversionSplits` capped right to `1867-06-14:390`, for an 1867 run.

Effect, WY2010 (AF):

| | Fortran | 1891 (administered) | 1867 (decree) |
|---|---|---|---|
| Tribal at the head, storage | 37,618 | 29,917 | 1,423 |
| Non-Tribal at the head, storage | 731 | 2,969 | 22,004 |
| Basin storage use vs Fortran | — | −99,507 | −96,492 |

WY2011 basin storage use vs Fortran: −24,420 AF (1891) against −23,504 AF (1867).

- The non-Tribal 260 cfs is decreed at 1891, so it is junior to the Snake rights of 1868–1890.
- The Tribal right is held to 390 cfs (`DiversionSplits` cap) and 100,000 AF counted at the Drop.

**How it is modelled (network mode).**
- **Sand Creek inflow.** The inflow is a diversion at DIV_14903, set from the measured 13064500. On days without a record it falls back to Drop − head, a minimum, since non-Tribal deliveries and losses on the upper canal come out of the same difference. See `CanalStreamExchanges` in basin.json.
- **Tribal right.** DIV_14903 is in combined group 34 with the head (13060500), so the Tribal right serves both; its storage shortfall rolls up to 13060500.
- **Non-Tribal rights.**
  - The non-Tribal Snake rights (1891-12-14 260 cfs, 1890-02-21 lines) are not shared with DIV_14903 (`CombinedRightsNotShared`).
  - 27-11560 is added at DIV_14903 (documented `add` event).
  - 1-10248 and 27-11560 share 260 cfs and 60,000 AF (`CombinedRateRights`).
- **Fill order.** The Tribal and non-Tribal 260 cfs share the 1891-12-14 date; the head split takes the non-Tribal first at equal priority (as the Fortran does).

**Physical estimate.**
- The exchange is taken from the records: Sand Creek → canal = 13064500. Canal → Sand Creek = head + Sand Creek inflow − Drop, when positive.
- WD1's manual instead treats head − (Drop − 13064500) as non-Tribal delivery and loss on the upper canal. That alternative is still open; it is small (about 4 kAF in WY2010).

**Not modelled.**
- The 1-10223 limit "up to the demand of the North and Main Canals". The model has no separate figure for that demand.
- The WD1 "Sand Creek Exchange" credit to the North Side Canal Company. The SNKWRAPC Fortran has no calculation for it, so it was presumably done outside the program.

## 10. American Falls reach gain from Spring Creek (reviewed 2026-12-18)

**Method.** This is SNKWRAPC section 25-2, reproduced in network mode by `ReachGainModels` in basin.json and `UnifiedAccountingEngine.cs`.
- The Blackfoot → Neeley gain is 5.2 × Spring Creek at Sheepskin Rd (13075983) + 970 cfs, less phreatophyte ET.
- Each day the difference between the measured (water-budget) gain and that estimate is added to a running total, CAFGD.
- The day's gain is corrected by 0.0001 × |CAFGD| × CAFGD, and CAFGD is reduced by the same amount: a quadratic pull-back.
- The diagnostic `IDWR_DBG_GAINMODEL=1` prints each day's values (GAINMODEL lines).

**Source: Kjelstrom, USGS WRI 87-4063 (1988)**, "Estimates of gains and losses for reservoirs on the Snake River from Blackfoot to Milner" (the user's copy is `Downloads/report (1).pdf`).
- **Average ungaged inflow:** 2,690 cfs (1912–83), about 94% of it springs and seepage.
- **Daily budgets are unreliable:** 0.01 ft of reservoir stage changes the estimated inflow by 250–500 cfs (wind and waves), so monthly budgets or an index are used.
- **Regression RMSEs:**

  | Predictor | Period | RMSE |
  |---|---|---|
  | Well 5S-31E-27ABA1 water level | 346 months, 1952–82 | 290 cfs (260 with the 1979 capacity table) |
  | Spring Creek, monthly | Aug 1980–Sep 1982 | 332 cfs |
  | The same well | Aug 1980–Sep 1982 | 294 cfs |
  | Danielson Creek | 14 months | 322 cfs |
  | Danielson Creek + Spring Creek | 14 months | 264 cfs |

- **Gage records reanalyzed** for the 12 of 26 months with large residuals; shifts were changed in 6 of them (5 at Neeley, 1 at Blackfoot), by 1–3%.
- **Equation (3), after that reanalysis:** Q = 2,140 + 6.90 × (Spring Creek − 250) = 415 + 6.90 × Spring Creek. WD01's 970 + 5.2 × Spring Creek is a later recalibration, not in this report.
- **Spring Creek's share:** the Sheepskin Rd gage carries about 15% of the ungaged inflow; the old miscellaneous measurement site (1926–78) about 20%.
- **Lake Walcott and Milner Lake:** average net gains of 245 and 290 cfs (1951–83).
- **Not in this report:** the figures sometimes quoted for a 1989 WD01 recheck (SE 320 cfs, r = 0.42, R² ≈ 0.17). Those need the WD01 1988–91 memos.

**Fit on our data (network mode, WY2010 / WY2011).**

| | WY2010 | WY2011 |
|---|---|---|
| Daily RMSE, measured vs Kjelstrom | 425 cfs | 462 cfs |
| R² (Spring Creek vs measured gain) | 0.10 | 0.31 |
| Monthly-mean RMSE | 385 cfs | 357 cfs |
| Bias (the equation runs high) | 268 cfs | 228 cfs |
| Drift correction removed | 192 kAF | 162 kAF |
| Allocated gain vs measured, annual | within 2.3 kAF | within 3.6 kAF |

- The method gives a smooth daily gain with the correct seasonal total. The daily shape comes from the equation, not from Spring Creek's real variation.
- Worst misses: June 2010 (measured about 3,000 against 2,000 cfs; runoff and returns) and early August 2011 (measured 800–1,250 against 2,000–2,400 cfs; likely stage noise).
- The steady bias suggests refitting the slope and intercept to recent years, or trying Kjelstrom's equation (3). That is a WD01 method choice; nothing has been changed.

**Three-way comparison and decision (user, 2026-12-18): use the normal reach gain.**

Storage use against the Fortran:

| | WY2010 | WY2011 |
|---|---|---|
| A, Spring Creek model + drift correction | −99,507 AF | −24,420 AF |
| B, normal reach gain, the Fortran's 15-day average | −91,308 AF | −22,918 AF |
| C, normal reach gain, 30-day average | −101,930 AF | −19,718 AF |

- **B against A:** natural flow allocated moves by −8.1 kAF (WY2010) and −1.5 kAF (WY2011), about 0.3% and 0.2% of total storage use. Only canals below American Falls are affected: Twin Falls South −2.5, North Side −2.2, Milner-Gooding −1.6 kAF in WY2010; under 1 kAF each in WY2011.
- **C** (a longer window) smears real changes and does no better.
- **Decision:** B. Both methods are estimates of a fuzzy quantity.
  - The Spring Creek regression was refit by WD01 without documentation, needs a heavy correction (about 160–190 kAF a year) and can drift unnoticed.
  - The normal reach gain is the same measured water budget used on every other reach, averaged over 15 days as the Fortran does.
- **Setting:** `ReachGainModels` for 13077000 is `"Enabled": false` (kept for comparison runs).
- `GainAveragingDaysByGage` can override a reach's averaging window if it is ever wanted.


**Smoothing test (2026-12-18), American Falls reach, raw daily water-budget gain WY2005–2011.**
- Produced by `IDWR_DBG_RAWGAIN=13077000`; analysed by `scripts/gain_smoothing_test.py <folder of raw_<year>.csv>`.
- The raw daily gain is very noisy: day-to-day changes average 1,214 cfs. The Kalman fit puts the measurement noise near 860 cfs against real level changes of about 47 cfs a day, consistent with Kjelstrom's 250–500 cfs per 0.01 ft of reservoir stage.

| Method | Monthly-mean error (cfs) | Day-to-day roughness (cfs) | Annual total off (kAF/yr) | In season? |
|---|---|---|---|---|
| Trailing 15-day average (current, = Fortran) | 133 | 94.5 | 10.3 | yes |
| Seasonal curve (2 harmonics, fit on the other years, shifted to the year's total) | 264 | 2.3 | 0.0 | yes |
| Kalman filter, one-sided | 158 | 53.5 | 13.9 | yes |
| Kalman smoother, two-sided | 122 | 7.8 | 0.1 | end-of-year only |

Monthly-mean error is measured against the raw monthly means, where stage noise mostly averages out.

**Conclusions.**
- A seasonal curve (or any regression) follows real year-to-year changes poorly.
- In season, the trailing 15-day average is the best one-sided method; keep it.
- For final end-of-year accounting, a two-sided smoother (or a centered 15-day average) would be smoother and keep the annual total exact. The gain over the trailing average is small (133 → 122 cfs), so it is low priority and not implemented.

**Averaging window and gain noise (2026-12-18).**

*American Falls.*
- The inflow lag Blackfoot → Neeley is right as it is: 1 day gives the least noise (832 cfs, against 900 at 0 days and 992–1,448 at 2–4 days), so timing is not the noise source.
- The daily noise is about 700–1,000 cfs at every flow, so it is not proportional to river flow. Fitted, it is three short-lived parts: contents-type (differenced) error about 360 cfs, a 1-day correlated error about 590 cfs, and white error about 420 cfs.
- The gage error that drifts slowly with stage (about ±10%, per the user) cannot be told from a real change in the gain, and no averaging window removes it.
- Total error of the trailing N-day mean (noise left + lag cost): 883 (1 day), 396 (7), 345 (10), 309 (15), 301 (20), 305 (30) cfs. Any window from about 10 to 15 days is reasonable; longer windows are not justified.

*Why reach gains are noisy.* The gain is a small difference of big measured flows, so the errors of every term add (in quadrature), and the largest flows dominate. Reservoir reaches add the storage-change error.

*All 26 reaches.*
- Raw gains WY2005–2011 from `IDWR_DBG_RAWGAIN=all`; analysed by `scripts/reach_gain_window_test.py <folder>`.
- Most reaches gain little from averaging (within 10% of their best at 1–5 days).
- Where averaging barely helps, the error is persistent gage or reservoir error, not daily noise: Jackson 13011000 about 1,080 cfs, Alpine 13022500 about 1,190, Palisades/Irwin 13032500 about 810, Idaho Falls 13057000 about 760.
- Reservoir reaches with real daily noise benefit up to about 10–15 days: American Falls 15 (now 15), Lake Walcott 10 (now 7), Milner 10 (now 7). No reach needs 30.

*Decision.* The current windows are kept. Optional small changes (not made): American Falls 15 → 10; Walcott, Milner and near-Blackfoot 13069500 → 10. The larger accuracy problem is the persistent gage and reservoir error at Jackson, Alpine, Palisades and Idaho Falls, which needs gage-record review (like Kjelstrom's shift reanalysis), not a window change.

**Year-end check: centered vs trailing averaging (2026-12-18).**

*Method.* Each reach keeps its own window; only the timing changes: centered on the day rather than trailing. A trailing N-day mean describes the gain about (N − 1)/2 days earlier.
- Centered gains are built by `scripts/make_centered_gains.py` from an `IDWR_DBG_RAWGAIN=all` run.
- They are fed back through the test-only setting `IDWR_GAIN_OVERRIDE=<csv>`, which replaces the averaged gains; it is off unless set.

*Results.*

| | WY2010 | WY2011 |
|---|---|---|
| Storage vs Fortran, trailing (current) | −91,308 AF | −22,918 AF |
| Storage vs Fortran, centered | −87,388 AF | −34,113 AF |
| Natural allocated, centered − trailing | −3.8 kAF | +11.6 kAF |

- *Timing, WY2010:* +11.9 kAF in May and +5.7 kAF in June, while the gain was rising; −25.8 kAF in July, while it was falling. The trailing average reads low on a rising gain and high on a falling one.
- *Twin Falls Southside 13087500 is short-changed by the trailing lag in both years:* +4.4 kAF (WY2010) and +10.3 kAF (WY2011) under centered averaging.
- *Other WY2010 changes:* South Side Minidoka 13080500 +3.6, North Side Minidoka 13080000 +2.4, Aberdeen-Springfield 13061610 +3.3, Milner-Gooding 13086530 −3.6, North Side Crosscut 13086520 −2.8, North Side Main 13087000 −2.3, Reservation 13060501 −2.5 kAF.
- *Who is affected:* the effect falls mostly on the juniors below American Falls, where the windows are longest. It is about 1% of a canal's natural allocation. The 7-year test below finds the seasonal bias at these reaches small (under 10 cfs), so the WY2010–2011 shifts are mostly those years' timing, not a fixed pattern.

*Use.* As evidence of what the averaging lag costs each user, not as the accounting method (user, 2026-12-18): it is after the fact, and IDWR may not want it. Ways it could improve real time:
1. Choose each reach's trailing window by how well it tracks the centered gain over past years.
2. A seasonal lag correction.
3. A rolling settlement about half a window later.
4. A year-end settlement of storage accounts.

**Real-time options tested against the centered gain (2026-12-18, WY2005–2011).** Each year is judged with settings taken from the other years only (`scripts/realtime_gain_options_test.py <folder of rawall_<year>.csv>`).

| Error against the centered gain, basin root-sum-square | Current windows | Option 1: window chosen | Option 2: seasonal lag correction |
|---|---|---|---|
| Reference: centered 15-day | 1,086 cfs | 973 cfs | 1,090 cfs |
| Reference: centered 7-day | 790 cfs | 733 cfs | 790 cfs |

- **Option 1 is circular.** It improves the error by about 7–10%, but the window it picks follows whatever smoothing is called the truth: about 5–10 days against a 15-day reference, about 3–4 days against a 7-day one. It cannot settle the window on its own.
- **Option 2** removes the seasonal bias but does not reduce the error, because the bias is small next to the day-to-day error.
  - Seasonal bias, Apr–Jun / Jul–Sep: about −50 / +50 cfs at Jackson 13011000 and Palisades 13032500; under 10 cfs at American Falls, Walcott and Milner.
- **Conclusion:** neither option is worth adopting. The current trailing windows stay. The centered year-end run remains the way to measure what the lag did in a given year.


**American Falls window set to 10 days (user, 2026-12-18).**
- Setting: `GainAveragingDaysByGage` { "13077000": 10 } in basin.json; the Fortran uses 15.
- Why: the 10-day window lags about 4.5 days instead of 7. Its total error is about the same (345 against 309 cfs in the window analysis above).
- Storage vs Fortran: WY2010 −93,330 AF (was −91,308), WY2011 −22,664 AF (was −22,918).
- The other reaches keep their Fortran windows.

**Where the trailing lag does damage, WY2005–2011 (2026-12-19).**

*Method.* Current settings (American Falls 10 days), trailing against centered, with station, reservoir and storage-account exports. Scripts: `scripts/lag_damage_by_season.py` and `scripts/lag_damage_accounts_windows.py`.

*Caveats.*
- ~~In WY2005–2007 and WY2009 the Fortran input averaged only the American Falls reach~~. Wrong: the engine had not found those years' control file (section 11). Superseded by the rerun below.
- WY2005–2009 network storage totals are not yet validated against the Fortran.
- `--verify-rpt` and `--export-timeseries` cannot be combined in one run (the exports come out empty).

*Diverters: mostly the falling end.* Gross daily differences over seven years:

| Season | Under-allocated (lag withheld natural flow) | Over-allocated (phantom natural flow) |
|---|---|---|
| Apr–Jun | 78.5 kAF | 66.6 kAF |
| Jul–Sep | 154.7 kAF | 172.6 kAF |

- The irrigation season is more than twice the spring: about 47 kAF a year.
- Largest monthly nets: July 2010 −25 kAF, August 2008 −15, June 2006 and 2007 −11 to −13.

*Reservoir accrual: the rising end and winter.*
- Oct–Mar +252 / −286 kAF; Apr–Jun +281 / −237; Jul–Sep about 0.
- It nearly cancels. Seven-year net: Walcott 13081000 +12.6 kAF, Jackson 13010500 −4.5, American Falls 13076500 −3.5. WY2008 was the largest year.

*Canals, seven-year net natural flow (centered − trailing):*
- Twin Falls Southside +14.3 kAF (−3.6 Apr–Jun, +17.9 Jul–Sep).
- Milner-Gooding −4.5; North Side Minidoka +2.8; Reservation 13060501 −2.5 and 13060500 +1.8; Peoples −2.2; Burgess −1.6; Aberdeen-Springfield −1.4.

*Year-end storage accounts.* About 86 kAF moved between accounts over seven years (about 12 kAF a year). Net, centered − trailing:
- Uncontracted system space (T99) −54.4 kAF: the lag leaves storage nobody was charged for here. It is a net gain from two large years; it lost a little in the other five.
- Mitigation Inc. Ririe (T8) +31.6 kAF, in one year.
- Twin Falls Southside +19.0 (T9 + T1); North Side Minidoka +6.7; Aberdeen-Springfield +5.9; North Side Main −2.5; South Side Minidoka −1.8.

*American Falls window sweep.* WY2010–2011, against the same centered reference. Gross kAF of diversion natural flow off the reference:

| Window (days) | WY2010 Jul–Sep | WY2010 total | WY2011 Jul–Sep | WY2011 total |
|---|---|---|---|---|
| 5 | 79.7 | 134.0 | 31.9 | 32.1 |
| 7 | 82.6 | 132.0 | 36.9 | 37.0 |
| 10 | 85.4 | 136.0 | 37.7 | 37.8 |
| 15 | 90.3 | 144.7 | 42.8 | 43.0 |

- Shorter is better, mainly in the irrigation season; 5–7 days does best.
- The user wants the window as small as possible to limit the curve shift. 7 (or 5) days is supported but not yet set.
- The report PDF has this as section 9.

**American Falls window set to 7 days (user, 2026-12-19).**
- Setting: `GainAveragingDaysByGage` { "13077000": 7 }. It was 10 on 2026-12-18; the Fortran uses 15.
- Why: the user wants the smallest window that keeps the noise acceptable, to limit the curve shift. 5–7 days tracked the centered reference best.
- Storage vs Fortran: WY2010 −95,334 AF, WY2011 −23,166 AF (10 days: −93,330 / −22,664).

## 11. The year's WRA control file and not-measured reaches (2026-12-19)

*Problem.* Network mode read the reach timing (LAG, IDA) only from `SNKWRA.IND`. The control file has other names in earlier years:
- WY2005–2006: `SNKAyy.WRAIND` (with `SNKAyy.DPL/.EPL/.RTS`);
- WY2007: `SNKWRAasof0820.IND` (the full set is under `PRELIMINARY/`);
- WY2009: there is no control file at all.

In those years the model ran with no lags and no gain averaging. It also ignored the not-measured flags (ICF = 1).

*Effect.*
- In WY2005 and 2006 the control file flags reach 21, Lorenzo → Menan, as not measured, and the Menan gage 13057000 record is partial (134 and 131 days missing; in WY2006, July onward).
- The Fortran (SNKWRA14 section 22-1) estimates a flagged reach's outflow as inflow less diversions; its gain goes to the reach below. It also uses the previous day's value for a missing reach record.
- The engine counted the missing days as zero flow. In July–August 2006 that gave Menan a gain of about −6,500 cfs and the reach below +7,600 cfs, cutting natural flow to every right above Menan (Burgess, Farmers Friend, Harrison, Eagle Rock, St Anthony Union and others).

*Fix (`NetworkReachDeriver.ForYear`).*
- The control file is found under any of these names, read with `LegacySnkwraModel.LoadReachControl` (the reach section only).
- Reach-end gages it flags as not measured are treated as unmeasured, so the reach merges with the one below.
- The full legacy inputs (gage chain, accounting stations) are still read only where `SNKWRA.IND` and `SNKWRA.DPL` exist.
- The test-only setting `IDWR_TIMING_DIR=<folder>` borrows the reach timing from another year when a year has no control file.

*Storage vs Fortran, before → after:*

| Water year | Before | After |
|---|---|---|
| 2005 | +635 kAF | +86 kAF |
| 2006 | +775 kAF | +66 kAF |
| 2007 | +41 kAF | +6 kAF |

WY2008, 2010 and 2011 are unchanged. WY2009 (+240 kAF) is still open: it has no control file and no missing reach-end gages, so the cause is different.

*Correction.* Section 10 and the report said the Fortran "averaged only American Falls" in WY2005–2007 and 2009. That was wrong: the engine had not found the control file. The lag-damage study is being rerun with this fix.

**Lag-damage study rerun after the control-file fix (2026-12-19).** Current settings: American Falls 7 days. Supersedes the WY2005–2011 numbers in section 10. Storage vs Fortran, trailing: WY2005 +86, 2006 +66, 2007 +6, 2008 −7, 2009 +240 (still open), 2010 −95, 2011 −23 kAF.

*Diverters, gross over seven years:*

| Season | Under (lag withheld) | Over (phantom natural flow) | Gross |
|---|---|---|---|
| Apr–Jun | 105 kAF | 87 kAF | 193 kAF |
| Jul–Sep | 182 kAF | 251 kAF | 432 kAF |

- The irrigation season is still more than twice the spring, and phantom natural flow is the larger error there.
- Largest monthly nets: July 2010 −26 kAF, July 2005 −15, July–August 2008 −11 to −12.

*Reservoir accrual:* Oct–Mar +371 / −411 kAF; Apr–Jun +576 / −485; Jul–Sep about 0. Seven-year net: Walcott +23.4, Island Park +11.3, American Falls +5.2, Henrys Lake −3.8, Palisades −3.1 kAF.

*Canals, seven-year net natural flow:*
- Reservation 13060501 −5.7 kAF; North Side Crosscut −4.5; Great Western −4.0; Milner-Gooding −3.7; Peoples −3.4; Idaho Canal (13057145) +3.4; Porter −2.9; Butte Market Lake −2.8; North Side Main −1.6.
- Twin Falls Southside −0.3: its earlier +14.3 kAF came mostly from the broken years.

*Accounts:* 93 kAF moved over seven years (about 13 kAF a year).
- Uncontracted system space (T99) −48.6 kAF (4 years one way, 3 the other).
- Mitigation Inc. (T8) +31.6 kAF.
- Twin Falls Southside T9 + T1 +19.0 kAF. Its loss comes through reservoir fill timing, not its canal's natural flow, and it is still the largest single loser.
- Aberdeen-Springfield +5.3; North Side Minidoka +4.2; Idaho Canal T4 +3.5; Great Western T4 −2.7; South Side Minidoka −2.0 kAF.

*Window sweep:* unchanged (WY2010–2011 are not affected by the fix).


## 12. Storage-right volumes and starting fill by year (2026-12-19)

*Problem.* Snake storage-right volumes (American Falls 1,512,918 AF, Jackson 1913 409,190 AF, ...) are read from the year's `SNKRRT.IND`, which WY2005, 2006 and 2009 do not have.
- In those years `ParseRts` fell back to six default caps written for the **Boise** basin: Jackson 1906 260,624; Lake Walcott 11,600; Jackson 1910 413,770; Jackson 1913 228,169; Henrys Lake 36,260; Palisades WWS 36,201.
- Island Park 1921, American Falls WWS, American Falls 1921 and the later rights had **no limit**.

*Effect (WY2009).* American Falls kept claiming natural flow into June, while the Fortran showed every storage right full.
- 15 June 2009: after the seniors, Jackson 1913 (5,503 cfs), Island Park 1921 (747) and American Falls 1921 (15,173) took the last natural flow on the path to Milner.
- That left none for Res Dist #2's 1921-03-30/04-01 rights (one day junior to American Falls) or A&B's 1939 right.
- Res Dist #2 natural flow for the season: 10 kAF in the model against 234 kAF in the Fortran. (Found with a temporary right-by-right debug print, since removed.)

*Fix (`LegacySpaceholderLoader.LoadSnakeStorageRightCaps`).* With no `SNKRRT.IND`, the volumes are read from the year's legacy report: the first daily page's "PRIORITY RESERVOIR AF RIGHT AF STORED" table (`ReadRptRightTable`).

*Storage vs Fortran, before → after:*

| Water year | Before | After |
|---|---|---|
| 2005 | +86 kAF | −1.5 kAF |
| 2006 | +66 kAF | −97.5 kAF |
| 2009 | +240 kAF | +2.0 kAF |

WY2007, 2008, 2010 and 2011 have `SNKRRT.IND` and are unchanged.

WY2006 is now about as far below the Fortran as WY2010 (−95 kAF). That looks like a shared remaining difference; the earlier near-match was hiding it.

*Starting fill, open.* The storage-right fill counters start from the 1 November reset file only when its name has "11-01-yyyy" (WY2011).
- Other years start at zero: WY2007 `SNKSYS20061101.IND` and WY2008 `SNKSYSNov07Startup.IND` are not matched, and WY2005, 2006 and 2009 have no such file. WY2010 uses its run-spec start.
- The 2008 file agrees with the Fortran report's first-day AF STORED, so the values are right. But a trial loading them (or the report's first-day values) made WY2007 −80, WY2008 −61 and WY2009 −49 kAF.
- How the engine counts the starting fill against each right therefore differs from the Fortran (perhaps the Sep 15 / Nov 1 reset rule, or what "stored" counts). That needs its own review before these files are used.

*Also noted:* the Fortran's Minidoka North/South and North Side group report all the group's storage on Minidoka North and Northside, and show Minidoka South and NS Crosscut as all natural flow. The engine splits within the group differently. Group totals are what to compare.
