namespace Idwr.WaterAccounting.Core;

public static partial class WatermasterLedgerEngine
{
    private static SpaceholderAccount GetOrCreateSystemAccount(List<SpaceholderAccount> accounts, string name, int tier)
    {
        var acct = accounts.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (acct is null)
        {
            acct = new SpaceholderAccount { Name = name, Tier = tier, ContractSpace = 0.0, Balance = 0.0, ReachIndex = 1, IsStreamflowAcct = false };
            accounts.Add(acct);
        }
        return acct;
    }

    private static List<SpaceholderAccount> ResolveDonorAccounts(List<SpaceholderAccount> accounts, int? stationId, int? tier)
    {
        if (stationId is null) return new();
        string prefix = $"USER_{stationId.Value}__T";
        var matches = accounts.Where(a => a.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return new();
        if (tier.HasValue)
        {
            var exact = matches.FirstOrDefault(a => a.Tier == tier.Value);
            return exact is not null ? new List<SpaceholderAccount> { exact } : new();
        }
        return matches.OrderByDescending(a => a.Tier).ToList();
    }

    private static SpaceholderAccount? ResolveRecipientAccount(List<SpaceholderAccount> accounts, int? stationId, int? tier, bool allowCreateLeaseAcct = false)
    {
        if (stationId is null) return null;
        string prefix = $"USER_{stationId.Value}__T";
        var matches = accounts.Where(a => a.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 0)
        {
            return tier.HasValue
                ? (matches.FirstOrDefault(a => a.Tier == tier.Value) ?? matches.OrderByDescending(a => a.Tier).First())
                : matches.OrderByDescending(a => a.Tier).First();
        }
        if (allowCreateLeaseAcct)
            return GetOrCreateSystemAccount(accounts, $"USER_{stationId.Value}__T80_LEASE", 80);
        return null;
    }

    public static void ApplyTransactionsForDate(
        List<SpaceholderAccount> accounts,
        IReadOnlyList<WatermasterTransaction> allTransactions,
        DateOnly date,
        List<WatermasterAuditEntry> auditLog,
        Dictionary<string, double> activeLeaseTracking)
    {
        foreach (var tx in allTransactions.Where(t => t.EffectiveDate == date))
        {
            if (tx.VolumeAf <= 0)
            {
                auditLog.Add(new WatermasterAuditEntry(tx.TransactionId, date, tx.TransactionType, "NONE", "NONE", tx.VolumeAf, 0, 0, "REJECTED_NON_POSITIVE_VOLUME", tx.AuthorizedBy, tx.Notes, 0, 0, 0, 0));
                continue;
            }

            bool isLease = tx.TransactionType == WatermasterTransactionType.RentalPoolLease;
            bool isSupply = tx.TransactionType == WatermasterTransactionType.RentalPoolSupply;

            var donors = isLease
                ? new List<SpaceholderAccount> { GetOrCreateSystemAccount(accounts, "RENTAL_POOL__T80", 80) }
                : ResolveDonorAccounts(accounts, tx.FromStationId, tx.FromTier);

            var toAcct = isSupply
                ? GetOrCreateSystemAccount(accounts, "RENTAL_POOL__T80", 80)
                : ResolveRecipientAccount(accounts, tx.ToStationId, tx.ToTier, allowCreateLeaseAcct: isLease);

            if (donors.Count == 0 && toAcct is not null &&
                tx.TransactionType is WatermasterTransactionType.GroundwaterExchangeCredit
                                   or WatermasterTransactionType.ReturnFlowCredit
                                   or WatermasterTransactionType.PriorYearImpactSettleUp)
            {
                var sysPool = GetOrCreateSystemAccount(accounts, "UNCONTRACTED_SYSTEM__T99", 99);
                double fPre0 = sysPool.Balance, tPre0 = toAcct.Balance;
                double app0 = Math.Min(tx.VolumeAf, sysPool.Balance);
                double clp0 = Math.Round(tx.VolumeAf - app0, 1);
                sysPool.Balance -= app0; toAcct.Balance += app0;
                auditLog.Add(new WatermasterAuditEntry(tx.TransactionId, date, tx.TransactionType, sysPool.Name, toAcct.Name, tx.VolumeAf, app0, clp0, clp0 > 0.05 ? "CLIPPED_SYSTEM_POOL_LIMIT" : "APPLIED", tx.AuthorizedBy, tx.Notes, fPre0, sysPool.Balance, tPre0, toAcct.Balance));
                continue;
            }

            if (donors.Count == 0 || toAcct is null)
            {
                auditLog.Add(new WatermasterAuditEntry(tx.TransactionId, date, tx.TransactionType, donors.FirstOrDefault()?.Name ?? $"STN_{tx.FromStationId}", toAcct?.Name ?? $"STN_{tx.ToStationId}", tx.VolumeAf, 0, tx.VolumeAf, "REJECTED_ACCOUNT_NOT_FOUND", tx.AuthorizedBy, tx.Notes, 0, 0, 0, 0));
                continue;
            }

            double fPre = donors.Sum(d => d.Balance), tPre = toAcct.Balance;
            double rem = tx.VolumeAf, totalApplied = 0.0;

            foreach (var dAcct in donors)
            {
                if (rem <= 0) break;
                double draw = Math.Min(rem, Math.Max(0.0, dAcct.Balance));
                if (draw <= 0) continue;
                dAcct.Balance -= draw;
                toAcct.Balance += draw;
                rem -= draw;
                totalApplied += draw;

                if (isSupply && tx.ShiftToLastToFill && dAcct.ContractSpace > 0)
                {
                    double shift = Math.Min(dAcct.ContractSpace, draw);
                    int idxFrom = accounts.IndexOf(dAcct);
                    if (idxFrom >= 0)
                        accounts[idxFrom] = new SpaceholderAccount { Name = dAcct.Name, Tier = dAcct.Tier, ContractSpace = dAcct.ContractSpace - shift, Balance = dAcct.Balance, ReachIndex = dAcct.ReachIndex, StaticShrinkageRate = dAcct.StaticShrinkageRate, IsStreamflowAcct = dAcct.IsStreamflowAcct };
                    string ltfName = $"{dAcct.Name.Split("__")[0]}__T90_LTF";
                    var exLtf = GetOrCreateSystemAccount(accounts, ltfName, 90);
                    int idxLtf = accounts.IndexOf(exLtf);
                    if (idxLtf >= 0)
                        accounts[idxLtf] = new SpaceholderAccount { Name = exLtf.Name, Tier = 90, ContractSpace = exLtf.ContractSpace + shift, Balance = exLtf.Balance, ReachIndex = exLtf.ReachIndex, StaticShrinkageRate = exLtf.StaticShrinkageRate, IsStreamflowAcct = exLtf.IsStreamflowAcct };
                }
            }

            double clipAf = Math.Round(tx.VolumeAf - totalApplied, 1);
            if (isLease && tx.RevertUnusedAtSeasonEnd && totalApplied > 0)
                activeLeaseTracking[toAcct.Name] = activeLeaseTracking.GetValueOrDefault(toAcct.Name) + totalApplied;

            string fromLabel = donors.Count == 1 ? donors[0].Name : $"USER_{tx.FromStationId}__ALL_TIERS";
            auditLog.Add(new WatermasterAuditEntry(tx.TransactionId, date, tx.TransactionType, fromLabel, toAcct.Name, tx.VolumeAf, totalApplied, clipAf, clipAf > 0.05 ? "RULE_CLIPPED_INSUFFICIENT_BALANCE" : "APPLIED", tx.AuthorizedBy, tx.Notes, fPre, donors.Sum(d => d.Balance), tPre, toAcct.Balance));
        }
    }

    public static void RevertUnusedLeasesAtSeasonEnd(List<SpaceholderAccount> accounts, DateOnly endDate, Dictionary<string, double> activeLeaseTracking, List<WatermasterAuditEntry> auditLog)
    {
        if (activeLeaseTracking.Count == 0) return;
        var pool = GetOrCreateSystemAccount(accounts, "RENTAL_POOL__T80", 80);
        foreach (var (buyerName, leasedAf) in activeLeaseTracking)
        {
            var buyer = accounts.FirstOrDefault(a => a.Name.Equals(buyerName, StringComparison.OrdinalIgnoreCase));
            if (buyer is null || buyer.Balance <= 0.01) continue;
            double rev = Math.Min(buyer.Balance, leasedAf);
            if (rev <= 0.01) continue;
            double bPre = buyer.Balance, pPre = pool.Balance;
            buyer.Balance -= rev; pool.Balance += rev;
            auditLog.Add(new WatermasterAuditEntry($"AUTO-REVERT-{endDate:yyyyMMdd}-{buyerName}", endDate, WatermasterTransactionType.RentalPoolLease, buyer.Name, pool.Name, rev, rev, 0, "AUTO_REVERTED_UNUSED_LEASE", "SystemRuleEngine", "Automatic end-of-season reversion of unused Rental Pool lease.", bPre, buyer.Balance, pPre, pool.Balance));
        }
    }
}
