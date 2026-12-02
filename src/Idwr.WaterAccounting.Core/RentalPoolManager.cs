using System.Text.Json;

namespace Idwr.WaterAccounting.Core;

public sealed class RentalPoolManager
{
    private readonly List<RentalLease> _leases;
    private readonly HashSet<string> _activatedLeaseIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _closedLeaseIds = new(StringComparer.OrdinalIgnoreCase);

    public RentalPoolManager(IEnumerable<RentalLease>? leases = null)
    {
        _leases = leases?.ToList() ?? new List<RentalLease>();
    }

    public static RentalPoolManager LoadFromFile(string? jsonPath)
    {
        if (string.IsNullOrWhiteSpace(jsonPath) || !File.Exists(jsonPath))
            return new RentalPoolManager();

        var items = JsonSerializer.Deserialize<List<RentalLease>>(
            File.ReadAllText(jsonPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        return new RentalPoolManager(items);
    }

    public void ApplyDailyLeases(DateOnly date, List<ReservoirStoragePool> pools)
    {
        var rentalPool = pools.OfType<RentalPoolStorageAccount>().FirstOrDefault();
        if (rentalPool is null)
        {
            rentalPool = new RentalPoolStorageAccount { FillOrderRank = 99, Tier = 4, PoolName = "Rental Pool Storage Account", PriorityDate = "Seasonal" };
            pools.Add(rentalPool);
        }

        foreach (var lease in _leases)
        {
            if (!_activatedLeaseIds.Contains(lease.LeaseId) && date >= lease.EffectiveDate && date <= lease.ExpirationDate)
            {
                _activatedLeaseIds.Add(lease.LeaseId);
                var lessorSub = pools
                    .Where(p => p.Tier == lease.LessorTier)
                    .SelectMany(p => p.SubAccounts)
                    .FirstOrDefault(s => s.UserName.Equals(lease.LessorSpaceholder, StringComparison.OrdinalIgnoreCase))
                    ?? pools.SelectMany(p => p.SubAccounts)
                            .Where(s => s.UserName.Equals(lease.LessorSpaceholder, StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(s => s.Balance)
                            .FirstOrDefault();

                double transferable = lessorSub is not null
                    ? Math.Min(lease.LeasedVolumeAf, lessorSub.Balance)
                    : lease.LeasedVolumeAf;

                if (lessorSub is not null && transferable > 0)
                    lessorSub.Balance -= transferable;

                rentalPool.AddLeaseSubAccount(
                    lease.SubAccountId,
                    $"RENTAL_{lease.LeaseId}_{lease.LesseeName}",
                    lease.LesseeStationId,
                    lease.LesseeReachIndex,
                    transferable,
                    lease.IsStreamflowProtected);
            }
        }
    }

    public double CloseExpiredLeases(DateOnly date, List<ReservoirStoragePool> pools)
    {
        double totalForfeitedAf = 0.0;
        var rentalPool = pools.OfType<RentalPoolStorageAccount>().FirstOrDefault();
        if (rentalPool is null) return 0.0;

        foreach (var lease in _leases)
        {
            if (_activatedLeaseIds.Contains(lease.LeaseId) && !_closedLeaseIds.Contains(lease.LeaseId) && date >= lease.ExpirationDate)
            {
                _closedLeaseIds.Add(lease.LeaseId);
                var sub = rentalPool.SubAccounts.FirstOrDefault(s => s.SubAccountId == lease.SubAccountId);
                if (sub is not null)
                {
                    totalForfeitedAf += lease.OnSeasonClose(sub, pools);
                }
            }
        }
        return totalForfeitedAf;
    }
}
