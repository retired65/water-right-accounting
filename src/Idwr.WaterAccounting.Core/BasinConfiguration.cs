using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

public record ReservoirFillTierDefinition(int FillOrderRank, int Tier, string ReservoirName, string PriorityDate, double CapacityAf, string OfficialWaterRight = "");
public record ReachDefinition(int ReachIndex, string Name, int UpstreamGageStn, int DownstreamGageStn, List<int> TributaryInflowStns, int? ReservoirStn, int LagDays = 0, double MaxReconcilableLossAf = double.PositiveInfinity);
public record ReservoirDefinition(int StationId, string Name, int PriorityTier, int ReachIndex, double ContractCapacityAf, List<AreaCapacityPoint>? AreaCapacityCurve = null);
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
    public bool DefaultSlidingScale { get; set; } = false;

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
        foreach (var grp in CombinedGroups.GroupBy(m => m.GroupNum))
        {
            var primary = grp.FirstOrDefault(m => string.Equals(m.Member, "A", StringComparison.OrdinalIgnoreCase)) ?? grp.First();
            foreach (var m in grp.Where(x => x.StationId != primary.StationId))
                CanalRollups[m.StationId] = primary.StationId;
        }
    }

    public IReadOnlyList<int> GetCombinedGroupStations(int stationId)
    {
        var entry = CombinedGroups.FirstOrDefault(m => m.StationId == stationId);
        if (entry is null || !string.Equals(entry.Member, "A", StringComparison.OrdinalIgnoreCase)) return new[] { stationId };
        return CombinedGroups.Where(m => m.GroupNum == entry.GroupNum).OrderBy(m => m.Member, StringComparer.OrdinalIgnoreCase).Select(m => m.StationId).Distinct().ToList();
    }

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
        return cfg;
    }
}
