using System.Text.Json;
using System.Text.Json.Serialization;

namespace Idwr.WaterAccounting.Core;

public enum WaterRightChangeType { AddRight, ModifyRight, RemoveRight, TransferRight }

public record WaterRightChangeEvent(
    string ChangeId,
    DateOnly EffectiveDate,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WaterRightChangeType ChangeType,
    string RightId,
    string? TargetRightId = null,
    string? OwnerName = null,
    DateOnly? PriorityDate = null,
    int? ReachIndex = null,
    double? RateCfs = null,
    double? VolumeAf = null,
    bool IsStorageRight = false,
    bool IsRefillRight = false,
    string SeasonStart = "01-01",
    string SeasonEnd = "12-31",
    string? Notes = null);

public record WaterRightAuditEntry(string ChangeId, DateOnly EffectiveDate, WaterRightChangeType ChangeType, string RightId, string Status, string Details);

public static class WaterRightChangeEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static List<WaterRightChangeEvent> LoadFromFile(string? path) =>
        (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            ? (JsonSerializer.Deserialize<List<WaterRightChangeEvent>>(File.ReadAllText(path), JsonOpts) ?? new())
            : new();

    public static void ApplyEventsForDate(List<WaterRight> rights, IEnumerable<WaterRightChangeEvent>? events, DateOnly date, List<WaterRightAuditEntry>? auditOut = null)
    {
        if (events is null) return;
        foreach (var ev in events.Where(e => e.EffectiveDate == date))
        {
            switch (ev.ChangeType)
            {
                case WaterRightChangeType.AddRight:
                    rights.RemoveAll(r => r.RightId.Equals(ev.RightId, StringComparison.OrdinalIgnoreCase));
                    rights.Add(new WaterRight(ev.RightId, ev.OwnerName ?? ev.RightId, ev.PriorityDate ?? date, ev.ReachIndex ?? 1, ev.RateCfs ?? 0.0, ev.VolumeAf ?? double.PositiveInfinity, ev.IsStorageRight, ev.IsRefillRight, ev.SeasonStart, ev.SeasonEnd));
                    auditOut?.Add(new(ev.ChangeId, date, ev.ChangeType, ev.RightId, "APPLIED", $"Added {ev.RateCfs ?? 0:F2} cfs at Reach {ev.ReachIndex ?? 1}"));
                    break;
                case WaterRightChangeType.ModifyRight:
                {
                    int idx = rights.FindIndex(r => r.RightId.Equals(ev.RightId, StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) { auditOut?.Add(new(ev.ChangeId, date, ev.ChangeType, ev.RightId, "NOT_FOUND", "RightId not found")); break; }
                    var cur = rights[idx];
                    rights[idx] = cur with { OwnerName = ev.OwnerName ?? cur.OwnerName, PriorityDate = ev.PriorityDate ?? cur.PriorityDate, ReachIndex = ev.ReachIndex ?? cur.ReachIndex, MaxRateCfs = ev.RateCfs ?? cur.MaxRateCfs, MaxVolumeAf = ev.VolumeAf ?? cur.MaxVolumeAf };
                    auditOut?.Add(new(ev.ChangeId, date, ev.ChangeType, ev.RightId, "APPLIED", $"Modified {ev.RightId}"));
                    break;
                }
                case WaterRightChangeType.RemoveRight:
                {
                    int n = rights.RemoveAll(r => r.RightId.Equals(ev.RightId, StringComparison.OrdinalIgnoreCase));
                    auditOut?.Add(new(ev.ChangeId, date, ev.ChangeType, ev.RightId, n > 0 ? "APPLIED" : "NOT_FOUND", $"Removed {n} right(s)"));
                    break;
                }
                case WaterRightChangeType.TransferRight:
                {
                    int sIdx = rights.FindIndex(r => r.RightId.Equals(ev.RightId, StringComparison.OrdinalIgnoreCase));
                    if (sIdx < 0) { auditOut?.Add(new(ev.ChangeId, date, ev.ChangeType, ev.RightId, "NOT_FOUND", "Source RightId not found")); break; }
                    var src = rights[sIdx];
                    double move = Math.Min(src.MaxRateCfs, ev.RateCfs ?? src.MaxRateCfs);
                    if (src.MaxRateCfs - move <= 1e-6) rights.RemoveAt(sIdx);
                    else rights[sIdx] = src with { MaxRateCfs = src.MaxRateCfs - move };
                    string dstId = string.IsNullOrWhiteSpace(ev.TargetRightId) ? $"{ev.RightId}_XFER" : ev.TargetRightId!;
                    int dIdx = rights.FindIndex(r => r.RightId.Equals(dstId, StringComparison.OrdinalIgnoreCase));
                    if (dIdx >= 0) rights[dIdx] = rights[dIdx] with { MaxRateCfs = rights[dIdx].MaxRateCfs + move, ReachIndex = ev.ReachIndex ?? rights[dIdx].ReachIndex };
                    else rights.Add(src with { RightId = dstId, OwnerName = ev.OwnerName ?? src.OwnerName, ReachIndex = ev.ReachIndex ?? src.ReachIndex, MaxRateCfs = move });
                    auditOut?.Add(new(ev.ChangeId, date, ev.ChangeType, ev.RightId, "APPLIED", $"Transferred {move:F2} cfs -> {dstId}"));
                    break;
                }
            }
        }
    }
}
