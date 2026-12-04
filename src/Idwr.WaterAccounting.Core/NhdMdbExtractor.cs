using System.Data.OleDb;

namespace Idwr.WaterAccounting.Core;

public static class NhdMdbExtractor
{
    public static void PopulateSnapperFromIdahoMdbs(NhdStreamSnapper snapper, string cacheDir = @"basins\nhd_cache")
    {
        Directory.CreateDirectory(cacheDir);
        var mdbs = new (string Tag, string Path)[]
        {
            ("huc1601", @"C:\Old\water right accounting\Model Data\NHDFlowLine\NHDH1601.mdb"),
            ("huc1704", @"C:\Old\water right accounting\Model Data\NHDFlowLine\NHDH1704.mdb"),
            ("huc1705", @"C:\Old\water right accounting\Model Data\NHDFlowLine\NHDH1705.mdb")
        };

        foreach (var (tag, mdbPath) in mdbs)
        {
            string binCache = Path.Combine(cacheDir, $"{tag}_rivers_idtm83.bin");
            if (File.Exists(binCache))
            {
                LoadBinCache(snapper, binCache);
                continue;
            }
            if (!File.Exists(mdbPath)) continue;

            Console.Write($"[Extracting {tag} NHD rivers from .mdb...] ");
            var segs = ExtractSegmentsFromMdb(mdbPath);
            SaveBinCache(binCache, segs);
            foreach (var s in segs) snapper.AddSegmentDirect(s.X1, s.Y1, s.X2, s.Y2);
            Console.WriteLine($"{segs.Count:N0} segments cached.");
        }
    }

    private static List<(double X1, double Y1, double X2, double Y2)> ExtractSegmentsFromMdb(string mdbPath)
    {
        var result = new List<(double X1, double Y1, double X2, double Y2)>();
        string connStr = $"Provider=Microsoft.ACE.OLEDB.16.0;Data Source=\"{mdbPath}\";Mode=Read;";
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("MDB extraction requires Windows.");
        using var conn = new OleDbConnection(connStr);
        conn.Open();

        // Filter strictly to Stream/River (460) and Artificial Path (558) with a named stream (excludes canals FType=336)
        using var cmd = new OleDbCommand("SELECT Shape FROM NHDFlowline WHERE (FType = 460 OR FType = 558) AND (     GNIS_Name LIKE '%Snake River%' OR GNIS_Name LIKE '%Henrys Fork%' OR GNIS_Name LIKE '%Fall River%' OR     GNIS_Name LIKE '%Teton River%' OR GNIS_Name LIKE '%Willow Creek%' OR GNIS_Name LIKE '%Blackfoot River%' OR     GNIS_Name LIKE '%Portneuf River%' OR GNIS_Name LIKE '%Boise River%' OR GNIS_Name LIKE '%Payette River%' OR     GNIS_Name LIKE '%Big Lost River%' OR GNIS_Name LIKE '%Antelope Creek%' OR GNIS_Name LIKE '%Thousand Springs Creek%' OR GNIS_Name LIKE '%Warm Springs Creek%' OR GNIS_Name LIKE '%Mores Creek%' OR GNIS_Name LIKE '%Bear River%' OR GNIS_Name LIKE '%Cub River%' OR     GNIS_Name LIKE '%Thomas Fork%' OR GNIS_Name LIKE '%Smiths Fork%' OR GNIS_Name LIKE '%Montpelier Creek%' )", conn);
        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            if (rdr[0] is not byte[] blob || blob.Length < 44) continue;
            int shapeType = BitConverter.ToInt32(blob, 0);
            // ESRI Polyline = 3, PolylineZ = 13, PolylineM = 23, GeneralPolyline = 50
            if (shapeType is not (3 or 13 or 23 or 50)) continue;

            int numParts = BitConverter.ToInt32(blob, 36);
            int numPoints = BitConverter.ToInt32(blob, 40);
            if (numParts <= 0 || numPoints < 2 || 44 + numParts * 4 + numPoints * 16 > blob.Length) continue;

            int[] parts = new int[numParts];
            for (int p = 0; p < numParts; p++)
                parts[p] = BitConverter.ToInt32(blob, 44 + p * 4);

            int ptsOffset = 44 + numParts * 4;
            var pts = new (double X, double Y)[numPoints];
            for (int k = 0; k < numPoints; k++)
            {
                double px = BitConverter.ToDouble(blob, ptsOffset + k * 16);
                double py = BitConverter.ToDouble(blob, ptsOffset + k * 16 + 8);
                pts[k] = Math.Abs(px) <= 180.0 ? NhdStreamSnapper.ProjectNad83ToIdtm83(px, py) : (px, py);
            }

            for (int p = 0; p < numParts; p++)
            {
                int end = (p + 1 < numParts) ? parts[p + 1] : numPoints;
                for (int k = parts[p]; k + 1 < end; k++)
                    result.Add((pts[k].X, pts[k].Y, pts[k + 1].X, pts[k + 1].Y));
            }
        }
        return result;
    }

    private static void SaveBinCache(string path, List<(double X1, double Y1, double X2, double Y2)> segs)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(segs.Count);
        foreach (var s in segs) { bw.Write(s.X1); bw.Write(s.Y1); bw.Write(s.X2); bw.Write(s.Y2); }
    }

    private static void LoadBinCache(NhdStreamSnapper snapper, string path)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);
        int count = br.ReadInt32();
        for (int i = 0; i < count; i++)
            snapper.AddSegmentDirect(br.ReadDouble(), br.ReadDouble(), br.ReadDouble(), br.ReadDouble());
    }
}


