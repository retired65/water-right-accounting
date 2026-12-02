using System.Text.Json.Serialization;
using System.Globalization;
using System.Text;

namespace Idwr.WaterAccounting.Core;

public record DbfWaterRightRecord(
    string WaterRightNumber,
    string Basin,
    DateOnly? PriorityDate,
    double MaxRateCfs,
    double MaxVolumeAf,
    string WaterUse,
    string DecreeOrBasis,
    string DiversionOrOwner,
    string SourceName,
    Dictionary<string, string> RawFields
);

public static class IdwrDbfVerifier
{
    public static (List<string> Columns, List<DbfWaterRightRecord> Records) ReadDbf(string dbfPath, string? basinFilter = "63")
    {
        using var fs = new FileStream(dbfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs, Encoding.ASCII);

        byte version = br.ReadByte();
        br.ReadBytes(3); // YY MM DD
        int numRecords = br.ReadInt32();
        short headerLen = br.ReadInt16();
        short recordLen = br.ReadInt16();
        br.ReadBytes(20); // reserved

        var fields = new List<(string Name, char Type, int Length)>();
        while (fs.Position < headerLen - 1)
        {
            byte firstByte = br.ReadByte();
            if (firstByte == 0x0D) break;
            var nameBytes = new byte[11];
            nameBytes[0] = firstByte;
            br.Read(nameBytes, 1, 10);
            string fname = Encoding.ASCII.GetString(nameBytes).TrimEnd('\0', ' ');
            char ftype = (char)br.ReadByte();
            br.ReadBytes(4); // displacement
            byte flen = br.ReadByte();
            br.ReadBytes(15); // decimal + reserved
            fields.Add((fname, ftype, flen));
        }

        fs.Seek(headerLen, SeekOrigin.Begin);
        var records = new List<DbfWaterRightRecord>();
        var rowBuf = new byte[recordLen];

        for (int r = 0; r < numRecords; r++)
        {
            int read = fs.Read(rowBuf, 0, recordLen);
            if (read < recordLen) break;
            if (rowBuf[0] == 0x2A) continue; // deleted record

            var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int offset = 1;
            foreach (var f in fields)
            {
                if (offset + f.Length > recordLen) break;
                string val = Encoding.ASCII.GetString(rowBuf, offset, f.Length).Trim();
                raw[f.Name] = val;
                offset += f.Length;
            }

            string basin = GetFirstMatch(raw, "BasinNum", "BASIN", "BASIN_NO", "BASIN_ID");
            string wrNum = GetFirstMatch(raw, "WaterRight", "WR_NUM", "WRNUMBER", "RIGHT_NO", "WR_NO");
            if (string.IsNullOrEmpty(basin) && wrNum.Contains('-'))
                basin = wrNum.Split('-').First().Trim();

            string cleanBasin = basin.Split('.').First().Trim().TrimStart('0'); if (!string.IsNullOrEmpty(basinFilter) && !string.Equals(cleanBasin, basinFilter.TrimStart('0'), StringComparison.OrdinalIgnoreCase))
                continue;

            string pStr = GetFirstMatch(raw, "PriorityDa", "PRIORITY", "PRIOR_DATE", "PRIO_DATE", "PDATE");
            DateOnly? pDate = ParseDbfDate(pStr);

            string rateStr = GetFirstMatch(raw, "OverallMax", "MAX_RATE", "RATE_CFS", "DIV_RATE", "CFS", "MAXDIVRATE");
            double.TryParse(rateStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double cfs);

            string volStr = GetFirstMatch(raw, "OverallM_1", "MAX_VOL", "VOLUME_AF", "VOL_AF", "MAXDIVVOL");
            double.TryParse(volStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double volAf);

            string useStr = GetFirstMatch(raw, "WaterUse", "WATER_USE", "USE", "PURPOSE");

            string basis = GetFirstMatch(raw, "Decree", "DECREE_NAM", "BASIS", "RIGHT_TYPE", "STATUS", "DECREE_NO");
            string owner = GetFirstMatch(raw, "DiversionN", "DIV_NAME", "OWNER", "OWNER_NAME", "NAME");
            string source = GetFirstMatch(raw, "Source", "SOURCE_NAM", "STREAM", "WATER_SRC");

            records.Add(new DbfWaterRightRecord(wrNum, basin, pDate, cfs, volAf, useStr, basis, owner, source, raw));
        }

        return (fields.Select(f => f.Name).ToList(), records);
    }

    private static string GetFirstMatch(Dictionary<string, string> raw, params string[] candidates)
    {
        foreach (var c in candidates)
            if (raw.TryGetValue(c, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        foreach (var kv in raw)
            if (candidates.Any(c => kv.Key.Contains(c, StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(kv.Value))
                return kv.Value;
        return "";
    }

    private static DateOnly? ParseDbfDate(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (s.Length == 8 && int.TryParse(s.AsSpan(0, 4), out int y) && int.TryParse(s.AsSpan(4, 2), out int m) && int.TryParse(s.AsSpan(6, 2), out int d))
            return new DateOnly(Math.Clamp(y, 1850, 2100), Math.Clamp(m, 1, 12), Math.Clamp(d, 1, 28));
        if (DateOnly.TryParse(s, out var dt)) return dt;
        return null;
    }

    public static void CrossVerifyWithUnifiedRts(string dbfPath, string unifiedRightsJsonPath)
    {
        var (_, dbfRecs) = ReadDbf(dbfPath, "63");
        var boiseMainstem = dbfRecs
            .Where(r => r.MaxRateCfs > 0 && r.PriorityDate is DateOnly pd && pd.Year >= 1864 && pd.Year <= 1930 &&
                        (r.SourceName.Contains("BOISE RIVER", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(r.SourceName)))
            .GroupBy(r => new { r.WaterRightNumber, r.PriorityDate, r.MaxRateCfs, r.DecreeOrBasis, r.DiversionOrOwner })
            .Select(g => g.Key)
            .ToList();

        var rtsRights = System.Text.Json.JsonSerializer.Deserialize<List<WaterRight>>(
            File.ReadAllText(unifiedRightsJsonPath),
            new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }
        )!;

        var ssRights = rtsRights.Where(r => r.IsSlidingScale).ToList();
        Console.WriteLine($"Mainstem Boise River Decrees (1864-1930) in DBF: {boiseMainstem.Count}");
        Console.WriteLine($"Consolidated Sliding-Scale Rights in .RTS:      {ssRights.Count}\n");

        int matched = 0;
        foreach (var ss in ssRights.OrderByDescending(r => r.MaxRateCfs).Take(30))
        {
            var hits = boiseMainstem
                .Where(d => d.PriorityDate == ss.PriorityDate && Math.Abs(d.MaxRateCfs - ss.MaxRateCfs) <= Math.Max(0.25, ss.MaxRateCfs * 0.03))
                .ToList();
            if (hits.Count > 0) matched++;
            string matchTag = hits.Count > 0
                ? $"VERIFIED -> {string.Join(", ", hits.Select(h => $"{h.WaterRightNumber} ({h.MaxRateCfs:F2} cfs - {h.DiversionOrOwner})"))}"
                : "AGGREGATED / MULTI-WR IN .RTS";
            Console.WriteLine($"  {ss.OwnerName,-12} | {ss.PriorityDate} | RTS={ss.MaxRateCfs,8:F3} cfs | {matchTag}");
        }
        Console.WriteLine($"\nDirect 1-to-1 Rate Matches in Top 30 Major Decrees: {matched}/30");
    }

    public static List<WaterRight> EnrichAndSaveUnifiedRights(string dbfPath, string unifiedRightsJsonPath, string basinCode = "63")
    {
        var (_, dbfRecs) = ReadDbf(dbfPath, basinCode);
        var mainstemDecrees = dbfRecs
            .Where(r => r.MaxRateCfs > 0 && r.PriorityDate is DateOnly pd && pd.Year >= 1860 && pd.Year <= 1935 &&
                        (r.SourceName.Contains("BOISE RIVER", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(r.SourceName)))
            .GroupBy(r => new { r.WaterRightNumber, r.PriorityDate, r.MaxRateCfs, r.DecreeOrBasis, r.DiversionOrOwner })
            .Select(g => g.Key)
            .ToList();

        var opts = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
        };
        var rights = System.Text.Json.JsonSerializer.Deserialize<List<WaterRight>>(File.ReadAllText(unifiedRightsJsonPath), opts)!;

        int enrichedCount = 0, enrichedStorage = 0;
        var enrichedList = new List<WaterRight>();
        foreach (var wr in rights)
        {
            if (wr.IsStorageRight)
            {
                enrichedList.Add(wr);
                continue;
            }

            var hits = mainstemDecrees
                .Where(d => d.PriorityDate == wr.PriorityDate &&
                            Math.Abs(d.MaxRateCfs - wr.MaxRateCfs) <= Math.Max(0.25, wr.MaxRateCfs * 0.03))
                .ToList();

            if (hits.Count > 0)
            {
                enrichedCount++;
                string wrNums = string.Join("; ", hits.Select(h => h.WaterRightNumber).Distinct());
                string divNames = string.Join("; ", hits.Select(h => h.DiversionOrOwner).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                string basis = hits.First().DecreeOrBasis;
                enrichedList.Add(wr with
                {
                    OfficialWaterRightNumbers = wrNums,
                    OfficialDiversionName = divNames,
                    DecreeBasis = string.IsNullOrWhiteSpace(basis) ? (wr.PriorityDate.Year <= 1906 ? "Stewart Decree (1906)" : "Bryan Decree (1929)") : basis
                });
            }
            else
            {
                enrichedList.Add(wr with
                {
                    DecreeBasis = wr.IsSlidingScale ? (wr.PriorityDate.Year <= 1906 ? "Stewart Decree (1906) - Aggregated" : "Bryan Decree (1929) - Aggregated") : ""
                });
            }
        }

        File.WriteAllText(unifiedRightsJsonPath, System.Text.Json.JsonSerializer.Serialize(enrichedList, opts));
        Console.WriteLine($"Enriched {enrichedCount} / {rights.Count(r => !r.IsStorageRight)} non-storage rights with official WR numbers in {unifiedRightsJsonPath}");
        return enrichedList;
    }

    public static List<WaterRight> EnrichMultiBasinRights(string dbfPath, string unifiedRightsJsonPath, params string[] basinCodes)
    {
        var codeSet = basinCodes.Select(c => c.TrimStart('0')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (_, allRecs) = ReadDbf(dbfPath, null);
        var basinDecrees = allRecs
            .Where(r => r.MaxRateCfs > 0 && r.PriorityDate is DateOnly &&
                        codeSet.Contains(r.Basin.Split('.').First().Trim().TrimStart('0')))
            .GroupBy(r => new { r.WaterRightNumber, r.PriorityDate, r.MaxRateCfs, r.DecreeOrBasis, r.DiversionOrOwner })
            .Select(g => g.Key)
            .ToList();

        var opts = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
        };
        var rights = System.Text.Json.JsonSerializer.Deserialize<List<WaterRight>>(File.ReadAllText(unifiedRightsJsonPath), opts)!;

        int enrichedCount = 0, enrichedStorage = 0;
        var enrichedList = new List<WaterRight>();
        foreach (var wr in rights)
        {
            if (wr.IsStorageRight)
            {
                enrichedList.Add(wr);
                continue;
            }

            var hits = basinDecrees
                .Where(d => d.PriorityDate == wr.PriorityDate &&
                            Math.Abs(d.MaxRateCfs - wr.MaxRateCfs) <= Math.Max(0.25, wr.MaxRateCfs * 0.03))
                .ToList();

            if (hits.Count > 0)
            {
                enrichedCount++;
                string wrNums = string.Join("; ", hits.Take(4).Select(h => h.WaterRightNumber).Distinct());
                string divNames = string.Join("; ", hits.Take(4).Select(h => h.DiversionOrOwner).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                string basis = hits.First().DecreeOrBasis;
                enrichedList.Add(wr with
                {
                    OfficialWaterRightNumbers = wrNums,
                    OfficialDiversionName = divNames,
                    DecreeBasis = string.IsNullOrWhiteSpace(basis) ? "Decreed" : basis
                });
            }
            else
            {
                enrichedList.Add(wr);
            }
        }

        File.WriteAllText(unifiedRightsJsonPath, System.Text.Json.JsonSerializer.Serialize(enrichedList, opts));
        Console.WriteLine($"  [{Path.GetFileName(Path.GetDirectoryName(unifiedRightsJsonPath))}] Enriched {enrichedCount} / {rights.Count(r => !r.IsStorageRight)} non-storage rights from DBF basins ({string.Join(",", basinCodes)})");
        return enrichedList;
    }

    public static void AuditAllStewartAndBryanDecreesFromDbf(string dbfPath, string unifiedRightsJsonPath, string outCsvPath)
    {
        var (_, dbfRecs) = ReadDbf(dbfPath, "63");
        var officialDecrees = dbfRecs
            .Where(r => r.MaxRateCfs > 0 && r.PriorityDate is DateOnly pd && pd.Year >= 1864 && pd.Year <= 1929 &&
                        (r.SourceName.Contains("BOISE RIVER", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(r.SourceName)) &&
                        !r.WaterUse.Contains("STORAGE", StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => new { r.WaterRightNumber, PriorityDate = r.PriorityDate!.Value, r.MaxRateCfs, r.DiversionOrOwner, r.DecreeOrBasis })
            .Select(g => g.Key)
            .OrderBy(x => x.PriorityDate)
            .ThenBy(x => x.WaterRightNumber)
            .ToList();

        var opts = new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var rtsRights = System.Text.Json.JsonSerializer.Deserialize<List<WaterRight>>(File.ReadAllText(unifiedRightsJsonPath), opts)!
            .Where(r => !r.IsStorageRight)
            .ToList();

        var csv = new List<string> { "DecreeEra,WaterRightNumber,PriorityDate,OfficialDbfCfs,OfficialDiversion,MatchStatus,MatchedRtsStation,MatchedRtsCfs" };
        int exactMatches = 0, dateGroupMatches = 0, unmatched = 0;

        foreach (var d in officialDecrees)
        {
            string era = d.PriorityDate <= new DateOnly(1906, 1, 18) ? "Stewart Decree (1906)" : "Bryan Decree (1929)";
            var direct = rtsRights.FirstOrDefault(r =>
                r.PriorityDate == d.PriorityDate &&
                Math.Abs(r.MaxRateCfs - d.MaxRateCfs) <= Math.Max(0.15, d.MaxRateCfs * 0.025));

            if (direct is not null)
            {
                exactMatches++;
                csv.Add($"\"{era}\",{d.WaterRightNumber},{d.PriorityDate},{d.MaxRateCfs:F3},\"{d.DiversionOrOwner}\",EXACT_MATCH,{direct.OwnerName},{direct.MaxRateCfs:F3}");
                continue;
            }

            // Check if summed with other rights on the same priority date in .RTS
            double sameDateDbfSum = officialDecrees.Where(x => x.PriorityDate == d.PriorityDate).Sum(x => x.MaxRateCfs);
            double sameDateRtsSum = rtsRights.Where(r => r.PriorityDate == d.PriorityDate).Sum(r => r.MaxRateCfs);
            if (sameDateRtsSum > 0 && Math.Abs(sameDateDbfSum - sameDateRtsSum) <= Math.Max(1.0, sameDateDbfSum * 0.05))
            {
                dateGroupMatches++;
                csv.Add($"\"{era}\",{d.WaterRightNumber},{d.PriorityDate},{d.MaxRateCfs:F3},\"{d.DiversionOrOwner}\",AGGREGATED_DATE_MATCH,MULTIPLE,{sameDateRtsSum:F3}");
            }
            else
            {
                unmatched++;
                csv.Add($"\"{era}\",{d.WaterRightNumber},{d.PriorityDate},{d.MaxRateCfs:F3},\"{d.DiversionOrOwner}\",DBF_ONLY_OR_SPLIT,-,0.000");
            }
        }

        File.WriteAllLines(outCsvPath, csv);
        Console.WriteLine($"=== OFFICIAL WRPOD.DBF STEWART & BRYAN DECREE AUDIT ===");
        Console.WriteLine($"  Total Official Mainstem Decrees (1864-1929) in DBF: {officialDecrees.Count}");
        Console.WriteLine($"  Exact 1-to-1 Rate Matches in .RTS:                  {exactMatches}");
        Console.WriteLine($"  Aggregated Priority-Date Matches in .RTS:           {dateGroupMatches}");
        Console.WriteLine($"  Remaining / Split / Transferred POD Entries:        {unmatched}");
        Console.WriteLine($"  Full Audit Report Saved -> {outCsvPath}");
    }

    public static Dictionary<string, (double X, double Y)> ReadShpPointsByWaterRight(string dbfPath)
    {
        var map = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);
        string shpPath = Path.ChangeExtension(dbfPath, ".shp");
        if (!File.Exists(dbfPath) || !File.Exists(shpPath)) return map;

        using var dbfFs = File.OpenRead(dbfPath);
        using var dbfBr = new BinaryReader(dbfFs);
        dbfFs.Seek(4, SeekOrigin.Begin);
        int numRecords = dbfBr.ReadInt32();
        short headerBytes = dbfBr.ReadInt16();
        short recordBytes = dbfBr.ReadInt16();

        dbfFs.Seek(32, SeekOrigin.Begin);
        int wrOffset = 1, wrLen = 0, curOffset = 1;
        while (dbfFs.Position + 32 <= headerBytes)
        {
            byte[] fd = dbfBr.ReadBytes(32);
            if (fd[0] == 0x0D) break;
            string colName = System.Text.Encoding.ASCII.GetString(fd, 0, 11).TrimEnd('\0', ' ');
            byte fLen = fd[16];
            if (colName.Equals("WaterRight", StringComparison.OrdinalIgnoreCase) || colName.Equals("WRNUM", StringComparison.OrdinalIgnoreCase) ||
                colName.Equals("WATERRIGHT", StringComparison.OrdinalIgnoreCase) ||
                colName.Equals("WR_NUMBER", StringComparison.OrdinalIgnoreCase) ||
                colName.Equals("BASIN_SEQ", StringComparison.OrdinalIgnoreCase))
            {
                wrOffset = curOffset;
                wrLen = fLen;
            }
            curOffset += fLen;
        }
        if (wrLen == 0) return map;

        using var shpFs = File.OpenRead(shpPath);
        using var shpBr = new BinaryReader(shpFs);
        if (shpFs.Length < 100) return map;
        shpFs.Seek(100, SeekOrigin.Begin);

        for (int i = 0; i < numRecords && shpFs.Position + 8 <= shpFs.Length; i++)
        {
            dbfFs.Seek(headerBytes + (long)i * recordBytes, SeekOrigin.Begin);
            byte[] dbfRow = dbfBr.ReadBytes(recordBytes);
            string wrNum = System.Text.Encoding.ASCII.GetString(dbfRow, wrOffset, wrLen).Trim();

            byte[] recHdr = shpBr.ReadBytes(8);
            int contentWords = (recHdr[4] << 24) | (recHdr[5] << 16) | (recHdr[6] << 8) | recHdr[7];
            long contentBytes = contentWords * 2L;
            long nextPos = shpFs.Position + contentBytes;
            if (nextPos > shpFs.Length) break;

            if (contentBytes >= 20 && !string.IsNullOrWhiteSpace(wrNum) && !map.ContainsKey(wrNum))
            {
                int shapeType = shpBr.ReadInt32();
                if (shapeType == 1 || shapeType == 11 || shapeType == 21)
                {
                    double x = shpBr.ReadDouble();
                    double y = shpBr.ReadDouble();
                    if (Math.Abs(x) > 100 && Math.Abs(y) > 100)
                        map[wrNum] = (x, y);
                }
            }
            shpFs.Seek(nextPos, SeekOrigin.Begin);
        }
        return map;
    }

    private static Dictionary<string, List<(double X, double Y)>> ReadAllShpPointsByWaterRight(string dbfPath)
    {
        var map = new Dictionary<string, List<(double X, double Y)>>(StringComparer.OrdinalIgnoreCase);
        string shpPath = Path.ChangeExtension(dbfPath, ".shp");
        if (!File.Exists(dbfPath) || !File.Exists(shpPath)) return map;

        using var dbfFs = File.OpenRead(dbfPath);
        using var dbfBr = new BinaryReader(dbfFs);
        byte[] hdr = dbfBr.ReadBytes(32);
        if (hdr.Length < 32) return map;
        int numRecords = BitConverter.ToInt32(hdr, 4);
        short headerBytes = BitConverter.ToInt16(hdr, 8);
        short recordBytes = BitConverter.ToInt16(hdr, 10);

        int wrOffset = -1, wrLen = 0, offset = 1;
        while (dbfFs.Position < headerBytes - 1)
        {
            byte[] fld = dbfBr.ReadBytes(32);
            if (fld.Length < 32 || fld[0] == 0x0D) break;
            string name = System.Text.Encoding.ASCII.GetString(fld, 0, 11).TrimEnd('\0', ' ');
            int len = fld[16];
            if (name.Equals("WaterRight", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("WR_NUM", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RIGHT_ID", StringComparison.OrdinalIgnoreCase))
            {
                wrOffset = offset;
                wrLen = len;
            }
            offset += len;
        }
        if (wrOffset < 0) return map;

        using var shpFs = File.OpenRead(shpPath);
        using var shpBr = new BinaryReader(shpFs);
        if (shpFs.Length < 100) return map;
        shpFs.Seek(100, SeekOrigin.Begin);

        for (int i = 0; i < numRecords && shpFs.Position + 8 <= shpFs.Length; i++)
        {
            dbfFs.Seek(headerBytes + (long)i * recordBytes, SeekOrigin.Begin);
            byte[] dbfRow = dbfBr.ReadBytes(recordBytes);
            string wrNum = System.Text.Encoding.ASCII.GetString(dbfRow, wrOffset, wrLen).Trim();

            byte[] recHdr = shpBr.ReadBytes(8);
            int contentWords = (recHdr[4] << 24) | (recHdr[5] << 16) | (recHdr[6] << 8) | recHdr[7];
            long contentBytes = contentWords * 2L;
            long nextPos = shpFs.Position + contentBytes;
            if (nextPos > shpFs.Length) break;

            if (contentBytes >= 20 && !string.IsNullOrWhiteSpace(wrNum))
            {
                int shapeType = shpBr.ReadInt32();
                if (shapeType == 1 || shapeType == 11 || shapeType == 21)
                {
                    double x = shpBr.ReadDouble();
                    double y = shpBr.ReadDouble();
                    if (Math.Abs(x) > 100 && Math.Abs(y) > 100)
                    {
                        if (!map.TryGetValue(wrNum, out var list))
                        {
                            list = new List<(double X, double Y)>();
                            map[wrNum] = list;
                        }
                        list.Add((x, y));
                    }
                }
            }
            shpFs.Seek(nextPos, SeekOrigin.Begin);
        }
        return map;
    }

    public static int AttachUtmCoordinatesToNetwork(RiverNetwork net, string dbfPath, string unifiedRightsJsonPath)
    {
        var wrCoords = ReadAllShpPointsByWaterRight(dbfPath);         var hydro = NhdStreamSnapper.LoadDefaultIdahoLayers();

        // Seed canonical USGS Stream Gage & Reservoir coordinates (NAD83 Lat/Lon -> IDTM83, snapped to NHD)
        var usgsLonLat = new Dictionary<int, (double Lon, double Lat)>
        {
            // Boise River (WD 63)
            [13185000] = (-115.7267, 43.6639), // Boise River near Twin Springs
            [13186000] = (-115.3086, 43.4944), // SF Boise River at Featherville
            [13190500] = (-115.4489, 43.3442), // SF Boise River at Anderson Ranch Dam
            [13194100] = (-115.9839, 43.6536), // Mores Creek near Arrowrock Dam
            [13200000] = (-115.9219, 43.5956), // Boise River at Arrowrock Dam
            [13202000] = (-116.0558, 43.5278), // Boise River near Boise (Lucky Peak / Diversion Dam)
            [13203600] = (-116.1286, 43.5625), // Boise River at Barber
            [13205642] = (-116.2789, 43.6606), // Boise River at Glenwood Bridge
            [13206000] = (-116.3536, 43.6939), // Boise River at Eagle
            [13206400] = (-116.4931, 43.6889), // Boise River at Star
            [13210050] = (-116.6208, 43.6992), // Boise River near Middleton
            [13211445] = (-116.6908, 43.6786), // Boise River at Caldwell
            [13212550] = (-116.7992, 43.7239), // Boise River at Notus
            [13212890] = (-116.9358, 43.7769), // Boise River near Parma
            [13213000] = (-116.9689, 43.7825), // Boise River at Parma
            // Big Lost River (WD 34)
            [13127000] = (-114.1117, 43.9983), // Big Lost River at Howell Ranch
            [13130500] = (-113.6669, 43.9389), // Big Lost River below Mackay Reservoir
            [13132100] = (-113.5161, 43.8286), // Big Lost River at Leslie
            [13132350] = (-113.4389, 43.7656), // Big Lost River near Darlington
            [13132390] = (-113.3686, 43.7336), // Big Lost River near Moore
            [13132500] = (-113.3019, 43.6339), // Big Lost River near Arco
        };

        foreach (var node in net.Nodes)
        {
            int gid = node switch
            {
                HeadwaterInflowNode hw => hw.GageId,
                StreamGageNode sg => sg.GageId,
                ReservoirNode res when res.NodeId == "RES_T1" && net.GetNode("GAGE_13190500") is not null => 13190500,
                ReservoirNode res when res.NodeId == "RES_T2" && net.GetNode("GAGE_13200000") is not null => 13200000,
                ReservoirNode res when res.NodeId == "RES_T3" && net.GetNode("GAGE_13202000") is not null => 13202000,
                ReservoirNode res when res.NodeId == "RES_T1" && net.GetNode("GAGE_13130500") is not null => 13130500,
                _ => 0
            };
            if (gid > 0 && usgsLonLat.TryGetValue(gid, out var ll))
            {
                var pt = NhdStreamSnapper.ProjectNad83ToIdtm83(ll.Lon, ll.Lat);
                if (hydro.SegmentCount > 0)
                {
                    var sn = hydro.Snap(pt.X, pt.Y, 2000.0);
                    if (sn.Dist < 2000.0) pt = (sn.X, sn.Y);
                }
                node.X = pt.X;
                node.Y = pt.Y;
            }
        }
        if (wrCoords.Count == 0 || !File.Exists(unifiedRightsJsonPath)) return 0;

        var opts = new System.Text.Json.JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        var rights = System.Text.Json.JsonSerializer.Deserialize<List<WaterRight>>(File.ReadAllText(unifiedRightsJsonPath), opts) ?? new();

        var stnCandidates = new Dictionary<int, List<(double X, double Y)>>();
        foreach (var r in rights)
        {
            if (r.OwnerName.StartsWith("STN_") && int.TryParse(r.OwnerName.Substring(4), out int stn))
            {
                var wrTokens = (r.OfficialWaterRightNumbers ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var tok in wrTokens)
                {
                    if (wrCoords.TryGetValue(tok, out var pts))
                    {
                        if (!stnCandidates.TryGetValue(stn, out var list))
                        {
                            list = new List<(double X, double Y)>();
                            stnCandidates[stn] = list;
                        }
                        list.AddRange(pts);
                    }
                }
            }
        }

        // 1. Compute reach median (X, Y) from candidate points in each reach
        var reachMedians = new Dictionary<int, (double X, double Y)>();
        foreach (var grp in net.Nodes.OfType<DiversionNode>().GroupBy(d => d.ReachIndex))
        {
            var pts = grp.Where(d => stnCandidates.ContainsKey(d.StationId))
                         .Select(d => stnCandidates[d.StationId][0])
                         .ToList();
            if (pts.Count > 0)
            {
                var xs = pts.Select(p => p.X).OrderBy(v => v).ToList();
                var ys = pts.Select(p => p.Y).OrderBy(v => v).ToList();
                reachMedians[grp.Key] = (xs[xs.Count / 2], ys[ys.Count / 2]);
            }
        }

        // 2. Pick the candidate POD closest to the reach median and reject >45 km outlier jumps
        int matched = 0;
        foreach (var div in net.Nodes.OfType<DiversionNode>())
        {
            if (!stnCandidates.TryGetValue(div.StationId, out var pts) || pts.Count == 0) continue;

            (double X, double Y) best = pts[0];
            if (reachMedians.TryGetValue(div.ReachIndex, out var med))
            {
                best = pts.OrderBy(p => double.Hypot(p.X - med.X, p.Y - med.Y)).First();
                if (double.Hypot(best.X - med.X, best.Y - med.Y) > 45000.0) continue; // reject outlier POD
            }

            if (hydro.SegmentCount > 0) { var sn = hydro.Snap(best.X, best.Y, 2000.0); if (sn.Dist >= 2000.0) continue; best = (sn.X, sn.Y); }             div.X = best.X;
            div.Y = best.Y;
            matched++;
        }

        // 3. Interpolate unmatched nodes along topological order
        var ordered = net.GetTopologicalOrder();
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].X.HasValue) continue;
            var prev = ordered.Take(i).LastOrDefault(n => n.X.HasValue);
            var next = ordered.Skip(i + 1).FirstOrDefault(n => n.X.HasValue);
            if (prev is not null && next is not null)
            {
                ordered[i].X = (prev.X!.Value + next.X!.Value) / 2.0;
                ordered[i].Y = (prev.Y!.Value + next.Y!.Value) / 2.0;
            }
            else if (prev is not null) { ordered[i].X = prev.X; ordered[i].Y = prev.Y; }
            else if (next is not null) { ordered[i].X = next.X; ordered[i].Y = next.Y; }
        }
        return matched;
    }
}







