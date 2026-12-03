using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WatermasterTransactionType
{
    RentalPoolSupply, RentalPoolLease, PrivateTransfer,
    PriorYearImpactSettleUp, GroundwaterExchangeCredit, ReturnFlowCredit
}

public record WatermasterTransaction(
    string TransactionId, int WaterYear, DateOnly EffectiveDate,
    WatermasterTransactionType TransactionType,
    int? FromStationId, int? FromTier, int? ToStationId, int? ToTier,
    double VolumeAf, string AuthorizedBy, string Notes,
    string? FootnoteCode = null, bool RevertUnusedAtSeasonEnd = true, bool ShiftToLastToFill = false
);

public record WatermasterAuditEntry(
    string TransactionId, DateOnly EffectiveDate, WatermasterTransactionType TransactionType,
    string FromAccount, string ToAccount, double RequestedAf, double AppliedAf, double ClippedAf,
    string Status, string AuthorizedBy, string Notes,
    double FromPreBalanceAf, double FromPostBalanceAf, double ToPreBalanceAf, double ToPostBalanceAf
);

public static partial class WatermasterLedgerEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static List<WatermasterTransaction> LoadTransactions(string jsonPath) =>
        File.Exists(jsonPath) ? (JsonSerializer.Deserialize<List<WatermasterTransaction>>(File.ReadAllText(jsonPath), JsonOpts) ?? new()) : new();

    public static void SaveTransactions(string jsonPath, IEnumerable<WatermasterTransaction> transactions)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(jsonPath))!);
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(transactions, JsonOpts));
    }

    public static void ExportAuditCsv(string csvPath, IEnumerable<WatermasterAuditEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(csvPath))!);
        var lines = new List<string> { "TransactionId,EffectiveDate,TransactionType,FromAccount,ToAccount,RequestedAf,AppliedAf,ClippedAf,Status,AuthorizedBy,FromPreBalanceAf,FromPostBalanceAf,ToPreBalanceAf,ToPostBalanceAf,Notes" };
        foreach (var e in entries)
            lines.Add($"{e.TransactionId},{e.EffectiveDate:yyyy-MM-dd},{e.TransactionType},{e.FromAccount},{e.ToAccount},{e.RequestedAf:F1},{e.AppliedAf:F1},{e.ClippedAf:F1},{e.Status},\"{(e.AuthorizedBy ?? "").Replace("\"","\"\"")}\",{e.FromPreBalanceAf:F1},{e.FromPostBalanceAf:F1},{e.ToPreBalanceAf:F1},{e.ToPostBalanceAf:F1},\"{(e.Notes ?? "").Replace("\"","\"\"")}\"");
        File.WriteAllLines(csvPath, lines);
    }
}
