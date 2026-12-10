namespace Idwr.WaterAccounting.Core.Accounting;

/// <summary>
/// Manages physical combined diversions: multiple headgates/pumps operated by one canal company
/// whose excess diversions (Diversion - NaturalFlow) roll up into a single primary spaceholder account.
/// </summary>
public static class CombinedDiversionManager
{
    /// <summary>
    /// Maps each secondary member station (Member != "A") to its group primary station (Member == "A")
    /// for storage account draws.
    /// </summary>
    public static Dictionary<int, int> BuildStorageRollupMap(IEnumerable<CombinedGroupMember> members)
    {
        var rollups = new Dictionary<int, int>();
        foreach (var grp in members.GroupBy(m => m.GroupNum))
        {
            var primary = grp.FirstOrDefault(m => string.Equals(m.Member, "A", StringComparison.OrdinalIgnoreCase))
                          ?? grp.First();
            foreach (var m in grp.Where(x => x.StationId != primary.StationId))
                rollups[m.StationId] = primary.StationId;
        }
        return rollups;
    }

    /// <summary>
    /// Aggregates daily storage draws (MeasuredDiversion - NaturalFlowAllocation) across all physical
    /// points of diversion into each parent spaceholder station.
    /// </summary>
    public static Dictionary<int, double> RollupDailyStorageDraws(
        IEnumerable<DailyReachObservation> obsList,
        IReadOnlyDictionary<int, double> naturalFlowAllocatedByStation,
        IReadOnlyDictionary<int, int> canalRollups)
    {
        var storageByParent = new Dictionary<int, double>();
        foreach (var (cname, divAf) in obsList.SelectMany(o => o.MeasuredDiversionsAf))
        {
            if (!cname.StartsWith("STN_", StringComparison.Ordinal) || !int.TryParse(cname.AsSpan(4), out int stn))
                continue;

            int parent = canalRollups.GetValueOrDefault(stn, stn);
            double nfAf = naturalFlowAllocatedByStation.GetValueOrDefault(stn, 0.0);
            double storageDrawAf = Math.Max(0.0, divAf - nfAf);
            if (storageDrawAf > 0.0)
                storageByParent[parent] = storageByParent.GetValueOrDefault(parent) + storageDrawAf;
        }
        return storageByParent;
    }
}
