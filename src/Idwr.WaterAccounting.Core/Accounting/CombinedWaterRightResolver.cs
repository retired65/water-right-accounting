namespace Idwr.WaterAccounting.Core.Accounting;

/// <summary>
/// Resolves decreed combined water rights: rights coded on the group primary (Member == "A")
/// pool across authorized alternate points of diversion in member order (A -> B -> C),
/// while individual direct rights coded on secondary members (Member != "A") remain on their owner station.
/// </summary>
public static class CombinedWaterRightResolver
{
    public static bool IsGroupPooledRight(int ownerStationId, IReadOnlyList<CombinedGroupMember> members)
    {
        var entry = members.FirstOrDefault(m => m.StationId == ownerStationId);
        return entry is not null && string.Equals(entry.Member, "A", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<int> ResolveAuthorizedStations(
        int ownerStationId,
        IReadOnlyList<CombinedGroupMember> members)
    {
        var entry = members.FirstOrDefault(m => m.StationId == ownerStationId);
        if (entry is null || !string.Equals(entry.Member, "A", StringComparison.OrdinalIgnoreCase))
            return new[] { ownerStationId };

        return members
            .Where(m => m.GroupNum == entry.GroupNum)
            .OrderBy(m => m.Member, StringComparer.OrdinalIgnoreCase)
            .Select(m => m.StationId)
            .Distinct()
            .ToList();
    }
}
