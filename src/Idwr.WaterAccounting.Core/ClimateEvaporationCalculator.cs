using System.Globalization;

namespace Idwr.WaterAccounting.Core;

public sealed record DailyClimateObservation(
    DateOnly Date,
    int ReservoirId,
    double? TempMaxF,
    double? TempMinF,
    double PrecipInches,
    double? PanEvapInches,
    double? SurfaceAreaAcres
);

public static class ClimateEvaporationCalculator
{
    public const double DefaultPanCoefficient = 0.70;
    public const double DefaultIdahoLatitudeDeg = 43.6;

    /// <summary>
    /// Computes daily net evaporation (AF) from PanEvapInches * panCoeff or Hargreaves temperature ET0,
    /// minus PrecipInches, multiplied by SurfaceAreaAcres (tabulated piecewise-linear curve or power-law fallback).
    /// </summary>
    public static double ComputeDailyNetEvapAf(
        DailyClimateObservation obs,
        double currentStorageAf,
        double maxCapacityAf,
        IReadOnlyList<AreaCapacityPoint>? areaCapacityCurve = null,
        double panCoefficient = DefaultPanCoefficient,
        double latitudeDeg = DefaultIdahoLatitudeDeg)
    {
        double grossEvapInches;
        if (obs.PanEvapInches is > 0.0)
        {
            grossEvapInches = obs.PanEvapInches.Value * panCoefficient;
        }
        else if (obs.TempMaxF.HasValue && obs.TempMinF.HasValue)
        {
            double tmaxC = (obs.TempMaxF.Value - 32.0) * 5.0 / 9.0;
            double tminC = (obs.TempMinF.Value - 32.0) * 5.0 / 9.0;
            double tmeanC = 0.5 * (tmaxC + tminC);
            double td = Math.Max(0.0, tmaxC - tminC);

            int doy = obs.Date.DayOfYear;
            double phi = latitudeDeg * Math.PI / 180.0;
            double dr = 1.0 + 0.033 * Math.Cos(2.0 * Math.PI * doy / 365.0);
            double delta = 0.409 * Math.Sin(2.0 * Math.PI * doy / 365.0 - 1.39);
            double ws = Math.Acos(Math.Clamp(-Math.Tan(phi) * Math.Tan(delta), -1.0, 1.0));
            double raMm = (24.0 * 60.0 / Math.PI) * 0.0820 * dr *
                          (ws * Math.Sin(phi) * Math.Sin(delta) + Math.Cos(phi) * Math.Cos(delta) * Math.Sin(ws));

            double et0Mm = 0.0023 * (tmeanC + 17.8) * Math.Sqrt(td) * raMm;
            grossEvapInches = Math.Max(0.0, et0Mm / 25.4);
        }
        else
        {
            grossEvapInches = 0.0;
        }

        double netDepthFt = (grossEvapInches - obs.PrecipInches) / 12.0;
        double areaAcres = obs.SurfaceAreaAcres
            ?? InterpolateSurfaceAreaAcres(currentStorageAf, maxCapacityAf, areaCapacityCurve);
        return netDepthFt * areaAcres;
    }

    public static double InterpolateSurfaceAreaAcres(
        double storageAf,
        double capacityAf,
        IReadOnlyList<AreaCapacityPoint>? curve)
    {
        if (storageAf <= 0.0) return 0.0;
        if (curve is { Count: >= 2 })
        {
            var pts = curve.OrderBy(p => p.StorageAf).ToList();
            if (storageAf <= pts[0].StorageAf)
            {
                if (pts[0].StorageAf <= 0.0) return Math.Max(0.0, pts[0].SurfaceAreaAcres);
                return pts[0].SurfaceAreaAcres * (storageAf / pts[0].StorageAf);
            }
            for (int i = 0; i < pts.Count - 1; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                if (storageAf <= p1.StorageAf)
                {
                    double span = p1.StorageAf - p0.StorageAf;
                    if (span <= 0.0) return p0.SurfaceAreaAcres;
                    double t = (storageAf - p0.StorageAf) / span;
                    return p0.SurfaceAreaAcres + t * (p1.SurfaceAreaAcres - p0.SurfaceAreaAcres);
                }
            }
            return pts[^1].SurfaceAreaAcres;
        }
        return EstimateSurfaceAreaAcres(storageAf, capacityAf);
    }

    public static double EstimateSurfaceAreaAcres(double storageAf, double capacityAf)
    {
        if (storageAf <= 0.0) return 0.0;
        double cap = Math.Max(capacityAf, storageAf);
        double fullPoolAcres = cap / 45.0;
        return fullPoolAcres * Math.Pow(storageAf / cap, 0.67);
    }

    public static List<DailyClimateObservation> LoadCsv(string csvPath)
    {
        var list = new List<DailyClimateObservation>();
        if (string.IsNullOrWhiteSpace(csvPath) || !File.Exists(csvPath)) return list;

        var inv = CultureInfo.InvariantCulture;
        foreach (var line in File.ReadLines(csvPath).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');
            if (cols.Length < 5 || !DateOnly.TryParse(cols[0].Trim(), inv, DateTimeStyles.None, out var date)) continue;

            int resId = int.TryParse(cols[1].Trim(), out var r) ? r : 0;
            double? tmax = double.TryParse(cols[2].Trim(), inv, out var tx) ? tx : null;
            double? tmin = double.TryParse(cols[3].Trim(), inv, out var tn) ? tn : null;
            double precip = double.TryParse(cols[4].Trim(), inv, out var pr) ? pr : 0.0;
            double? pan = (cols.Length > 5 && double.TryParse(cols[5].Trim(), inv, out var pn)) ? pn : null;
            double? area = (cols.Length > 6 && double.TryParse(cols[6].Trim(), inv, out var ar)) ? ar : null;

            list.Add(new DailyClimateObservation(date, resId, tmax, tmin, precip, pan, area));
        }
        return list;
    }

    public static Dictionary<DateOnly, double> BuildDailyEvapOverrides(
        IEnumerable<DailyClimateObservation> climateRows,
        IReadOnlyDictionary<DateOnly, double> physStorageByDate,
        IReadOnlyList<ReservoirDefinition> reservoirs,
        double panCoefficient = DefaultPanCoefficient)
    {
        double totalCap = reservoirs.Sum(r => r.ContractCapacityAf);
        var resById = reservoirs.ToDictionary(r => r.StationId);
        var result = new Dictionary<DateOnly, double>();

        foreach (var grp in climateRows.GroupBy(c => c.Date))
        {
            double basinStor = physStorageByDate.GetValueOrDefault(grp.Key, totalCap * 0.6);
            double sumAf = 0.0;
            foreach (var row in grp)
            {
                if (resById.TryGetValue(row.ReservoirId, out var res) && totalCap > 0.0)
                {
                    double resStor = basinStor * (res.ContractCapacityAf / totalCap);
                    sumAf += ComputeDailyNetEvapAf(row, resStor, res.ContractCapacityAf, res.AreaCapacityCurve, panCoefficient);
                }
                else
                {
                    var fallbackCurve = reservoirs.Count == 1 ? reservoirs[0].AreaCapacityCurve : null;
                    sumAf += ComputeDailyNetEvapAf(row, basinStor, totalCap, fallbackCurve, panCoefficient);
                }
            }
            result[grp.Key] = sumAf;
        }
        return result;
    }
}


