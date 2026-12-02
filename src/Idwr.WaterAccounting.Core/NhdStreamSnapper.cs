namespace Idwr.WaterAccounting.Core;

public sealed class NhdStreamSnapper
{
    private const double CellSize = 5000.0;
    private readonly Dictionary<(int Cx, int Cy), List<(double X1, double Y1, double X2, double Y2)>> _grid = new();
    public int SegmentCount { get; private set; }

    public static NhdStreamSnapper LoadDefaultIdahoLayers(string? extraShp = null)
    {
        var s = new NhdStreamSnapper();
        NhdMdbExtractor.PopulateSnapperFromIdahoMdbs(s);
        
        
        if (!string.IsNullOrWhiteSpace(extraShp)) s.AddShapefile(extraShp);
        return s;
    }

    public void AddShapefile(string shpPath)
    {
        if (!File.Exists(shpPath)) return;
        using var fs = File.OpenRead(shpPath);
        using var br = new BinaryReader(fs);
        if (fs.Length < 100) return;

        fs.Seek(36, SeekOrigin.Begin);
        bool isGeographic = Math.Abs(br.ReadDouble()) <= 180.0;
        fs.Seek(100, SeekOrigin.Begin);

        while (fs.Position + 8 <= fs.Length)
        {
            byte[] h = br.ReadBytes(8);
            long contentBytes = ((h[4] << 24) | (h[5] << 16) | (h[6] << 8) | h[7]) * 2L;
            long nextPos = fs.Position + contentBytes;
            if (nextPos > fs.Length) break;

            if (contentBytes >= 44 && (br.ReadInt32() is 3 or 13 or 23))
            {
                br.ReadBytes(32);
                int numParts = br.ReadInt32(), numPoints = br.ReadInt32();
                int[] parts = new int[numParts];
                for (int p = 0; p < numParts; p++) parts[p] = br.ReadInt32();

                var pts = new (double X, double Y)[numPoints];
                for (int k = 0; k < numPoints; k++)
                {
                    double px = br.ReadDouble(), py = br.ReadDouble();
                    pts[k] = isGeographic ? ProjectNad83ToIdtm83(px, py) : (px, py);
                }

                for (int p = 0; p < numParts; p++)
                {
                    int end = (p + 1 < numParts) ? parts[p + 1] : numPoints;
                    for (int k = parts[p]; k + 1 < end; k++)
                        AddSegmentDirect(pts[k].X, pts[k].Y, pts[k + 1].X, pts[k + 1].Y);
                }
            }
            fs.Seek(nextPos, SeekOrigin.Begin);
        }
    }

    public void AddSegmentDirect(double x1, double y1, double x2, double y2)
    {
        for (int cx = (int)Math.Floor(Math.Min(x1, x2) / CellSize); cx <= (int)Math.Floor(Math.Max(x1, x2) / CellSize); cx++)
            for (int cy = (int)Math.Floor(Math.Min(y1, y2) / CellSize); cy <= (int)Math.Floor(Math.Max(y1, y2) / CellSize); cy++)
            {
                if (!_grid.TryGetValue((cx, cy), out var list)) _grid[(cx, cy)] = list = new();
                list.Add((x1, y1, x2, y2));
            }
        SegmentCount++;
    }

    public (double X, double Y, double Dist) Snap(double px, double py, double maxDist = 2500.0)
    {
        int cx0 = (int)Math.Floor(px / CellSize), cy0 = (int)Math.Floor(py / CellSize);
        double bestD = maxDist, bx = px, by = py;
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                if (_grid.TryGetValue((cx0 + dx, cy0 + dy), out var segs))
                    foreach (var s in segs)
                    {
                        double vx = s.X2 - s.X1, vy = s.Y2 - s.Y1, l2 = vx * vx + vy * vy;
                        double t = l2 > 1e-9 ? Math.Clamp(((px - s.X1) * vx + (py - s.Y1) * vy) / l2, 0.0, 1.0) : 0.0;
                        double qx = s.X1 + t * vx, qy = s.Y1 + t * vy, d = double.Hypot(px - qx, py - qy);
                        if (d < bestD) { bestD = d; bx = qx; by = qy; }
                    }
        return (bx, by, bestD);
    }

    public static (double X, double Y) ProjectNad83ToIdtm83(double lonDeg, double latDeg)
    {
        const double a = 6378137.0, f = 1.0 / 298.257222101, e2 = 2 * f - f * f, ep2 = e2 / (1.0 - e2), k0 = 0.9996;
        double phi = latDeg * Math.PI / 180.0, lam = lonDeg * Math.PI / 180.0;
        double lon0 = -114.0 * Math.PI / 180.0, lat0 = 42.0 * Math.PI / 180.0;
        double sP = Math.Sin(phi), cP = Math.Cos(phi), tP = Math.Tan(phi);
        double N = a / Math.Sqrt(1.0 - e2 * sP * sP), T = tP * tP, C = ep2 * cP * cP, A = cP * (lam - lon0);
        double M0 = a * ((1 - e2 / 4 - 3 * e2 * e2 / 64) * lat0 - (3 * e2 / 8 + 3 * e2 * e2 / 32) * Math.Sin(2 * lat0) + (15 * e2 * e2 / 256) * Math.Sin(4 * lat0));
        double M = a * ((1 - e2 / 4 - 3 * e2 * e2 / 64) * phi - (3 * e2 / 8 + 3 * e2 * e2 / 32) * Math.Sin(2 * phi) + (15 * e2 * e2 / 256) * Math.Sin(4 * phi));
        double x = 2500000.0 + k0 * N * (A + (1 - T + C) * A * A * A / 6.0 + (5 - 18 * T + T * T + 72 * C - 58 * ep2) * Math.Pow(A, 5) / 120.0);
        double y = 1200000.0 + k0 * (M - M0 + N * tP * (A * A / 2.0 + (5 - T + 9 * C + 4 * C * C) * Math.Pow(A, 4) / 24.0));
        return (x, y);
    }
}

