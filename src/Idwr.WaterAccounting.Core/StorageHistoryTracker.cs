using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public enum StorageChangeType { AddUserSpace, ModifyUserSpace, RemoveUserSpace, StorageTransfer }

public record StorageChangeEvent(
    string ChangeId,
    DateOnly EffectiveDate,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] StorageChangeType ChangeType,
    int StationId,
    string AccountName,
    int Tier,
    int ReachIndex,
    double OldSpaceAf,
    double NewSpaceAf,
    double TransferDeltaAf = 0.0,
    bool IsStreamflowAcct = false,
    string? Notes = null);

public static partial class StorageHistoryTracker
{
    [GeneratedRegex(@"^\s*(\d{8})\s+([A-Z0-9][A-Z0-9\s\.\-/&'#()]{1,28}?)\s+((?:-?\d+(?:\.\d+)?\s+)*-?\d+(?:\.\d+)?)\s*$")]
    private static partial Regex TableRowRegex();

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static List<StorageChangeEvent> LoadFromFile(string? path) =>
        (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            ? (JsonSerializer.Deserialize<List<StorageChangeEvent>>(File.ReadAllText(path), JsonOpts) ?? new())
            : new();

    public static void ApplyEventsForDate(List<SpaceholderAccount> accounts, IEnumerable<StorageChangeEvent>? events, DateOnly date)
    {
        if (events is null) return;
        foreach (var ev in events.Where(e => e.EffectiveDate == date))
        {
            var uncontracted = accounts.FirstOrDefault(a => a.Name == "UNCONTRACTED_SYSTEM__T99");
            switch (ev.ChangeType)
            {
                case StorageChangeType.AddUserSpace:
                    if (!accounts.Any(a => a.Name.Equals(ev.AccountName, StringComparison.OrdinalIgnoreCase)))
                    {
                        accounts.Add(new SpaceholderAccount { Name = ev.AccountName, Tier = ev.Tier, ContractSpace = ev.NewSpaceAf, Balance = 0.0, ReachIndex = ev.ReachIndex, IsStreamflowAcct = ev.IsStreamflowAcct });
                        if (uncontracted is not null) uncontracted.ContractSpace = Math.Max(0.0, uncontracted.ContractSpace - ev.NewSpaceAf);
                    }
                    break;
                case StorageChangeType.ModifyUserSpace:
                {
                    var acct = accounts.FirstOrDefault(a => a.Name.Equals(ev.AccountName, StringComparison.OrdinalIgnoreCase));
                    if (acct is null) break;
                    double deltaCap = ev.NewSpaceAf - acct.ContractSpace;
                    acct.ContractSpace = ev.NewSpaceAf;
                    if (acct.Balance > acct.ContractSpace)
                    {
                        double excess = acct.Balance - acct.ContractSpace;
                        acct.Balance = acct.ContractSpace;
                        if (uncontracted is not null) uncontracted.Balance += excess;
                    }
                    if (uncontracted is not null) uncontracted.ContractSpace = Math.Max(0.0, uncontracted.ContractSpace - deltaCap);
                    break;
                }
                case StorageChangeType.RemoveUserSpace:
                {
                    var acct = accounts.FirstOrDefault(a => a.Name.Equals(ev.AccountName, StringComparison.OrdinalIgnoreCase));
                    if (acct is null) break;
                    if (uncontracted is not null)
                    {
                        uncontracted.Balance += acct.Balance;
                        uncontracted.ContractSpace += acct.ContractSpace;
                    }
                    accounts.Remove(acct);
                    break;
                }
                case StorageChangeType.StorageTransfer:
                {
                    var acct = accounts.FirstOrDefault(a => a.Name.Equals(ev.AccountName, StringComparison.OrdinalIgnoreCase))
                        ?? accounts.Where(a => a.Name.StartsWith($"USER_{ev.StationId}__T", StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Tier).FirstOrDefault();
                    if (acct is null && ev.TransferDeltaAf > 0) { acct = new SpaceholderAccount { Name = ev.AccountName, Tier = ev.Tier, ContractSpace = 0, Balance = 0, ReachIndex = ev.ReachIndex, IsStreamflowAcct = ev.IsStreamflowAcct || ev.StationId is 13201990 or 13201991 or 99999200 }; accounts.Add(acct); } if (acct is null || Math.Abs(ev.TransferDeltaAf) < 0.01) break;
                    double actual;
                    if (ev.TransferDeltaAf < 0)
                    {
                        // A user's transfer out applies to the user's total storage (BOISTO RTOT), so draw across all of its tier accounts.
                        double need = -ev.TransferDeltaAf; actual = 0.0;
                        foreach (var ua in accounts.Where(a => a == acct || a.Name.StartsWith($"USER_{ev.StationId}__T", StringComparison.OrdinalIgnoreCase)).Distinct().OrderBy(a => a.Tier))
                        {
                            double take = Math.Min(ua.Balance, need);
                            ua.Balance -= take; need -= take; actual -= take;
                            if (need <= 1e-6) break;
                        }
                    }
                    else { actual = ev.TransferDeltaAf; acct.Balance += actual; }
                    if (uncontracted is not null) uncontracted.Balance = Math.Max(0.0, uncontracted.Balance - actual);
                    break;
                }
            }
        }
    }

    public static List<StorageChangeEvent> BuildContinuousStorageEvents(BasinConfiguration basin, string dataDir)
    {
        var events = new List<StorageChangeEvent>();
        if (!Directory.Exists(dataDir)) return events;

        var yearDirs = Directory.GetDirectories(dataDir)
            .Select(d => (Dir: d, Ok: int.TryParse(Path.GetFileName(d), out int y), Year: y))
            .Where(x => x.Ok).OrderBy(x => x.Year).ToList();

        Dictionary<string, (int Stn, int Tier, int Reach, double Space, bool IsFlow)>? prevSpaces = null;
        int prevYear = 0, seq = 1;

        foreach (var yd in yearDirs)
        {
            var probe = new BasinConfiguration { BasinId = basin.BasinId, BasinName = basin.BasinName, StationToReach = new(basin.StationToReach) };
            if (LegacySpaceholderLoader.ImportContractSpaceFromStorpt(probe, dataDir, yd.Year) == 0) continue;

            var curSpaces = new Dictionary<string, (int Stn, int Tier, int Reach, double Space, bool IsFlow)>(StringComparer.OrdinalIgnoreCase);
            foreach (var sh in probe.Spaceholders)
                foreach (var (t, cap) in sh.TierCapacitiesAf)
                    curSpaces[$"{sh.Name}__T{t}"] = (sh.StationId, t, sh.ReachIndex, cap, sh.IsStreamflowAcct);

            if (prevSpaces is not null)
            {
                var effDate = new DateOnly(yd.Year - 1, 11, 1);
                foreach (var k in prevSpaces.Keys.Except(curSpaces.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    var p = prevSpaces[k];
                    events.Add(new($"STC_{yd.Year}_{seq++:D3}", effDate, StorageChangeType.RemoveUserSpace, p.Stn, k, p.Tier, p.Reach, p.Space, 0.0, IsStreamflowAcct: p.IsFlow, Notes: $"Removed in WY{yd.Year} STORPT Table 2"));
                }
                foreach (var k in curSpaces.Keys.Except(prevSpaces.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    var c = curSpaces[k];
                    events.Add(new($"STC_{yd.Year}_{seq++:D3}", effDate, StorageChangeType.AddUserSpace, c.Stn, k, c.Tier, c.Reach, 0.0, c.Space, IsStreamflowAcct: c.IsFlow, Notes: $"Added in WY{yd.Year} STORPT Table 2"));
                }
                foreach (var k in prevSpaces.Keys.Intersect(curSpaces.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    var p = prevSpaces[k]; var c = curSpaces[k];
                    if (Math.Abs(p.Space - c.Space) >= 0.5)
                        events.Add(new($"STC_{yd.Year}_{seq++:D3}", effDate, StorageChangeType.ModifyUserSpace, c.Stn, k, c.Tier, c.Reach, p.Space, c.Space, IsStreamflowAcct: c.IsFlow, Notes: $"Space changed {prevYear}->{yd.Year}: {p.Space:F1}->{c.Space:F1} AF"));
                }
            }

            // Extract official Table 4 TRANSFERS & RNT POOL entries for this water year
            string? rpt = LegacySpaceholderLoader.FindStorageReportContent(dataDir, yd.Year);
            var stouseUse = LegacySpaceholderLoader.LoadStouseUse(dataDir, yd.Year);
            int t4Idx = rpt?.IndexOf("TABLE  4", StringComparison.OrdinalIgnoreCase) ?? -1;
            if (t4Idx >= 0)
            {
                string t4 = rpt![t4Idx..];
                int t5Idx = t4.IndexOf("TABLE  5", StringComparison.OrdinalIgnoreCase);
                if (t5Idx > 0) t4 = t4[..t5Idx];
                bool hasAfterLoss = t4.Contains("AFTER LOSS", StringComparison.OrdinalIgnoreCase);
                foreach (var line in t4.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var m = TableRowRegex().Match(line.Replace('*', ' ')); // STORPT flags some entries with '*' (e.g. WY2003 "1789.0*")
                    if (!m.Success || !int.TryParse(m.Groups[1].Value, out int stn)) continue;
                    var nums = m.Groups[3].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0.0).ToList();
                    // Columns end "... SUBTOTAL TRANSFERS RNT POOL TOTAL [AFTER LOSS]"; WY2001 and earlier have no AFTER LOSS column.
                    int tail = hasAfterLoss ? 4 : 3;
                    if (nums.Count >= tail + 4)
                    {
                        double netXfer = nums[^tail] + nums[^(tail - 1)]; // TRANSFERS + RNT POOL
                        if (Math.Abs(netXfer) >= 0.5)
                            events.Add(new($"STC_{yd.Year}_{seq++:D3}", new DateOnly(yd.Year, 6, 1), StorageChangeType.StorageTransfer, stn, $"USER_{stn}__T1", 1, basin.StationToReach.GetValueOrDefault(stn, 1), 0.0, 0.0, netXfer, Notes: $"WY{yd.Year} STORPT Table 4 Transfers ({nums[^4]:+0.0;-0.0}) + Rental Pool ({nums[^3]:+0.0;-0.0})")); // Pool accounts release what they actually used (.STOUSE); unused rental stays (e.g. WY2008 POWER GENERATION used 0 of 6,340).
                            double poolRelease = stouseUse.Count > 0 ? Math.Min(netXfer, stouseUse.GetValueOrDefault(stn)) : netXfer;
                            if (stn is 99999200 or 99999950 or 99999300 or 99999060 && netXfer > 0 && poolRelease > 0.05) events.Add(new($"STC_{yd.Year}_{seq++:D3}", new DateOnly(yd.Year, 8, 15), StorageChangeType.StorageTransfer, stn, $"USER_{stn}__T1", 1, basin.StationToReach.GetValueOrDefault(stn, 1), 0.0, 0.0, -poolRelease, Notes: $"WY{yd.Year} Instream/Pool release"));
                    }
                }
            }

            prevSpaces = curSpaces; prevYear = yd.Year;
        }
        return events;
    }

    public static int ExportStorageEventsJson(BasinConfiguration basin, string dataDir, string outJsonPath)
    {
        var events = BuildContinuousStorageEvents(basin, dataDir);
        Directory.CreateDirectory(Path.GetDirectoryName(outJsonPath)!);
        File.WriteAllText(outJsonPath, JsonSerializer.Serialize(events, new JsonSerializerOptions { WriteIndented = true }));
        return events.Count;
    }
}


