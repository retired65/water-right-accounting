using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

public record ReservoirFillTierDefinition(int FillOrderRank, int Tier, string ReservoirName, string PriorityDate, double CapacityAf, string OfficialWaterRight = "");
/// <param name="CanalInflowStns">Measured canal ends that empty into the reach (e.g. the Crosscut into the Teton, the Eagle Rock Canal into Willow
/// Creek): water already diverted upstream, so it is netted out of the reach gain like a return flow and is not natural flow of the reach.</param>
/// <summary>How water a canal carries into another river is charged (network mode). "CreditHead": the head diversion's storage use is
/// reduced by what the canal delivers (flows at <see cref="DeliveredAt"/>, plus the head's diversion less the flow at
/// <see cref="BranchedAboveGage"/>: water branched off to other lands before that gage), so the head is charged its canal loss (WD01
/// Crosscut, SNKWRAPC 16-2 / 38-1). "CreditReceivers": the delivered flow is credited to <see cref="Receivers"/> in order against their
/// diversion not met by natural flow, so they are not charged storage for it (WD01 Eagle Rock credit, SNKWRAPC 24-1 / 37-2).</summary>
/// <summary>A modelled gain for a reach whose measured residual is dominated by a large reservoir's storage change (network mode): gain =
/// Slope x flow at <see cref="IndexStation"/> + Intercept (cfs), nudged each day toward the reach's measured (averaged) gain by
/// DriftRate x the running difference, which is then reduced by the same amount (WD01 American Falls: 5.2 x Spring Creek + 970,
/// SNKWRAPC 25-2 modified Kjelstrom). Applies to the derived reach ending at <see cref="DownstreamGage"/>.</summary>
/// <summary>A canal channel that leaves the river, serves diversions along its path and rejoins the river downstream, with its head flow
/// measured (network mode): the part not diverted along the channel (head flow - the channel's diversions) leaves the head's reach and
/// re-enters the river where the channel rejoins, as non-natural inflow (WD01 Dry Bed: SNKWRAPC 23-1 adds the Dry Bed flow in excess of
/// the Dry Bed canals to the Heise reach gain and deducts it from the Menan reach). The path is the BranchDiversionChannel edges from
/// <see cref="HeadNode"/>.</summary>
public sealed class CanalChannel
{
    public string HeadNode { get; set; } = "";
    public int HeadGage { get; set; }
    public string? Note { get; set; }
}

/// <summary>A <see cref="CanalChannel"/> resolved on the graph-derived reaches (set by NetworkReachDeriver).</summary>
public sealed class ComputedCanalReturn
{
    public int HeadGage { get; set; }
    public List<int> DiversionStations { get; set; } = new();
    public int FromReach { get; set; }
    public int ToReach { get; set; }
}

/// <summary>Network mode: an unmeasured turnout on a canal whose diversion follows from the measurements around it (found by the reach
/// deriver): "between" = the measurement above it on its own canal (a head diversion record or a canal gage) less the gage below it;
/// "into" = the gain of the measured canal it delivers into (gage below less gage above). Not below zero; the canal head's own
/// diversion keeps the remainder. WD01 Crosscut: 16B = head - middle gage + South Branch Fall River gain across the Crosscut.</summary>
public sealed class ComputedTurnout
{
    public string NodeId { get; set; } = "";
    public int Station { get; set; }
    public string Kind { get; set; } = "between";
    public int PlusStn { get; set; }
    public bool PlusIsDiversion { get; set; }
    public int MinusStn { get; set; }
    public int? ParentStn { get; set; }
}

public sealed class ReachGainModel
{
    /// <summary>False: the reach's gain is computed from its gages like any other reach (the model is kept in the file but not used).</summary>
    public bool Enabled { get; set; } = true;
    public int DownstreamGage { get; set; }
    public int IndexStation { get; set; }
    public double Slope { get; set; }
    public double InterceptCfs { get; set; }
    public double DriftRate { get; set; } = 0.0001;
    public string? Note { get; set; }
}

/// <summary>One step of a right's seasonal rate: from legacy (non-leap) day of year <see cref="FromDoy"/> the right's rate is <see cref="Cfs"/>.</summary>
public record RateStep(int FromDoy, double Cfs);
/// <summary>Network mode: a right (station + RTS special code IV) whose rate changes by day of year, e.g. WD01 Res Dist #2's 1921 rights
/// (SNKWRAPC 29-2 IV=10/11). Before the first step the decreed rate applies.</summary>
public record RightRateSchedule(int Station, int SpecialRuleCode, List<RateStep> Steps, string Note = "");
/// <summary>Network mode: a right (station + RTS special code IV) used by another canal. Its natural flow is limited at the original
/// point of diversion and along the river down to the receiving canal (WD01 SWID 1895 rights to Minidoka, Twin Falls South and Milner
/// Low Lift, SNKWRAPC 29-3 / 37-1 part 8).</summary>
public record RightTransfer(int FromStn, int SpecialRuleCode, int ToStn, string Note = "");

/// <summary>One measured headgate whose water rights belong to two parties, reported as two diversions (network mode; WD01 Reservation
/// Canal, WD01 manual 10.8 / SNKWRAPC 36-1 part 4). Natural flow goes to the head's rights in priority order, the split part's rights ahead
/// of the capped part's at the same priority (the junior non-Tribal 260 cfs is delivered before the Tribal 390 cfs). The capped part
/// (<see cref="HeadStation"/>) takes the next <see cref="CapCfs"/> of the diversion; the split part (<see cref="SplitStation"/>) takes the
/// rest, including any storage beyond the cap. The capped part's volume is counted at <see cref="CappedVolumeGage"/> less the split part's
/// delivery (the Tribal 100,000 AF counted at the Drop). Once the capped rights reach their volume, the whole diversion is the split part's.</summary>
public sealed class DiversionSplitRule
{
    public int HeadStation { get; set; }
    public int SplitStation { get; set; }
    /// <summary>Rights of the head station that belong to the capped part, as "yyyy-MM-dd:cfs".</summary>
    public List<string> CappedRights { get; set; } = new();
    public double CapCfs { get; set; }
    public int? CappedVolumeGage { get; set; }
    public string? Note { get; set; }
}

/// <summary>A measured canal end that rejoins a stream as ordinary flow (network mode): the part of its flow matching the head diversion's
/// natural share (previous day's allocation) is natural supply of the reach it enters, available to that reach's rights in priority like any
/// tributary; the rest (stored water) stays netted out of the gain as before. Replaces SNKWRAPC 24-1/37-2's Eagle Rock credit (user, 2026-12-15).</summary>
public sealed class CanalStreamReturn
{
    public int CanalEnd { get; set; }
    public int HeadStation { get; set; }
    /// <summary>All heads feeding the canal end (e.g. Eagle Rock and Enterprise); the natural share is their combined natural / diversion.
    /// Empty: <see cref="HeadStation"/> alone.</summary>
    public List<int> HeadStations { get; set; } = new();
    public IEnumerable<int> Heads => HeadStations.Count > 0 ? HeadStations : new[] { HeadStation };
    /// <summary>Diversions the canal water is conveyed to through the stream (the head's rights' owner, e.g. Progressive): before allocation the
    /// part of the canal flow they still need beyond their own stream natural flow (previous day) is set aside for them; after allocation it
    /// covers their diversion not met in priority, so it is not charged twice. Only the rest of the canal water's natural part is stream flow.</summary>
    public List<int> ConveyedTo { get; set; } = new();
    /// <summary>Canal heads that carry the conveyed-to owner's river rights (e.g. Progressive's Snake rights at the Eagle Rock / Anderson
    /// heads, combined group 1B). Allocation stays physical, but storage is charged only up to the owner's downstream need: the heads' diversion less the
    /// owner's part of the canal end's spill (the other heads' diversion is taken to reach the spill; an unmeasured canal tail is taken as
    /// used), plus the part of that spill the conveyed-to diversions need beyond their own stream natural flow. Storage above the need is
    /// waived; unneeded natural flow returns to the stream with the spill (user, 2026-12-16).</summary>
    public List<int> NeedLimitedHeads { get; set; } = new();
    /// <summary>Branch rights (user, 2026-12-16): the canal heads are pure conveyance with no rights of their own. The rights decreed at
    /// the heads (filed under <see cref="BranchRightDelivery.FromStation"/>) are held by the owner's diversions downstream: each right is
    /// checked against river natural flow at the origin head in its own priority, its take debits the river from the head down, and the
    /// water is routed through the canal (and spill) to the receiving diversion. Storage is charged where the water is used.</summary>
    public BranchRightDelivery? BranchRights { get; set; }
    public string? Note { get; set; }
}

public sealed class RightStationOverride
{
    public int FromStation { get; set; }
    /// <summary>yyyy-MM-dd</summary>
    public string PriorityDate { get; set; } = "";
    public int ToStation { get; set; }
    /// <summary>Optional corrected rate (cfs); 0 keeps the file's rate.</summary>
    public double RateCfs { get; set; }
    public string? Note { get; set; }
}

public sealed class SharedDiversionUser
{
    public string UserId { get; set; } = "";
    public List<string> PriorityDates { get; set; } = new();
    public List<int> Receivers { get; set; } = new();
    public string? Note { get; set; }
}

public sealed class BranchRightDelivery
{
    /// <summary>The station the head rights are filed under (e.g. 13037505 for Progressive's Snake rights).</summary>
    public int FromStation { get; set; }
    /// <summary>The head where the rights are checked against river natural flow (e.g. 13037975 Eagle Rock).</summary>
    public int OriginStation { get; set; }
    /// <summary>The measured heads carrying the owner's water (their diversion is conveyance). The owner's unmeasured canal use is
    /// calculated as these heads' diversion less the owner's part of the canal end's spill, and booked at these heads.</summary>
    public List<int> HeadStations { get; set; } = new();
    /// <summary>Measured receiving diversions reached through the canal end's spill (e.g. Progressive's Willow Creek headgates); together
    /// they receive at most the owner's part of the spill.</summary>
    public List<int> Receivers { get; set; } = new();
    /// <summary>Priority dates (yyyy-MM-dd) of rights filed at the head that belong to other owners with no identified receiving diversion;
    /// they are left unused (e.g. Farmer's Friend 1-10504, 1888-01-18).</summary>
    public List<string> ExcludePriorityDates { get; set; } = new();
    /// <summary>Priority dates (yyyy-MM-dd) of rights at the head that serve only the calculated (unmeasured) canal use, not the spill
    /// receivers (e.g. Farmers Friend 1-10504/1-10701, delivered through the Anderson and Eagle Rock canals with no identified diversion).</summary>
    public List<string> ResidualOnlyPriorityDates { get; set; } = new();
    /// <summary>Water users of the shared heads (stage 3 of the water-user approach): each owner's rights filed at <see cref="FromStation"/>,
    /// selected by priority date (empty = every right not claimed by another user), serve that owner's measured receiving diversions
    /// (capped together at the owners' part of the canal end's spill) and the heads' calculated canal use. Replaces Receivers /
    /// ResidualOnlyPriorityDates when given.</summary>
    public List<SharedDiversionUser> Users { get; set; } = new();
    public SharedDiversionUser? UserOf(DateOnly priority) =>
        Users.FirstOrDefault(u => u.PriorityDates.Contains(priority.ToString("yyyy-MM-dd"))) ?? Users.FirstOrDefault(u => u.PriorityDates.Count == 0);
    public IEnumerable<int> AllReceivers => Users.Count > 0 ? Users.SelectMany(u => u.Receivers).Distinct() : Receivers;
}

public sealed class CanalDeliveryRule
{
    public string Mode { get; set; } = "CreditHead";
    public int HeadStation { get; set; }
    public List<int> DeliveredAt { get; set; } = new();
    public int? BranchedAboveGage { get; set; }
    public List<int> Receivers { get; set; } = new();
    public string? Note { get; set; }
}

public record ReachDefinition(int ReachIndex, string Name, int UpstreamGageStn, int DownstreamGageStn, List<int> TributaryInflowStns, int? ReservoirStn, int LagDays = 0, double MaxReconcilableLossAf = double.PositiveInfinity, List<int>? CanalInflowStns = null, int OutletLagDays = 0, List<int>? CanalOutflowStns = null, List<int>? CoOutflowStns = null);
/// <param name="ReachLossShare">Network mode: the fraction (0 to 1) of a losing reach's loss assigned to this reservoir before the rest is
/// shared with the water carried; null uses the basin's ReservoirReachLossToReservoir.</param>
public record ReservoirDefinition(int StationId, string Name, int PriorityTier, int ReachIndex, double ContractCapacityAf, List<AreaCapacityPoint>? AreaCapacityCurve = null, double? ReachLossShare = null);
public class LegacyEvaporationConfig
{
    public int PanReservoirStn { get; set; }
    public double DefaultPanInPerDay { get; set; } = 0.175;
    public double MinValidPanIn { get; set; } = 0.05;
    public double MaxValidPanIn { get; set; } = 0.50;
    public double LakePanCoefficient { get; set; } = 0.7;
    public double MinPrecipIn { get; set; } = 0.1;
    public int SeasonStartDoy { get; set; } = 91;
    public int SeasonEndDoy { get; set; } = 304;
    public List<LegacyEvaporationReservoir> Reservoirs { get; set; } = new();
}
/// <summary>Content–surface-area curve: <see cref="SurfaceAreaKac"/>[i] (1000 acres) at contents i × <see cref="ContentIntervalKaf"/> (1000 AF).</summary>
public record LegacyEvaporationReservoir(int StationId, double PanFactor, double ContentIntervalKaf, double[] SurfaceAreaKac);
/// <param name="ParentLessGage">When set, the child is the parent's measurement less the flow at this gage (water used before the canal
/// passes it), e.g. WD01 Crosscut: Fall River portion 16B = head - flow below Fall River (SNKWRAPC 16-2).</param>
public record DiversionDerivationRule(int ParentStn, int ChildStn, double? FractionOfParent = null, string Note = "", int? ParentLessGage = null, int[]? PlusGageExcess = null);
// PlusGageExcess [a, b]: with ParentLessGage, the child also takes max(0, flow(a) - flow(b)) (WD01 Crosscut: the Fall River correction
// A(43) - A(42), gages 13050108 - 13050102, SNKWRAPC 16-2)
public record SpaceholderDefinition(int StationId, string Name, int ReachIndex, Dictionary<int, double> TierCapacitiesAf, double StaticShrinkageRate = 0.0, bool IsStreamflowAcct = false);

public class BasinConfiguration
{
    public string BasinId { get; set; } = "custom_basin";
    public string BasinName { get; set; } = "Custom Idaho River Basin";
    public List<ReachDefinition> Reaches { get; set; } = new();
    public List<ReservoirDefinition> Reservoirs { get; set; } = new();
    public Dictionary<int, int> StationToReach { get; set; } = new();
    public Dictionary<int, int> CanalRollups { get; set; } = new();
    public List<SpaceholderDefinition> Spaceholders { get; set; } = new();
    public List<ReturnFlowRule> ReturnFlowRules { get; set; } = new();
    public Dictionary<int, string> StationNames { get; set; } = new();
    public List<ReservoirFillTierDefinition> ReservoirFillOrder { get; set; } = new();
    public List<CombinedGroupMember> CombinedGroups { get; set; } = new();
    public int LateSeasonHoldbackStartMonth { get; set; } = 9;
    public int LateSeasonHoldbackStartDay { get; set; } = 15;
    public int LateSeasonResetMonth { get; set; } = 11;
    public int LateSeasonResetDay { get; set; } = 1;
    /// <summary>Day the reservoir storage-right fill counters restart (after that day's allocation) so the rights may fill again, for basins
    /// other than Boise (whose BOIWRA Aug 15 reset is built in): WD01 SNKWRAPC 40-2 resets BRST on Sep 15 (day 258). Null = no restart.</summary>
    public int? StorageRightFillResetMonth { get; set; }
    public int? StorageRightFillResetDay { get; set; }
    public bool DefaultSlidingScale { get; set; } = false;
    /// <summary>StorageReport mode: after the day of allocation, all fill is held as late-season fill (T98) instead of refilling contract space (Boise BOISTO).</summary>
    public bool HoldFillAfterAllocation { get; set; } = false;
    /// <summary>First month of the accounting year read from the .HST (run spans this month of the prior year through Oct 31). Boise BOIWRA runs Nov 1 – Oct 31.</summary>
    public int AccountingYearStartMonth { get; set; } = 10;
    /// <summary>Boise BOIWRA reservoir-right fill counters (BRST): seed from BOISYS1101.IND, reduce the Lucky Peak right (jr4) by F&amp;G + USBR
    /// instream releases until it fills (section 28-2, skipped Jul 2 – Oct 31), and reset all counters on Aug 15 (section 40-2).</summary>
    public bool UseLegacyBoiseFillCounters { get; set; } = false;
    /// <summary>Engine reach index → legacy .RPT reach number with the same downstream end, for the daily flow validator.</summary>
    public Dictionary<int, int> LegacyRptReachMap { get; set; } = new();
    /// <summary>Legacy mode by a ported legacy program: "SNKWRA" runs WD01 through LegacySnkwraModel (the Fortran reach order and special
    /// rules, to reproduce the historical output) whenever no GIS network is given; null = the engine's own legacy-reach allocation.</summary>
    public string? LegacyProgram { get; set; }
    /// <summary>Per-year run description for <see cref="LegacyProgram"/> (e.g. basins/snake_wd01/snkwra_runs.json).</summary>
    public string? LegacyRunSpecs { get; set; }
    /// <summary>Network mode gain reaches: "graph" derives them from the GIS network (NetworkReachDeriver); null uses <see cref="Reaches"/>.
    /// A derived configuration also carries "graph", which switches reach natural-flow accumulation and gaged-inflow netting to the tree.</summary>
    public string? ReachTopology { get; set; }
    /// <summary>GIS station number -> history station number for the same measurement (e.g. 13087995 "At Milner" -> 13088000).</summary>
    public Dictionary<int, int> GageAliases { get; set; } = new();
    /// <summary>Network mode: station records from other sources (e.g. USGS daily flows), CSV relative to the basin folder with a Date
    /// column (yyyy-MM-dd) and one column per station, added to the year's history as HST records of the given type (D diversion,
    /// F flow). E.g. the Lower Milner Power Plant (13087505) and the river past Milner Dam (13087995).</summary>
    public List<SupplementalStationRecord> SupplementalStationRecords { get; set; } = new();
    /// <summary>Physical flow estimate: a canal and a stream that cross and exchange water through two unmeasured branch diversions (e.g. the
    /// Reservation Canal and Sand Creek at the Drop). From the canal's measured flow at its head (H) and at its gage below the crossing (D):
    /// D > H means the stream spilled D - H into the canal; D &lt; H means the canal spilled H - D into the stream (user, 2026-12-18).</summary>
    public List<CanalStreamExchange> CanalStreamExchanges { get; set; } = new();
    /// <summary>Rights that share one diversion rate and/or volume limit ("station:yyyy-MM-dd[:cfs]"), e.g. 1-10248 (Snake, 1891) and 27-11560 (Sand
    /// Creek, 1914): together at most 260 cfs and 60,000 AF a year.</summary>
    public List<CombinedRateRight> CombinedRateRights { get; set; } = new();
    /// <summary>Rights at a combined-group lead that are NOT shared with the group's members ("station:yyyy-MM-dd[:cfs]"), e.g. the Fort Hall
    /// non-Tribal Snake rights, which do not cover Sand Creek water at DIV_14903 (27-11560 does).</summary>
    public List<string> CombinedRightsNotShared { get; set; } = new();
    public static bool MatchesRightSpec(WaterRight w, string spec)
    {
        var p = spec.Split(':');
        if (p.Length < 2 || w.OwnerName != $"STN_{p[0]}" || w.PriorityDate.ToString("yyyy-MM-dd") != p[1]) return false;
        return p.Length < 3 || (double.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double c) && Math.Abs(w.MaxRateCfs - c) < 0.01);
    }
    /// <summary>Network-mode charging of water canals deliver into other rivers (see <see cref="CanalDeliveryRule"/>).</summary>
    public List<CanalDeliveryRule> CanalDeliveries { get; set; } = new();
    /// <summary>Network mode: canal ends whose natural water rejoins the stream as ordinary flow (see <see cref="CanalStreamReturn"/>).</summary>
    /// <summary>Network mode: dated, documented right changes (CSV relative to the basin folder, columns EffectiveDate, Station, Priority,
    /// RateAfter, optional ToStation). An event applies to accounting years starting on or after its date: the rights filed at that
    /// station and priority are rescaled to RateAfter (and moved to ToStation). The legacy rights files keep the legacy validation.</summary>
    public string? RightsLedgerEvents { get; set; }
    /// <summary>Network mode: natural-flow rights from the IDWR record (CSV relative to the basin folder: Station, Priority, RateCfs,
    /// SeasonStartDoy, SeasonEndDoy, WaterRight). They replace the legacy natural-flow lines at every diversion they cover; documented
    /// ledger events then apply only to the legacy lines left.</summary>
    public string? IdwrRightsTable { get; set; }
    /// <summary>Network mode: combined-group members that hold their own storage allocation (charged to their own accounts, not rolled up to
    /// the lead). Every other member's storage space is folded into its lead's account, as the Fortran allocates it.</summary>
    public List<int> CombinedStorageOwnAccountMembers { get; set; } = new();
    /// <summary>Network mode: how a combined group's rights are shared by its headgates. "MemberOrder" (default): A, then B, C, ... in turn.
    /// "Proportional" (water users): offered in proportion to each headgate's unmet measured demand, each limited by the natural flow at its
    /// own node, with what one cannot use offered again to the others.</summary>
    public string CombinedRightsSplit { get; set; } = "MemberOrder";
    /// <summary>Network mode: combined groups that are dissolved (their members are separate water users with their own rights and storage),
    /// e.g. Snake group 27 Minidoka North (Minidoka ID) / South (Burley ID).</summary>
    public List<int> CombinedGroupsDissolved { get; set; } = new();
    /// <summary>Storage accounts held in each reservoir: reservoir station -> account tiers (the __T suffix of the spaceholder accounts, i.e. the
    /// storage report's space columns, which are not the reservoirs' fill tiers). Used for charts and per-reservoir account totals; keys
    /// starting with "_" are notes. Empty: a reservoir's accounts are taken as those of its PriorityTier.</summary>
    public Dictionary<string, System.Text.Json.JsonElement> ReservoirAccountTiers { get; set; } = new();
    public IReadOnlyList<int> AccountTiersOfReservoir(int stn, int fallbackTier) =>
        ReservoirAccountTiers.TryGetValue(stn.ToString(), out var e) && e.ValueKind == System.Text.Json.JsonValueKind.Array ? e.EnumerateArray().Select(x => x.GetInt32()).ToList()
        : ReservoirAccountTiers.Keys.Any(k => !k.StartsWith('_')) ? Array.Empty<int>() : new[] { fallbackTier };   // mapped basin: an unlisted reservoir holds no accounts (Milner)
    [JsonIgnore] public string? BasinDirectory { get; set; }
    /// <summary>Network mode: rights filed at the wrong station in the legacy rights file, moved to the diversion that holds them.</summary>
    public List<RightStationOverride> RightStationOverrides { get; set; } = new();
    public List<CanalStreamReturn> CanalStreamReturns { get; set; } = new();
    /// <summary>Runtime only: the day's downstream need by station for need-limited canal heads, set by the engine before allocation.</summary>
    [JsonIgnore] public Dictionary<int, double>? DailyDemandCapAf { get; set; }
    /// <summary>Runtime only, branch rights: today's demand of the calculated canal use (by FromStation) and the cap on the spill receivers.</summary>
    [JsonIgnore] public Dictionary<int, (double ResidualAf, double SpillOwnAf)>? BranchDemandAf { get; set; }
    /// <summary>Runtime only, branch rights: natural flow delivered today by receiving station (FromStation = the calculated canal use),
    /// and the river natural flow still unallocated at the origin head after all rights.</summary>
    [JsonIgnore] public Dictionary<int, double>? BranchDeliveredAf { get; set; }
    [JsonIgnore] public Dictionary<int, double>? BranchOriginUnallocatedAf { get; set; }
    /// <summary>Network mode: headgates split between two parties' rights (see <see cref="DiversionSplitRule"/>).</summary>
    public List<DiversionSplitRule> DiversionSplits { get; set; } = new();
    public List<RightRateSchedule> RightRateSchedules { get; set; } = new();
    public List<RightTransfer> RightTransfers { get; set; } = new();
    /// <summary>Set by the reach deriver (network mode); see <see cref="ComputedTurnout"/>.</summary>
    public List<ComputedTurnout> ComputedTurnouts { get; set; } = new();
    /// <summary>Set by the reach deriver (network mode): station -> the product of the canal edge efficiencies between the river and the
    /// diversion node, when below 1. The diversion is measured downstream of that canal loss, so the river withdrawal is the measurement
    /// divided by it (WD01: North Side Crosscut and Res Dist #2 measured at Gooding, SNKWRAPC 16-2 DIV/0.985).</summary>
    public Dictionary<int, double> MeasuredDiversionEfficiency { get; set; } = new();
    /// <summary>Network mode: every losing reach shares its loss in proportion to the water it carries (natural flow, stored water passing
    /// through, canal deliveries entering it), natural flow bearing only its share. Off = WD01 practice (Water District #1 manual 3.7):
    /// reach losses are charged to natural flow, except the reaches in <see cref="ProportionalLossReaches"/>.</summary>
    public bool LosingReachLossSharing { get; set; } = true;
    /// <summary>Network mode, with <see cref="LosingReachLossSharing"/> off: reaches (by downstream gage station) that still share their
    /// loss in proportion to the water carried (WD01: Willow Creek, manual 10.7 / SNKWRAPC 24-1).</summary>
    public List<int> ProportionalLossReaches { get; set; } = new();
    /// <summary>Network mode, for reaches that share their loss: whether a reservoir in the reach first takes its share of the loss
    /// (<see cref="ReservoirDefinition.ReachLossShare"/>, else <see cref="ReservoirReachLossToReservoir"/>). Off = the reservoir reach
    /// shares its loss like any other reach.</summary>
    public bool ReservoirReachLossEnabled { get; set; } = true;
    /// <summary>Network mode: default fraction (0 to 1) of a losing reach's loss assigned to a reservoir in it before the rest is shared.</summary>
    public double ReservoirReachLossToReservoir { get; set; } = 1.0;
    /// <summary>Network mode: reservoir evaporation computed as this legacy program does ("SNKWRA": SNKWRAPC 17-1/18-2 from the reservoir
    /// records' pan and precipitation and the IND area curves). Set by the reach deriver from <see cref="LegacyProgram"/>.</summary>
    public string? ReservoirEvaporationFrom { get; set; }
    /// <summary>Network-mode modelled reach gains (see <see cref="ReachGainModel"/>).</summary>
    public List<ReachGainModel> ReachGainModels { get; set; } = new();
    /// <summary>Network-mode canal channels with a measured head (see <see cref="CanalChannel"/>).</summary>
    public List<CanalChannel> CanalChannels { get; set; } = new();
    /// <summary>Set by NetworkReachDeriver from <see cref="CanalChannels"/>.</summary>
    public List<ComputedCanalReturn> ComputedCanalReturns { get; set; } = new();
    /// <summary>Diversions not directly measured, applied in order to each day's .HST diversions (BOIWRA section 16-2). Without
    /// <see cref="DiversionDerivationRule.FractionOfParent"/> the child is measured and is subtracted from the parent's headgate total
    /// (child capped at parent); with it, the child is computed as that fraction of the parent's record and the parent keeps the rest.</summary>
    public List<DiversionDerivationRule> DiversionDerivations { get; set; } = new();
    /// <summary>BOIWRA flow-right (JJ&lt;0) limits: own-reach remaining natural flow only, capped by the reach's actual flow.</summary>
    public bool LegacyFlowRightLimits { get; set; } = false;
    /// <summary>Stations whose instream-flow use is measured in the history (their records become INSTREAM_ keys and cap the instream right
    /// to the day's measured use). Null keeps the Boise fish-flow stations 13201990 (F&amp;G) and 13201991 (USBR).</summary>
    public List<int>? MeasuredInstreamStations { get; set; }
    public static readonly int[] DefaultMeasuredInstreamStations = { 13201990, 13201991 };
    public IReadOnlyCollection<int> MeasuredInstreamStationSet => (IReadOnlyCollection<int>?)MeasuredInstreamStations ?? DefaultMeasuredInstreamStations;
    /// <summary>Network mode: when set, an unmeasured instream or power right counts only at these stations and is zeroed elsewhere
    /// (WD01 SNKWRAPC 29-2 zeroes every unmeasured power right except Minidoka's). Null applies every unmeasured instream right at its decreed rate.</summary>
    public List<int>? UnmeasuredInstreamRightsKeptAt { get; set; }
    /// <summary>Operational-flow station (BOIWRA I13, Boise 13210049 at Middleton) whose cap also deducts the F&amp;G + USBR fish-flow release.</summary>
    public int? FishFlowReducedOperationalStn { get; set; }
    /// <summary>Pass signed reach gains (gain − loss) to the reach-order allocator, as BOIWRA does, instead of writing losses off.</summary>
    public bool SignedReachGains { get; set; } = false;
    /// <summary>StorageReport: after allocation, storage use beyond a user's balance drives the account negative (BOISTO "EXCESS USED").</summary>
    public bool AllowStorageOverdraft { get; set; } = false;
    /// <summary>.HST record types read as diversions (e.g. "DX"); empty = every type other than F, R and E.</summary>
    public string DiversionRecordTypes { get; set; } = "";
    /// <summary>Per-reach trailing window (days) for averaging the reach gain before allocation (BOIWRA IDA(L), section 25-1). Unlisted reaches use the daily gain.</summary>
    public Dictionary<int, int> GainAveragingDays { get; set; } = new();
    /// <summary>Network mode: gain averaging window (days) by reach-end gage, overriding the legacy gage timing (e.g. 13077000: 30).</summary>
    public Dictionary<int, int> GainAveragingDaysByGage { get; set; } = new();
    /// <summary>BOIWRA reservoir evaporation model used in reach gains (null = use any evaporation found on .HST reservoir records).</summary>
    public LegacyEvaporationConfig? LegacyEvaporation { get; set; }

    public bool IsLateSeasonHoldbackDate(DateOnly date)
    {
        int cur = date.Month * 100 + date.Day;
        int start = LateSeasonHoldbackStartMonth * 100 + LateSeasonHoldbackStartDay;
        int reset = LateSeasonResetMonth * 100 + LateSeasonResetDay;
        return start <= reset ? (cur >= start && cur < reset) : (cur >= start || cur < reset);
    }

    public void ApplyCombinedGroups(IEnumerable<CombinedGroupMember> members)
    {
        CombinedGroups = members.ToList();
        foreach (var (secondaryStn, primaryStn) in Idwr.WaterAccounting.Core.Accounting.CombinedDiversionManager.BuildStorageRollupMap(CombinedGroups))
            CanalRollups[secondaryStn] = primaryStn;
    }

    public IReadOnlyList<int> GetCombinedGroupStations(int stationId) =>
        Idwr.WaterAccounting.Core.Accounting.CombinedWaterRightResolver.ResolveAuthorizedStations(stationId, CombinedGroups);

    public string GetStationDisplayName(int stn)
    {
        if (StationNames.TryGetValue(stn, out var n) && !string.IsNullOrWhiteSpace(n)) return $"{n} ({stn})";
        var sh = Spaceholders.FirstOrDefault(s => s.StationId == stn);
        if (sh is not null && !string.IsNullOrWhiteSpace(sh.Name)) return $"{sh.Name} ({stn})";
        return $"STN_{stn}";
    }

    public double WinterWaterSavingsCapAf { get; set; } = 0.0;
    public int WinterWaterStartMonth { get; set; } = 11;
    public int WinterWaterEndMonth { get; set; } = 3;
    public bool UseAllocationPeakCutoff { get; set; } = true;
    public int FloodControlStartMonth { get; set; } = 12;
    public int FloodControlStartDay { get; set; } = 1;
    public int FloodControlEndMonth { get; set; } = 6;
    public int FloodControlEndDay { get; set; } = 30;
    public double FloodControlStorageThresholdRatio { get; set; } = 0.65;
    /// <summary>Sliding-scale ranking (Boise, set true in its basin.json). True: rights keep BOIWRA.RTS file order, which is how BOIWRA
    /// allocates (BOIWRAPC section 30-1 walks the list in file order, allowing the date to drop only at the pass starts 1864-06-01,
    /// 1894-07-02, 1911-01-13) and is the Bryan Decree (1929) / Sutton Order (1932) ladder: Stewart 60%, 15%, 25% parts, then the Bryan
    /// rights with Arrowrock (1911) in their ladder, then later storage. False: the older encoding that dated each pass +100 years, which
    /// ranks storage rights ahead of the 15%/25% parts; identical results in WY2005/2010/2011 but not faithful in a year where they compete.</summary>
    public bool SlidingScaleDecreeOrder { get; set; }
    /// <summary>How a flood-control release reduces paper fill. "ReverseTierWithRefill" (default, option F, user 2026-12-16): the release
    /// is taken junior to senior through every tier (Tier 99, 98, 5 .. 1, pro rata within a tier) so paper tracks the reservoir, and
    /// later refill (physical gain while the storage rights are full) restores those debits senior tier first, before any goes to the
    /// uncontracted pool; refill never adds to an account beyond what flood releases took (no free refill of used storage).
    /// "UncontractedOnly" (option A): only Tier 98/99 are reduced; contracted paper fill is kept.</summary>
    public string FloodEvacuationMode { get; set; } = "ReverseTierWithRefill";
    public bool IsFloodControlDate(DateOnly date, DateOnly? peakDate = null)
    {
        int cur = date.Month * 100 + date.Day, st = FloodControlStartMonth * 100 + FloodControlStartDay;
        if (UseAllocationPeakCutoff && peakDate.HasValue)
        {
            if (date > peakDate.Value) return false;
            int pk = peakDate.Value.Month * 100 + peakDate.Value.Day;
            return st <= pk ? (cur >= st && cur <= pk) : (cur >= st || cur <= pk);
        }
        int en = FloodControlEndMonth * 100 + FloodControlEndDay;
        return st <= en ? (cur >= st && cur <= en) : (cur >= st || cur <= en);
    }

    public void SaveToFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    }

    public static BasinConfiguration LoadFromFile(string path)
    {
        var opts = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, PropertyNameCaseInsensitive = true };
        var cfg = JsonSerializer.Deserialize<BasinConfiguration>(File.ReadAllText(path), opts)!;
        string sidecar = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "combined_groups.json");
        if (cfg.CombinedGroups.Count == 0 && File.Exists(sidecar))
        {
            var groups = JsonSerializer.Deserialize<List<CombinedGroupMember>>(File.ReadAllText(sidecar), opts);
            if (groups is { Count: > 0 }) cfg.ApplyCombinedGroups(groups);
        }
        else if (cfg.CombinedGroups.Count > 0) cfg.ApplyCombinedGroups(cfg.CombinedGroups);
        cfg.BasinDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
        return cfg;
    }
}

public sealed class SupplementalStationRecord
{
    public string File { get; set; } = "";
    public string Column { get; set; } = "";
    public int Station { get; set; }
    public string RecordType { get; set; } = "F";
}

public sealed class CanalStreamExchange
{
    /// <summary>Stations whose records give the canal's flow at its head (summed).</summary>
    public List<int> CanalHeadStations { get; set; } = new();
    /// <summary>The canal's gage below the crossing.</summary>
    public int CanalGageStation { get; set; }
    /// <summary>The branch edge from the canal into the stream.</summary>
    public string CanalToStreamEdge { get; set; } = "";
    /// <summary>The branch edge from the stream into the canal.</summary>
    public string StreamToCanalEdge { get; set; } = "";
    /// <summary>When set: the stream's spill into the canal (gage - head, when positive) is a calculated diversion at this station (the
    /// branch head on the stream, e.g. DIV_14903 Reservation From Sand Creek): it leaves the stream's reach and its rights are charged.</summary>
    public int? StreamToCanalStation { get; set; }
    /// <summary>Head flow above this rate (cfs) is taken as delivered along the canal above the crossing (e.g. the Reservation Canal's non-Tribal
    /// users above the Drop: the head beyond the 390 cfs Tribal capacity) and is left out of the exchange: spill = gage - (head - that).</summary>
    public double? HeadCapacityCfs { get; set; }
    /// <summary>A gage measuring the stream's spill into the canal (e.g. 13064500 "Sand Creek to Reservation"): when it has a record that day
    /// it is used instead of the calculation.</summary>
    public int? StreamToCanalGageStation { get; set; }
    public string? Note { get; set; }
}

public sealed class CombinedRateRight
{
    public List<string> Members { get; set; } = new();
    public double? RateCfs { get; set; }
    public double? VolumeAf { get; set; }
    public string? Note { get; set; }
}
