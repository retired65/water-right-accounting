using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

public record ReservoirFillTierDefinition(
    int FillOrderRank,
    int Tier,
    string ReservoirName,
    string PriorityDate,
    double CapacityAf,
    string OfficialWaterRight = ""
);

public record ReachDefinition(
    int ReachIndex,
    string Name,
    int UpstreamGageStn,
    int DownstreamGageStn,
    List<int> TributaryInflowStns,
    int? ReservoirStn,
    int LagDays = 0,
    double MaxReconcilableLossAf = double.PositiveInfinity
);

public record ReservoirDefinition(
    int StationId,
    string Name,
    int PriorityTier,
    int ReachIndex,
    double ContractCapacityAf, List<AreaCapacityPoint>? AreaCapacityCurve = null
);

public record SpaceholderDefinition(
    int StationId,
    string Name,
    int ReachIndex,
    Dictionary<int, double> TierCapacitiesAf,
    double StaticShrinkageRate = 0.0,
    bool IsStreamflowAcct = false
);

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

    public string GetStationDisplayName(int stn)
    {
        if (StationNames.TryGetValue(stn, out var n) && !string.IsNullOrWhiteSpace(n))
            return $"{n} ({stn})";
        var sh = Spaceholders.FirstOrDefault(s => s.StationId == stn);
        if (sh is not null && !string.IsNullOrWhiteSpace(sh.Name))
            return $"{sh.Name} ({stn})";
        return $"STN_{stn}";
    }
    public double WinterWaterSavingsCapAf { get; set; } = 0.0;
    public int WinterWaterStartMonth { get; set; } = 11;
    public int WinterWaterEndMonth { get; set; } = 3;

    public void SaveToFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals });
        File.WriteAllText(path, json);
    }

    public static BasinConfiguration LoadFromFile(string path) =>
        JsonSerializer.Deserialize<BasinConfiguration>(File.ReadAllText(path), new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals })!;
}







