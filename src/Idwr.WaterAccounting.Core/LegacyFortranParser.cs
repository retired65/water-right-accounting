using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

public static partial class LegacyFortranParser
{
    public const double CfsToAf = 1.9834710743801653;

    // Record types: F flow, R reservoir, E exchange well / evaporation, and diversions D, X, W and P (WD01 pumps: without P every Snake pump record
    // was swallowed into the preceding record's payload and pumps read as zero diversion).
    [GeneratedRegex(@"(\d{8})([FDWRXEP])(\d{7})(.*?)(?=\d{8}[FDWRXEP]\d{7}|$)", RegexOptions.Singleline)]
    private static partial Regex HstRecordRegex();

    public static readonly Dictionary<int, (int Up, int Dn)> MainstemGages = new()
    {
        { 1, (13185000, 13186000) }, { 2, (13186000, 13190500) }, { 3, (13190500, 13194100) },
        { 4, (13194100, 13200000) }, { 5, (13200000, 13202000) }, { 6, (13202000, 13203600) },
        { 7, (13203600, 13205500) }, { 8, (13205500, 13206000) }, { 9, (13206000, 13210050) },
        { 10, (13210050, 13211000) }, { 11, (13211000, 13212500) }, { 12, (13212500, 13213000) }
    };

    public static readonly Dictionary<int, int> Section38_1ParentMap = new()
    {
        { 13202995, 13203000 }, // Penitentiary -> New York
        { 13210989, 13209480 }  // Caldwell Highline -> Phyllis
    };

    public static readonly Dictionary<int, int> StationToReach = new()
    {
        { 13190000, 2 }, { 13194000, 3 }, { 13201500, 5 }, { 13202995, 6 }, { 13203000, 6 },
        { 13203527, 7 }, { 13203760, 7 }, { 13204005, 7 }, { 13204060, 7 }, { 13204190, 7 },
        { 13204200, 7 }, { 13205515, 8 }, { 13205517, 8 }, { 13205622, 8 }, { 13205640, 8 },
        { 13205641, 8 }, { 13205643, 8 }, { 13206090, 9 }, { 13206092, 9 }, { 13206265, 9 },
        { 13208710, 9 }, { 13209480, 10 }, { 13209482, 10 }, { 13209630, 10 }, { 13209990, 10 },
        { 13210984, 11 }, { 13210989, 11 }, { 13210992, 11 }, { 13210993, 11 }, { 13211725, 11 },
        { 13211735, 11 }, { 13211825, 11 }, { 13212548, 12 }, { 13212832, 12 }, { 13212954, 12 }
    };

    public static readonly (int Stn, string Name, double Arr, double And, double Lp, int Reach)[] OfficialUsers =
    {
        (13189600, "TRINITY_SPRINGS", 0, 800, 0, 2),
        (13201050, "LUCKY_PEAK_NURSERY", 200, 0, 0, 6),
        (13201990, "FISH_AND_GAME_FLOW", 0, 0, 50000, 6),
        (13201991, "USBR_FLOW", 0, 0, 143352, 6),
        (13203000, "NEW_YORK", 254571, 359662, 0, 6),
        (13203527, "SURPRIS_VY_MICRON", 0, 3000, 0, 7),
        (13203760, "RIDENBAUGH", 3832, 15137, 0, 7),
        (13204005, "BUBB", 0, 543, 500, 7),
        (13204060, "ROSSI_MILL", 0, 0, 700, 7),
        (13204190, "BOISE_CITY", 0, 0, 1000, 7),
        (13204200, "BOISE_WATER_CORP", 0, 1000, 0, 7),
        (13205515, "SETTLERS", 2878, 6082, 10000, 8),
        (13205517, "DAVIS", 0, 0, 1500, 8),
        (13205622, "THURMAN_MILL", 0, 0, 800, 8),
        (13205640, "FARMERS_UNION", 2874, 5727, 10000, 8),
        (13205641, "BOISE_VALLEY", 0, 961, 2500, 8),
        (13205643, "CAPITOL_VIEW", 0, 460, 300, 8),
        (13206090, "NEW_DRY_CREEK", 0, 1296, 3000, 9),
        (13206092, "NEW_UNION", 0, 0, 1400, 9),
        (13206265, "BALLENTYNE", 0, 376, 1300, 9),
        (13208710, "MIDDLETON", 0, 0, 11000, 9),
        (13209480, "PHYLLIS", 21018, 25582, 16000, 10),
        (13209482, "EUREKA_1", 0, 0, 2800, 10),
        (13209630, "LITTLE_PIONEER", 0, 2174, 500, 10),
        (13209990, "CANYON_COUNTY", 0, 0, 6000, 10),
        (13210992, "SEBREE", 1227, 0, 0, 11),
        (99999050, "ANDERSON_DAM_POWER", 0, 400, 0, 2),
        (99999080, "ANDSN_UNCONTRACTED", 0, 41000, 0, 2),
        (99999100, "EAGLE_IS_CANALS", 0, 0, 1718, 8)
    };
    // Decree order (option SlidingScaleDecreeOrder): BOIWRA.RTS lists the sliding-scale rights in passes (Stewart 60%, 15%, 25%; then the Bryan rights with the Arrowrock right in their
    // ladder; then later storage rights) and BOIWRA allocates in file order. Bryan Decree (1929) / Sutton Order (1932): cuts go to 75% and
    // then 60%, latest right first, and Arrowrock (1911) is cut in its entirety before any prior right is cut. Every line after the first
    // pass reset therefore gets a priority in a band just after the last first-pass date, in file order (equal raw dates in a pass share a
    // day), so sorting by priority reproduces BOIWRA's order. (The earlier +100 years per pass put the unshifted storage rights - Arrowrock
    // 1911, Anderson 1940, Lucky Peak 1963 - ahead of the 15% and 25% parts.)
    private static DateOnly GetPassAdjustedDate(DateOnly rawDate, bool isStor, ref DateOnly prevPri, ref int ssPass, ref DateOnly bandBase, ref int bandDay, ref string lastKey, ref DateOnly maxPass0, bool decreeOrder)
    {
        if (!decreeOrder)
        {
            // older encoding: +100 years per pass; storage rights keep their dates and so rank ahead of the cut parts (not BOIWRA's file order)
            if (!isStor && prevPri != DateOnly.MinValue && rawDate < prevPri && (rawDate == new DateOnly(1864, 6, 1) || rawDate == new DateOnly(1894, 7, 2) || rawDate == new DateOnly(1911, 1, 13))) ssPass++;
            if (!isStor) prevPri = rawDate;
            return ssPass > 0 ? rawDate.AddYears(100 * ssPass) : rawDate;
        }
        if (!isStor && prevPri != DateOnly.MinValue && rawDate < prevPri && (rawDate == new DateOnly(1864, 6, 1) || rawDate == new DateOnly(1894, 7, 2) || rawDate == new DateOnly(1911, 1, 13)))
        {
            if (ssPass == 0) bandBase = maxPass0;
            ssPass++;
        }
        if (!isStor) prevPri = rawDate;
        if (ssPass == 0) { if (rawDate > maxPass0) maxPass0 = rawDate; return rawDate; }
        string key = $"{ssPass}|{rawDate:yyyyMMdd}|{isStor}";
        if (key != lastKey) { bandDay++; lastKey = key; }
        return bandBase.AddDays(bandDay);
    } public static DateOnly JulianToDate(int yyyyddd)
    {
        int yr = yyyyddd / 1000;
        int doy = Math.Clamp(yyyyddd % 1000, 1, 366);
        return new DateOnly(yr, 1, 1).AddDays(doy - 1);
    }

    public static string? ReadYearText(string baseDir, int year, string ext)
    {
        var yearFolder = Path.Combine(baseDir, year.ToString("D4"));
        if (!Directory.Exists(yearFolder)) return null;
        string yy = (year % 100).ToString("D2"), yyyy = year.ToString("D4"), e = ext.TrimStart('.').ToLowerInvariant();
        string[] targets = { $"boia{yy}.{e}", $"boia{yyyy}.{e}", $"boiwra.{e}" };
        foreach (var file in Directory.EnumerateFiles(yearFolder, "*", SearchOption.AllDirectories))
        {
            string rawName = Path.GetFileName(file).ToLowerInvariant();
            int semi = rawName.IndexOf(';');
            string name = semi >= 0 ? rawName[..semi] : rawName;
            if (!name.Contains("dupe") && !name.Contains("ben") && targets.Contains(name)) return File.ReadAllText(file);
        }
        foreach (var zip in Directory.EnumerateFiles(yearFolder, "*.zip", SearchOption.AllDirectories))
        {
            using var archive = ZipFile.OpenRead(zip);
            foreach (var entry in archive.Entries.Where(en => { var n = en.Name.ToLowerInvariant(); int sc = n.IndexOf(';'); return targets.Contains(sc >= 0 ? n[..sc] : n); }))
            {
                using var sr = new StreamReader(entry.Open());
                return sr.ReadToEnd();
            }
        }
        return null;
    }

    public static string? FindRtsWithFallback(string baseDir, int year)
    {
        var txt = ReadYearText(baseDir, year, "rts");
        if (txt is not null) return txt;
        for (int offset = 1; offset <= 10; offset++)
        {
            txt = ReadYearText(baseDir, year - offset, "rts") ?? ReadYearText(baseDir, year + offset, "rts");
            if (txt is not null) return txt;
        }
        return null;
    }

    private static int ParseFixedInt(string s, int start, int len, int fb = 0) => (s.Length > start && int.TryParse(s.AsSpan(start, Math.Min(len, s.Length - start)).Trim(), out int v)) ? v : fb;
    private static double ParseFixedDbl(string s, int start, int len, double fb = 0.0) => (s.Length > start && double.TryParse(s.AsSpan(start, Math.Min(len, s.Length - start)).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)) ? v : fb;

    public static List<WaterRight> ParseRts(string text, IReadOnlyDictionary<int, int>? stationToReach = null, double[]? storageRightCaps = null, bool decreeOrder = false)
    {
        var list = new List<WaterRight>();
        // RST caps change by year (e.g. Lucky Peak 207,531 / last fill 56,839 in WY2004 vs 228,169 / 36,201 in WY2005): prefer the year's own DATA RST.
        double[] caps = storageRightCaps is { Length: > 0 } ? storageRightCaps
            : (stationToReach is not null && stationToReach.Keys.Any(k => k >= 10000000 && k < 11000000)) ? new[] { 1421000.0, 0.0, 0.0, 75000.0 } : new[] { 260624.0, 11600.0, 413770.4, 228169.0, 36259.6, 36201.0 };
        int idx = 0, ssPass = 0, bandDay = 0; DateOnly prevPri = DateOnly.MinValue, bandBase = DateOnly.MinValue, maxPass0 = DateOnly.MinValue; string lastKey = "";
        var rawLines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(l => l.Length < 160 ? new[] { l } : System.Text.RegularExpressions.Regex.Split(l, "(?=(?:1000|18[0-9]{2}|19[0-9]{2}|20[0-9]{2})[0-9]{4}\\s)").Where(x => x.Length >= 25 && char.IsDigit(x[0])).Select(x => "  " + x));
        foreach (var raw in rawLines)
        {
            idx++;
            if (raw.Length < 25) continue;
            int iy, im, id, stn, iv, jr, kbg, ken; double cfs, svl;
            if (raw.Length >= 33 && char.IsWhiteSpace(raw[8]))
            {
                if (!int.TryParse(raw.AsSpan(0, 4), out iy) || !int.TryParse(raw.AsSpan(4, 2), out im) ||
                    !int.TryParse(raw.AsSpan(6, 2), out id) || !double.TryParse(raw.AsSpan(10, 13), out cfs)) continue;
                if (!raw.AsSpan(10, 13).Contains('.')) cfs /= 1000.0;
                stn = ParseFixedInt(raw, 23, 10); iv = ParseFixedInt(raw, 33, 5); jr = ParseFixedInt(raw, 38, 5);
                svl = ParseFixedDbl(raw, 43, 6);
                kbg = ParseFixedInt(raw, 49, 5, 1); ken = ParseFixedInt(raw, 54, 5, 366);
            }
            else
            {
                if (!int.TryParse(raw.AsSpan(0, 6), out iy) || !int.TryParse(raw.AsSpan(6, 2), out im) ||
                    !int.TryParse(raw.AsSpan(8, 2), out id) || !double.TryParse(raw.AsSpan(15, 10), out cfs)) continue;
                if (!raw.AsSpan(15, 10).Contains('.')) cfs /= 1000.0;
                stn = ParseFixedInt(raw, 25, 10); iv = ParseFixedInt(raw, 35, 5); jr = ParseFixedInt(raw, 40, 5);
                svl = ParseFixedDbl(raw, 45, 6);
                kbg = ParseFixedInt(raw, 51, 5, 1); ken = ParseFixedInt(raw, 56, 5, 366);
            }
            if (kbg is < 1 or > 366) kbg = 1;
            if (ken is < 1 or > 366) ken = 366;
            bool isStor = jr >= 1; bool isInstream = jr < 0 || stn is 13201990 or 13201991;
            double maxVol = (isStor && jr >= 1 && jr <= caps.Length) ? caps[jr - 1] : double.PositiveInfinity;
            string sStart = new DateOnly(2001, 1, 1).AddDays(Math.Min(kbg, 365) - 1).ToString("MM-dd");
            string sEnd = new DateOnly(2001, 1, 1).AddDays(Math.Min(ken, 365) - 1).ToString("MM-dd");
            list.Add(new WaterRight($"R{idx:D3}_{stn}", isStor ? $"RES_RIGHT_{jr}" : $"STN_{stn}",
                GetPassAdjustedDate(new DateOnly(Math.Clamp(iy, 1850, 2100), Math.Clamp(im, 1, 12), Math.Clamp(id, 1, DateTime.DaysInMonth(Math.Clamp(iy, 1850, 2100), Math.Clamp(im, 1, 12)))), isStor, ref prevPri, ref ssPass, ref bandBase, ref bandDay, ref lastKey, ref maxPass0, decreeOrder),
                (stationToReach is not null && stationToReach.TryGetValue(stn, out int mappedR) ? mappedR : StationToReach.GetValueOrDefault(stn, 6)), cfs, maxVol, isStor, isStor && iy >= 1965, sStart, sEnd,
                SeasonalVolumeLimitAf: svl > 0.0 ? svl : double.PositiveInfinity, SeasonStartDoy: kbg, SeasonEndDoy: ken, RightTypeCode: (jr == 0 && stn is 13201990 or 13201991) ? -2 : jr, SpecialRuleCode: iv));
        }
        return list;
    }

    /// <summary>BOIWRA section 18-2 reservoir evaporation (AF/day) for the reach-gain calculation: within the season, pan evaporation from the
    /// pan reservoir's record (default when missing or out of range) times the reservoir's pan factor, lake evap = coefficient × pan − precip
    /// (precip only if ≥ threshold, net not below 0), times surface area interpolated from the content–area curve at the previous day's contents.</summary>
    public static double ComputeLegacyReservoirEvapAf(LegacyEvaporationConfig cfg, int reservoirStn, double prevContentAf, DateOnly date, Dictionary<int, (double Pan, double Precip)>? dayRecords)
    {
        var res = cfg.Reservoirs.FirstOrDefault(r => r.StationId == reservoirStn);
        if (res is null || res.PanFactor <= 0.0 || res.ContentIntervalKaf <= 0.0 || res.SurfaceAreaKac.Length < 2) return 0.0;
        int doy = date.DayOfYear - (DateTime.IsLeapYear(date.Year) && date.DayOfYear > 59 ? 1 : 0);
        if (doy < cfg.SeasonStartDoy || doy > cfg.SeasonEndDoy) return 0.0;
        double pan = -(dayRecords?.GetValueOrDefault(cfg.PanReservoirStn).Pan ?? 0.0); // pan evaporation is stored negative
        if (pan < cfg.MinValidPanIn || pan > cfg.MaxValidPanIn) pan = cfg.DefaultPanInPerDay;
        double ev = pan * res.PanFactor;
        double pp = dayRecords?.GetValueOrDefault(reservoirStn).Precip ?? 0.0;
        if (pp < cfg.MinPrecipIn) pp = 0.0;
        double evNet = Math.Max(0.0, cfg.LakePanCoefficient * ev - pp);
        double ri = Math.Max(0.0, prevContentAf / (res.ContentIntervalKaf * 1000.0));
        int iw = Math.Min((int)ri, res.SurfaceAreaKac.Length - 2);
        double frac = ri - (int)ri;
        double areaKac = res.SurfaceAreaKac[iw] + frac * (res.SurfaceAreaKac[iw + 1] - res.SurfaceAreaKac[iw]);
        return areaKac * evNet / 0.012;
    }

    /// <summary>Days read before the accounting year in network mode, for the outlet-time shift and the gain averages.</summary>
    public const int NetworkWarmupDays = 20;

    /// <summary>Per-reservoir contents (AF) by date from the HST R records of the last <see cref="ParseHst"/> call on this thread.</summary>
    [ThreadStatic] public static Dictionary<DateOnly, Dictionary<int, double>>? LastReservoirContents;

    public static (Dictionary<DateOnly, List<DailyReachObservation>> Obs, Dictionary<DateOnly, double> Phys, Dictionary<DateOnly, double> Fish)
        ParseHst(string combinedText, int targetYear, BasinConfiguration? basin = null)
    {
        var flows = new Dictionary<DateOnly, Dictionary<int, double>>();
        var divs = new Dictionary<DateOnly, Dictionary<int, double>>();
        var res = new Dictionary<DateOnly, Dictionary<int, double>>();
        var evap = new Dictionary<DateOnly, Dictionary<int, double>>();
        var resPanPrecip = new Dictionary<DateOnly, Dictionary<int, (double Pan, double Precip)>>();
        int startMonth = Math.Clamp(basin?.AccountingYearStartMonth ?? 10, 1, 12);
        var startCutoff = new DateOnly(startMonth >= 10 ? targetYear - 1 : targetYear, startMonth, 1);
        // network mode also reads warm-up days before the accounting year: the outlet-time shift and the gain averages need the days before
        // the first accounting day (SNKWRAPC runs 16 days of history before its start date); nothing is allocated on them
        if (basin?.ReachTopology == "graph") startCutoff = startCutoff.AddDays(-NetworkWarmupDays);
        var cutoff = new DateOnly(targetYear, 10, 31);

        foreach (Match m in HstRecordRegex().Matches(combinedText))
        {
            int stn = int.Parse(m.Groups.Cast<Group>().ElementAt(1).ValueSpan);
            char typ = char.ToUpperInvariant(m.Groups.Cast<Group>().ElementAt(2).Value.First());
            var date = JulianToDate(int.Parse(m.Groups.Cast<Group>().ElementAt(3).ValueSpan));
            if (date < startCutoff || date > cutoff) continue;

            string rawPayloadUntrimmed = m.Groups.Cast<Group>().ElementAt(4).Value;
            string rawPayload = rawPayloadUntrimmed.Trim();
            double val = 0.0;
            bool skipRecord = false;
            string firstTok = rawPayload.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (typ == 'R')
            {
                // .HST reservoir record: contents, an unused 7-char field, pan evaporation (in, stored negative), precipitation (in), 7 chars each
                // after the date (e.g. WY2004 "13194000R2004172 219045         -0.32   0.00" → pan 0.32, which reproduces the legacy 38 cfs
                // Anderson evaporation on Jun 20, 2004).
                if (rawPayloadUntrimmed.Length > 7)
                {
                    double Fx(int s) => rawPayloadUntrimmed.Length > s && double.TryParse(rawPayloadUntrimmed.AsSpan(s, Math.Min(7, rawPayloadUntrimmed.Length - s)).Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out double x) ? x : 0.0;
                    if (!resPanPrecip.TryGetValue(date, out var pp)) resPanPrecip.Add(date, pp = new());
                    pp[stn] = (Fx(14), Fx(21));
                }
                if (firstTok.Contains('.') && firstTok.Length >= 11)
                {
                    string afPart = firstTok.Substring(0, firstTok.Length - 7);
                    double.TryParse(afPart, out val);
                }
                else
                {
                    var nums = rawPayload.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => double.TryParse(s, out var v) ? v : double.NaN).Where(v => !double.IsNaN(v)).ToList();
                    val = (nums.Count >= 5) ? nums.Last() : nums.FirstOrDefault();
                    if (nums.Count == 1 && val < 10.0 && rawPayloadUntrimmed.IndexOf(firstTok, StringComparison.Ordinal) >= 7)
                        skipRecord = true;
                    if (nums.Count >= 2 && nums.Count < 5 && nums[1] >= 0.0 && nums[1] < 10.0)
                    {
                        if (!evap.TryGetValue(date, out var emap)) evap.Add(date, emap = new());
                        emap[stn] = nums[1];
                    }
                }
                if (val > 2500000.0) skipRecord = true;
            }
            else
            {
                var nums = rawPayload.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => double.TryParse(s, out var v) ? v : double.NaN).Where(v => !double.IsNaN(v)).ToList();
                val = nums.FirstOrDefault();
            }
            if (skipRecord) continue;
            if (val < 0.0 || Math.Abs(val - 999999.0) < 0.5 || Math.Abs(val - 99999.9) < 0.001 || val >= 9999999.0) val = 0.0;

            // Diversion records: by default every type other than F/R/E; a basin may restrict it to what its legacy program reads (Boise
            // BOIWRA reads .HSD = D and X records only; W and Y records in the combined .HST are other gages, not diversions).
            if (typ is not ('F' or 'R' or 'E') && basin is { DiversionRecordTypes.Length: > 0 } && !basin.DiversionRecordTypes.Contains(typ, StringComparison.OrdinalIgnoreCase)) continue;
            var bucket = typ == 'F' ? flows : (typ == 'R' ? res : (typ == 'E' ? evap : divs));
            if (!bucket.TryGetValue(date, out var map)) bucket.Add(date, map = new());
            map.Remove(stn); map.Add(stn, val);
        }

        var obsByDate = new Dictionary<DateOnly, List<DailyReachObservation>>();
        var physByDate = new Dictionary<DateOnly, double>();
        var fishByDate = new Dictionary<DateOnly, double>();
        var prevRes = new Dictionary<int, double>();

        bool hasBasin = basin is not null && basin.Reaches.Count > 0;
        var measuredInstream = basin?.MeasuredInstreamStationSet ?? BasinConfiguration.DefaultMeasuredInstreamStations;
        var stnReachMap = new Dictionary<int, int>(StationToReach);
        if (hasBasin)
        {
            foreach (var sh in basin!.Spaceholders.Where(s => s.StationId > 0))
                stnReachMap[sh.StationId] = sh.ReachIndex;
            foreach (var resDef in basin.Reservoirs)
                stnReachMap[resDef.StationId] = resDef.ReachIndex;
            // The basin's own station->reach map is authoritative; the static table above uses the legacy 12-reach numbering.
            foreach (var (stn, reach) in basin.StationToReach)
                stnReachMap[stn] = reach;
        }

        var resPairs = (hasBasin && basin!.Reservoirs.Count > 0)
            ? basin.Reservoirs.Select(x => (x.StationId, x.ReachIndex)).ToArray()
            : new[] { (13190000, 2), (13194000, 3), (13201500, 5) };

        int maxReachNum = hasBasin ? basin!.Reaches.Max(r => r.ReachIndex) : 12;

        // Seed Day-1 reservoir contents from first active R-record when winter R-records are omitted (e.g. Bear Lake)
        foreach (var (rstn, _) in resPairs)
        {
            var firstVal = res.OrderBy(kv => kv.Key)
                .Select(kv => kv.Value.TryGetValue(rstn, out var v) ? (double?)v : null)
                .FirstOrDefault(v => v is > 0.0);
            if (firstVal.HasValue) prevRes[rstn] = firstVal.Value;
        }

        foreach (var d in flows.Keys.Order())
        {
            var df = new Dictionary<int, double>(flows.GetValueOrDefault(d, new())); // copy: estimated (negative-id) gages are written into it below
            var dd = divs.GetValueOrDefault(d, new());
            if (basin is { MeasuredDiversionEfficiency.Count: > 0 })
            {
                // diversions measured downstream of a canal loss: the river withdrawal is the measurement over the canal efficiency
                dd = new Dictionary<int, double>(dd);
                foreach (var (ms, me) in basin.MeasuredDiversionEfficiency) if (dd.TryGetValue(ms, out double mv) && me > 0.0) dd[ms] = mv / me;
            }
            if (basin is { ComputedTurnouts.Count: > 0 })
            {
                // network-mode turnouts from the measurements around them (all from the day's original values), the canal head keeps the rest
                dd = new Dictionary<int, double>(dd); var orig = new Dictionary<int, double>(dd);
                foreach (var t in basin.ComputedTurnouts)
                {
                    bool havePlus = t.PlusIsDiversion ? orig.ContainsKey(t.PlusStn) : df.ContainsKey(t.PlusStn);
                    if (!havePlus || !df.ContainsKey(t.MinusStn)) continue;
                    double plus = t.PlusIsDiversion ? orig[t.PlusStn] : df[t.PlusStn];
                    double amt = Math.Max(0.0, plus - df[t.MinusStn]);
                    if (t.ParentStn is int ps) { amt = Math.Min(amt, Math.Max(0.0, dd.GetValueOrDefault(ps))); dd[ps] = dd.GetValueOrDefault(ps) - amt; }
                    dd[t.Station] = dd.GetValueOrDefault(t.Station) + amt;
                }
            }
            if (basin is { DiversionDerivations.Count: > 0 })
            {
                dd = new Dictionary<int, double>(dd);
                foreach (var rule in basin.DiversionDerivations)
                {
                    double parent = dd.GetValueOrDefault(rule.ParentStn);
                    if (rule.ParentLessGage is int lg)
                    {
                        if (!dd.ContainsKey(rule.ParentStn) || !df.ContainsKey(lg)) continue;
                        double used = parent - df[lg];
                        if (rule.PlusGageExcess is [int ga, int gb]) used += Math.Max(0.0, df.GetValueOrDefault(ga) - df.GetValueOrDefault(gb));
                        used = Math.Clamp(used, 0.0, parent);
                        dd[rule.ChildStn] = dd.GetValueOrDefault(rule.ChildStn) + used;
                        dd[rule.ParentStn] = parent - used;
                        continue;
                    }
                    double child = rule.FractionOfParent is double f ? parent * f : Math.Min(dd.GetValueOrDefault(rule.ChildStn), parent);
                    if (rule.FractionOfParent is null && !dd.ContainsKey(rule.ChildStn)) continue;
                    dd[rule.ChildStn] = child;
                    dd[rule.ParentStn] = parent - child;
                }
            }
            var dr = res.GetValueOrDefault(d, new());
            physByDate.Add(d, resPairs.Sum(p => dr.TryGetValue(p.Item1, out var rv) ? rv : prevRes.GetValueOrDefault(p.Item1, 0.0)));
            fishByDate.Add(d, measuredInstream.Sum(m => dd.GetValueOrDefault(m)) * CfsToAf);

            var reachDivs = Enumerable.Range(1, maxReachNum).ToDictionary(r => r, _ => new Dictionary<string, double>());
            // canal / stream exchanges: the stream's spill into the canal (canal gage below the crossing - canal head) as a calculated diversion
            if (hasBasin)
                foreach (var x in basin!.CanalStreamExchanges.Where(x => x.StreamToCanalStation is int))
                {
                    double head = x.CanalHeadStations.Sum(s => dd.GetValueOrDefault(s));
                    if (x.HeadCapacityCfs is double cap) head = Math.Min(head, cap);   // the rest is delivered above the crossing
                    double spill = x.StreamToCanalGageStation is int sg && df.TryGetValue(sg, out double meas) ? Math.Max(0.0, meas)
                                 : Math.Max(0.0, df.GetValueOrDefault(x.CanalGageStation) - head);
                    if (spill > 0.0) dd[x.StreamToCanalStation!.Value] = spill;
                }
            foreach (var (stn, cfs) in dd)
            {
                int r = stnReachMap.GetValueOrDefault(stn, hasBasin ? 1 : 8);
                if (measuredInstream.Contains(stn)) { if (r >= 1 && r <= maxReachNum) reachDivs[r][$"INSTREAM_{stn}"] = cfs * CfsToAf; continue; } if (stn == 13210049) continue;
                if (r >= 1 && r <= maxReachNum) reachDivs[r][$"STN_{stn}"] = cfs * CfsToAf;
            }

            var deltaS = new Dictionary<int, double>();
            var de = evap.GetValueOrDefault(d, new());
            foreach (var (rstn, reach) in resPairs)
            {
                double cur = dr.TryGetValue(rstn, out var c) ? c : prevRes.GetValueOrDefault(rstn, 0.0);
                double prv = prevRes.GetValueOrDefault(rstn, cur);
                double evAf = basin?.LegacyEvaporation is { } lev
                    ? ComputeLegacyReservoirEvapAf(lev, rstn, prv, d, resPanPrecip.GetValueOrDefault(d))
                    : de.GetValueOrDefault(rstn, 0.0) * CfsToAf;
                deltaS[reach] = deltaS.GetValueOrDefault(reach) + (cur - prv) + evAf;
                prevRes[rstn] = cur;
            }

            var list = new List<DailyReachObservation>();
            if (hasBasin)
            {
                foreach (var rDef in basin!.Reaches.OrderBy(x => x.ReachIndex))
                {
                                        int r = rDef.ReachIndex;
                    double upAf = (df.GetValueOrDefault(rDef.UpstreamGageStn) + (rDef.TributaryInflowStns?.Sum(t => df.GetValueOrDefault(t)) ?? 0.0)) * CfsToAf;
                    double dnAf = (df.GetValueOrDefault(rDef.DownstreamGageStn) + (rDef.CoOutflowStns?.Sum(c => df.GetValueOrDefault(c)) ?? 0.0)) * CfsToAf; // + second outlets of a forked reach
                    if (rDef.DownstreamGageStn < 0)
                    {
                        // Estimated (unmeasured) reach end, as BOIWRA's "*" reaches: outflow = inflow - diversions - storage change, so the reach
                        // has no natural gain of its own; the next reach reads this value as its upstream inflow and carries the residual gain.
                        double divAf = reachDivs[r].Where(kv => kv.Key.StartsWith("STN_")).Sum(kv => kv.Value);
                        dnAf = Math.Max(0.0, upAf - divAf - deltaS.GetValueOrDefault(r));
                        df[rDef.DownstreamGageStn] = dnAf / CfsToAf;
                    }
                    // measured canal ends emptying into the reach (graph-derived reaches): non-natural inflow, netted out of the gain like a return
                    double retAf = (rDef.CanalInflowStns?.Sum(t => df.GetValueOrDefault(t) + de.GetValueOrDefault(t)) ?? 0.0) * CfsToAf; // canal ends (F) and exchange wells (E)
                    // measured canal returns whose canal left this reach through an unrecorded head: water that left the reach, like a diversion
                    retAf -= (rDef.CanalOutflowStns?.Sum(t => df.GetValueOrDefault(t)) ?? 0.0) * CfsToAf;
                    // canal channels (graph-derived reaches): the head flow not diverted along the channel leaves the head reach and re-enters downstream
                    foreach (var cc in basin.ComputedCanalReturns)
                    {
                        double tailAf = Math.Max(0.0, df.GetValueOrDefault(cc.HeadGage) - cc.DiversionStations.Sum(s => dd.GetValueOrDefault(s))) * CfsToAf;
                        if (cc.FromReach == r) retAf -= tailAf;
                        if (cc.ToReach == r) retAf += tailAf;
                    }
                    // Bear River Rainbow (10046000) & Dingle (10044080) offstream inlets divert from Harer-Stewart into Bear Lake
                    if (rDef.UpstreamGageStn == 10044000 && rDef.DownstreamGageStn == 10046500)
                    {
                        double inl = (df.GetValueOrDefault(10046000) + df.GetValueOrDefault(10044080)) * CfsToAf;
                        if (inl > 0.0) reachDivs[r]["STN_10046000_INLETS"] = inl;
                    }
                    else if (rDef.ReservoirStn == 10055500)
                    {
                        retAf = (df.GetValueOrDefault(10046000) + df.GetValueOrDefault(10044080)) * CfsToAf;
                    }
                    list.Add(new DailyReachObservation(d, r, upAf, dnAf, reachDivs[r], retAf, deltaS.GetValueOrDefault(r), 0.0));
                }
            }
            else
            {
                for (int r = 1; r <= 12; r++)
                {
                    var (up, dn) = MainstemGages.GetValueOrDefault(r);
                    double ret = r == 4 ? df.GetValueOrDefault(13200000) * CfsToAf : 0.0;
                    list.Add(new DailyReachObservation(d, r, df.GetValueOrDefault(up) * CfsToAf, df.GetValueOrDefault(dn) * CfsToAf,
                        reachDivs[r], ret, deltaS.GetValueOrDefault(r), 0.0));
                }
            }
            // canal-delivery gages (network mode credits): carried as FLOW_<stn>; every diversion consumer filters on STN_ / INSTREAM_
            if (hasBasin && (basin!.CanalDeliveries.Count > 0 || basin.ReachGainModels.Count > 0 || basin.DiversionSplits.Count > 0 || basin.CanalStreamReturns.Count > 0) && list.Count > 0)
                foreach (int fs in basin.CanalDeliveries.SelectMany(cr => cr.DeliveredAt.Concat(cr.BranchedAboveGage is int bg ? new[] { bg } : Array.Empty<int>())).Concat(basin.ReachGainModels.Select(gm => gm.IndexStation)).Concat(basin.DiversionSplits.Where(sp => sp.CappedVolumeGage is int).Select(sp => sp.CappedVolumeGage!.Value)).Concat(basin.CanalStreamReturns.Select(c => c.CanalEnd)).Distinct())
                    list[0].MeasuredDiversionsAf[$"FLOW_{fs}"] = df.GetValueOrDefault(fs) * CfsToAf;
            // network mode: every flow record is carried, so the physical flow estimate can anchor branch gages (e.g. Dry Bed 13038000)
            if (hasBasin && basin!.ReachTopology == "graph" && list.Count > 0)
                foreach (var (fs, q) in df) list[0].MeasuredDiversionsAf.TryAdd($"FLOW_{fs}", q * CfsToAf);
            obsByDate.Add(d, list);
        }
        LastReservoirContents = res.ToDictionary(kv => kv.Key, kv => kv.Value.Where(x => x.Value > 0.0).ToDictionary(x => x.Key, x => x.Value));
        return (obsByDate, physByDate, fishByDate);
    }
}
























