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
}

