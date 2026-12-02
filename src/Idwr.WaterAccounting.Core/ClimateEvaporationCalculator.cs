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
    /// Computes daily net evaporation (AF) from either PanEvapInches * panCoeff or Hargreaves temperature ET0,
    /// minus PrecipInches, multiplied by SurfaceAreaAcres (or estimated from physical storage if omitted).
    /// </summary>
    public static double ComputeDailyNetEvapAf(
        DailyClimateObservation obs,
        double currentStorageAf,
        double maxCapacityAf,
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

            // Extraterrestrial radiation Ra (mm/day) for Julian day & latitude
            int doy = obs.Date.DayOfYear;
            double phi = latitudeDeg * Math.PI / 180.0;
            double dr = 1.0 + 0.033 * Math.Cos(2.0 * Math.PI * doy / 365.0);
            double delta = 0.409 * Math.Sin(2.0 * Math.PI * doy / 365.0 - 1.39);
            double ws = Math.Acos(Math.Clamp(-Math.Tan(phi) * Math.Tan(delta), -1.0, 1.0));
            double raMm = (24.0 * 60.0 / Math.PI) * 0.0820 * dr *
                          (ws * Math.Sin(phi) * Math.Sin(delta) + Math.Cos(phi) * Math.Cos(delta) * Math.Sin(ws));

            // Hargreaves ET0 (mm/day -> inches/day)
            double et0Mm = 0.0023 * (tmeanC + 17.8) * Math.Sqrt(td) * raMm;
            grossEvapInches = Math.Max(0.0, et0Mm / 25.4);
        }
        else
        {
            grossEvapInches = 0.0;
        }

        double netDepthFt = (grossEvapInches - obs.PrecipInches) / 12.0;
        double areaAcres = obs.SurfaceAreaAcres ?? EstimateSurfaceAreaAcres(currentStorageAf, maxCapacityAf);
        return netDepthFt * areaAcres;
    }

    public static double EstimateSurfaceAreaAcres(double storageAf, double capacityAf)
    {
        if (storageAf <= 0.0) return 0.0;
        double cap = Math.Max(capacityAf, storageAf);
        // Typical Idaho canyon-reservoir power-law area-storage approximation (~45 ft mean depth at full pool)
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
        double totalBasinCapacityAf,
        double panCoefficient = DefaultPanCoefficient)
    {
        var result = new Dictionary<DateOnly, double>();
        foreach (var grp in climateRows.GroupBy(c => c.Date))
        {
            double stor = physStorageByDate.GetValueOrDefault(grp.Key, totalBasinCapacityAf * 0.6);
            double sumAf = 0.0;
            foreach (var row in grp)
            {
                sumAf += ComputeDailyNetEvapAf(row, stor, totalBasinCapacityAf, panCoefficient);
            }
            result[grp.Key] = sumAf;
        }
        return result;
    }
}
