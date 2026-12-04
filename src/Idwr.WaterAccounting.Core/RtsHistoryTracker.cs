namespace Idwr.WaterAccounting.Core;

public record RtsChangeEvent(int Year, string EventType, DateOnly PriorityDate, string FromStation, string ToStation, double DeltaCfs, string Details);

public static class RtsHistoryTracker
{
    public static List<RtsChangeEvent> AnalyzeAnnualChanges(string basinDataDir)
    {
        var events = new List<RtsChangeEvent>();
        if (!Directory.Exists(basinDataDir)) return events;

        var yearDirs = Directory.GetDirectories(basinDataDir)
            .Select(d => (Dir: d, Ok: int.TryParse(Path.GetFileName(d), out int y), Year: y))
            .Where(x => x.Ok).OrderBy(x => x.Year).ToList();

        Dictionary<(string Stn, DateOnly PDate), double>? prevSnapshot = null;
        int prevYear = 0;

        foreach (var yd in yearDirs)
        {
            var rtsFile = LegacyBasinBuilder.EnumerateLegacyFiles(yd.Dir, "rts").OrderByDescending(x => x.Content.Length).FirstOrDefault();
            if (string.IsNullOrEmpty(rtsFile.Content)) continue;

            var parsed = LegacyFortranParser.ParseRts(rtsFile.Content);
            if (parsed.Count <= 2) continue;

            var (consolidated, _) = SlidingScaleWaterRightSplitter.ConsolidateAndVerifyFromRts(parsed);
            var curSnapshot = consolidated.Where(r => !r.IsStorageRight)
                .GroupBy(r => (r.OwnerName, r.PriorityDate))
                .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.MaxRateCfs), 3));

            if (prevSnapshot is not null)
            {
                var losses = new List<(string Stn, DateOnly PDate, double Cfs)>();
                var gains = new List<(string Stn, DateOnly PDate, double Cfs)>();

                foreach (var key in prevSnapshot.Keys.Union(curSnapshot.Keys))
                {
                    double diff = Math.Round(curSnapshot.GetValueOrDefault(key, 0.0) - prevSnapshot.GetValueOrDefault(key, 0.0), 3);
                    if (Math.Abs(diff) < 0.02) continue;
                    if (diff < 0) losses.Add((key.Item1, key.Item2, Math.Abs(diff)));
                    else gains.Add((key.Item1, key.Item2, diff));
                }

                var matchedLoss = new HashSet<int>();
                var matchedGain = new HashSet<int>();
                for (int i = 0; i < losses.Count; i++)
                {
                    for (int j = 0; j < gains.Count; j++)
                    {
                        if (matchedGain.Contains(j)) continue;
                        if (losses[i].PDate == gains[j].PDate && losses[i].Stn != gains[j].Stn && Math.Abs(losses[i].Cfs - gains[j].Cfs) <= 0.05)
                        {
                            matchedLoss.Add(i); matchedGain.Add(j);
                            events.Add(new RtsChangeEvent(yd.Year, "TRANSFER", losses[i].PDate, losses[i].Stn, gains[j].Stn, gains[j].Cfs,
                                $"Moved {gains[j].Cfs:F3} cfs ({losses[i].PDate}) from {losses[i].Stn} -> {gains[j].Stn} ({prevYear}->{yd.Year})"));
                            break;
                        }
                    }
                }

                for (int j = 0; j < gains.Count; j++)
                {
                    if (matchedGain.Contains(j)) continue;
                    bool existed = prevSnapshot.ContainsKey((gains[j].Stn, gains[j].PDate));
                    events.Add(new RtsChangeEvent(yd.Year, existed ? "RATE_INCREASE" : "NEW_JUNIOR_RIGHT", gains[j].PDate, "-", gains[j].Stn, gains[j].Cfs,
                        $"{(existed ? "Increased" : "Added")} +{gains[j].Cfs:F3} cfs ({gains[j].PDate}) at {gains[j].Stn} ({prevYear}->{yd.Year})"));
                }

                for (int i = 0; i < losses.Count; i++)
                {
                    if (matchedLoss.Contains(i)) continue;
                    bool exists = curSnapshot.ContainsKey((losses[i].Stn, losses[i].PDate));
                    events.Add(new RtsChangeEvent(yd.Year, exists ? "RATE_DECREASE" : "REMOVED_RIGHT", losses[i].PDate, losses[i].Stn, "-", -losses[i].Cfs,
                        $"{(exists ? "Reduced" : "Removed")} -{losses[i].Cfs:F3} cfs ({losses[i].PDate}) at {losses[i].Stn} ({prevYear}->{yd.Year})"));
                }
            }
            prevSnapshot = curSnapshot; prevYear = yd.Year;
        }
        return events;
    }

    public static List<WaterRightChangeEvent> BuildContinuousChangeEvents(BasinConfiguration basin, string basinDataDir, bool useSlidingScale = true)
    {
        var outEvents = new List<WaterRightChangeEvent>();
        if (!Directory.Exists(basinDataDir)) return outEvents;

        var yearDirs = Directory.GetDirectories(basinDataDir)
            .Select(d => (Dir: d, Ok: int.TryParse(Path.GetFileName(d), out int y), Year: y))
            .Where(x => x.Ok).OrderBy(x => x.Year).ToList();

        Dictionary<string, WaterRight>? prevRights = null;
        int prevYear = 0, seq = 1;

        foreach (var yd in yearDirs)
        {
            var rtsFile = LegacyBasinBuilder.EnumerateLegacyFiles(yd.Dir, "rts").OrderByDescending(x => x.Content.Length).FirstOrDefault();
            if (string.IsNullOrEmpty(rtsFile.Content)) continue;

            var parsed = LegacyFortranParser.ParseRts(rtsFile.Content, basin.StationToReach);
            if (parsed.Count <= 2) continue;

            var (consolidated, _) = SlidingScaleWaterRightSplitter.ConsolidateAndVerifyFromRts(parsed);
            var scaled = SlidingScaleWaterRightSplitter.ApplySlidingScale(consolidated, SlidingScaleConfig.BoiseDefault(basin.BasinId.Contains("boise") && useSlidingScale));
            var curRights = scaled.GroupBy(r => r.RightId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            if (prevRights is not null)
            {
                var effDate = new DateOnly(yd.Year - 1, 11, 1);
                var removed = prevRights.Keys.Except(curRights.Keys, StringComparer.OrdinalIgnoreCase).Select(k => prevRights[k]).ToList();
                var added = curRights.Keys.Except(prevRights.Keys, StringComparer.OrdinalIgnoreCase).Select(k => curRights[k]).ToList();
                var matchedRem = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var matchedAdd = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var rem in removed.Where(x => !x.IsStorageRight))
                {
                    var dst = added.FirstOrDefault(a => !matchedAdd.Contains(a.RightId) && !a.IsStorageRight && a.PriorityDate == rem.PriorityDate && a.OwnerName != rem.OwnerName && Math.Abs(a.MaxRateCfs - rem.MaxRateCfs) <= 0.05);
                    if (dst is not null)
                    {
                        matchedRem.Add(rem.RightId); matchedAdd.Add(dst.RightId);
                        outEvents.Add(new($"WRC_{yd.Year}_{seq++:D3}", effDate, WaterRightChangeType.TransferRight, rem.RightId, dst.RightId, dst.OwnerName, dst.PriorityDate, dst.ReachIndex, dst.MaxRateCfs, dst.MaxVolumeAf, Notes: $"Historical .RTS transfer {prevYear}->{yd.Year}"));
                    }
                }

                foreach (var rem in removed.Where(x => !matchedRem.Contains(x.RightId)))
                    outEvents.Add(new($"WRC_{yd.Year}_{seq++:D3}", effDate, WaterRightChangeType.RemoveRight, rem.RightId, OwnerName: rem.OwnerName, PriorityDate: rem.PriorityDate, ReachIndex: rem.ReachIndex, RateCfs: rem.MaxRateCfs, Notes: $"Retired in WY{yd.Year} .RTS"));

                foreach (var add in added.Where(x => !matchedAdd.Contains(x.RightId)))
                    outEvents.Add(new($"WRC_{yd.Year}_{seq++:D3}", effDate, WaterRightChangeType.AddRight, add.RightId, OwnerName: add.OwnerName, PriorityDate: add.PriorityDate, ReachIndex: add.ReachIndex, RateCfs: add.MaxRateCfs, VolumeAf: add.MaxVolumeAf, IsStorageRight: add.IsStorageRight, IsRefillRight: add.IsRefillRight, SeasonStart: add.SeasonStart, SeasonEnd: add.SeasonEnd, Notes: $"Added in WY{yd.Year} .RTS"));

                foreach (var id in prevRights.Keys.Intersect(curRights.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    var p = prevRights[id]; var c = curRights[id];
                    if (Math.Abs(p.MaxRateCfs - c.MaxRateCfs) >= 0.02 || p.ReachIndex != c.ReachIndex || p.PriorityDate != c.PriorityDate)
                        outEvents.Add(new($"WRC_{yd.Year}_{seq++:D3}", effDate, WaterRightChangeType.ModifyRight, c.RightId, OwnerName: c.OwnerName, PriorityDate: c.PriorityDate, ReachIndex: c.ReachIndex, RateCfs: c.MaxRateCfs, VolumeAf: c.MaxVolumeAf, Notes: $"Modified {prevYear}->{yd.Year}: {p.MaxRateCfs:F2}->{c.MaxRateCfs:F2} cfs, Reach {p.ReachIndex}->{c.ReachIndex}"));
                }
            }
            prevRights = curRights; prevYear = yd.Year;
        }
        return outEvents;
    }

    public static int ExportChangeEventsJson(BasinConfiguration basin, string basinDataDir, string outJsonPath, bool useSlidingScale = true)
    {
        var events = BuildContinuousChangeEvents(basin, basinDataDir, useSlidingScale);
        var json = System.Text.Json.JsonSerializer.Serialize(events, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(Path.GetDirectoryName(outJsonPath)!);
        File.WriteAllText(outJsonPath, json);
        return events.Count;
    }
}
