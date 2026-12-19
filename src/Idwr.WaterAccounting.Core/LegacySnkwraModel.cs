using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

/// <summary>Static inputs of the legacy WD01 Upper Snake water-right accounting program SNKWRAPC (VER 1.96PC): SNKWRA.IND (reach
/// network), SNKWRA.DPL (diversions), SNKWRA.EPL (exchange wells), SNKRRT.IND (reservoir storage rights) and SNKWRA.RTS (rights).
/// Arrays are 1-based like the Fortran; index 0 is unused.</summary>
public sealed class SnkwraInputs
{
    public int ND, NR, NLL, IFR, NCR, NP, NEP, NSR, NRC;
    public int[] IDS = [], IORD = [], IRS = [], IDA = [], ICF = [], KNRC = [], LAG = [], LGD = [], LGG = [];
    public string[] ReachNames = [];
    // diversions
    public int[] IDN = [], IRCH = [], JC = [];
    public string[] DivNames = [];
    // exchange wells
    public int[] IEN = [], IER = [];
    public string[] ExcNames = [];
    // reservoir storage rights
    public string[] ResRightNames = [];
    public int[] MR = [];
    public double[] RST = [];
    // water rights (file order = priority order)
    public int[] IDATE = [], ICNL = [], IV = [], JR = [], KBG = [], KEN = [], IVO = [];
    public double[] P = [], SVL = [];
    // special canals I1..I139 as 1-based diversion order numbers (ND+1 when the station is not on the .DPL, as the Fortran DO loop leaves it)
    public int[] I = [];
    public SnkwraVersion V = SnkwraVersion.V196;
}

/// <summary>What differs between SNKWRAPC versions: the special-canal list length, the combined (common-right) canal groups of
/// SECTION 27-2 (by I-number, in source order; RD(main) += DIV(others), RD(others) = 0), the VRD slots of the Reservation tribal /
/// non-tribal volumes and of the SWID transfer checks (SECTION 29-3; 0 = no check), and how many .NAL "M" lines carry VRD.</summary>
public sealed record SnkwraVersion(string Name, int IspecCount, (int Main, int[] Others)[] Combines, int VrdTribal, int VrdNonTribal,
    int VrdSwb2, int VrdSwt2, int VrdSwm2, int NalVrdLines, bool ReservationCases = true)
{
    private static readonly (int, int[])[] Head =
    {
        (1, [2]), (4, [3, 5, 7, 74]), (11, [12]), (14, [13]), (15, [16]), (17, [9]), (18, [19]), (23, [25, 24, 62, 118]), (28, [29, 60, 130]),
        (30, [63]), (31, [61, 110, 111, 112, 113, 83]), (36, [37]),
    };
    private static readonly (int, int[])[] Tail = { (109, [108]), (117, [116]), (119, [120]), (122, [123]), (124, [125]), (126, [127]), (128, [129]) };

    /// <summary>VER 1.91PC (10/29/10, SNKWRAPC10-29.FOR): the Nov 1 2009 - Apr 30 2010 run of the final WY2010 accounting.</summary>
    public static readonly SnkwraVersion V191 = new("1.91", 131,
        [.. Head, (40, [41, 50, 115, 58]), (42, [43, 44, 67, 73, 78, 79, 80, 82, 84]), (49, [81]), (47, [48]), (51, [52, 55, 56, 57, 96, 97]),
         (53, [54]), (64, [65, 66]), (87, [88, 89, 90]), (75, [77]), (93, [94, 95]), (100, [101, 102]), (121, [106, 107, 46]), .. Tail],
        9, 10, 11, 12, 13, 6);

    /// <summary>"VER 1.9PC" as stamped on the May 1 2010 and later pages of the final WY2010 accounting: D:\Data\SnakeRiver0\SNKWRAPC.FOR,
    /// the 01/14/2011 edit of VER 1.9 (ISPEC(132) = 13038365 Fresh Pac combined with Bramwell and Ellis; I67 W C Davis removed from
    /// Marysville). Being 1.9-based, its Reservation split always applies the first (no volume limit met) case.</summary>
    public static readonly SnkwraVersion V190G = new("1.9g", 132,
        [.. Head, (40, [41, 50, 115, 58]), (42, [43, 44, 73, 78, 79, 80, 82, 84]), (49, [81]), (47, [48, 132]), (51, [52, 55, 56, 57, 96, 97]),
         (53, [54]), (64, [65, 66]), (87, [88, 89, 90]), (75, [77]), (93, [94, 95]), (100, [101, 102]), (121, [106, 107, 46]), .. Tail],
        9, 10, 11, 12, 13, 6, ReservationCases: false);

    /// <summary>VER 1.96PC (2/21/12), used for the final WY2011 accounting.</summary>
    public static readonly SnkwraVersion V196 = new("1.96", 139,
        [.. Head, (40, [41, 135]), (42, [43, 44, 73, 78, 79, 80, 82, 84]), (49, [81]), (47, [132]), (133, [48]), (51, [52, 55, 56, 57, 96, 97]),
         (53, [54]), (64, [65, 66]), (87, [88, 89, 90]), (75, [77]), (93, [94, 95, 134]), (100, [101, 102]), (106, [107]), .. Tail, (136, [137, 138, 139])],
        1, 2, 3, 0, 4, 8);

    public static SnkwraVersion Parse(string? name) => name switch { "1.91" => V191, "1.9g" => V190G, null or "" or "1.96" => V196, _ => throw new ArgumentException($"unknown SNKWRAPC version {name}") };
}

/// <summary>Carried accounting state (what SNKWRA.ALD/ALR/ALM or the reset files SNKSYS.IND / SNKCAN.IND provide at the start of a run).</summary>
public sealed class SnkwraState
{
    public double[] STOR = [], SRM = [], TDIV = [];   // per diversion (1..ND)
    public double[] BRST = [];                        // per reservoir storage right (1..NSR)
    public double[] CEV = [];                         // per reservoir (1..NP)
    public double[] GT = new double[11];
    public double[] VRD = new double[41];
    public double[] TSE = new double[31];
    public double AVSWID;

    public static SnkwraState Zero(SnkwraInputs x) => new()
    {
        STOR = new double[x.ND + 2], SRM = new double[x.ND + 2], TDIV = new double[x.ND + 2], BRST = new double[x.NSR + 2], CEV = new double[x.NP + 2]
    };

    public SnkwraState Clone() => new()
    {
        STOR = (double[])STOR.Clone(), SRM = (double[])SRM.Clone(), TDIV = (double[])TDIV.Clone(), BRST = (double[])BRST.Clone(), CEV = (double[])CEV.Clone(),
        GT = (double[])GT.Clone(), VRD = (double[])VRD.Clone(), TSE = (double[])TSE.Clone(), AVSWID = AVSWID
    };
}

/// <summary>One regulated day of the port: the values SNKWRAPC writes to its allocation file (SNKWRA.NAL) and the daily report.</summary>
public sealed record SnkwraDay(DateOnly Date, double[] F, double[] AF, double[] RF, double[] PF, double[] SF, double[] TD, double[] TRD, double[] AG, int[] LastRightDate,
    double[] DIV, double[] RD, double[] STOR, double[] SRM, double[] TDIV, double[] DRA, double[] BRST, double[] VRD, double ReservoirContentAf = 0.0,
    double[]? EVAP = null, double AFETPH = 0.0);

/// <summary>Daily history values from SNKWRA.HST (or the per-run .HSF/.HSD/.HSE/.HSR extracts), keyed by station and date.</summary>
public sealed class SnkwraHistory
{
    public Dictionary<(int Stn, DateOnly Date), double> Flow = new(), Div = new(), Exch = new();
    public Dictionary<(int Stn, DateOnly Date), (double Content, double Evap, double Precip)> Res = new();
}

/// <summary>
/// Line-by-line port of SNKWRAPC.FOR (WD01 Upper Snake, VER 1.96PC, Feb 2012): reach gains with running averages and lags to Milner,
/// the special-canal adjustments (Dry Bed, Crosscut, Northside, Willow Creek / Eagle Rock, North Fork Teton, Reservation, SWID), the
/// priority allocation with proportioning of equal-priority rights over the branched reach network (IDS/IORD), reservoir right accrual,
/// and the diversion storage accounts. Section numbers in comments refer to the Fortran source.
/// </summary>
public static class LegacySnkwraModel
{
    public const double C = 1.9835;

    private static readonly int[] IspecStations =
    {
        13080000,13080500,13085800,13087000,13086520,13086530,13086510,13087500,13049561,13049560,13037505,13037975,13038204,
        13038205,13057135,13057250,13048560,13049725,13050530,13058510,13058530,13058515,13057025,13057021,13057014,13057015,13057018,
        13061525,13061522,13061705,13055040,13038025,13038386,13057171,13038180,13061520,13061685,13058015,13058519,13038225,13038340,
        13047475,13047615,13047616,13038050,13038065,13038360,13038362,13047575,13038372,13038110,13057144,13059525,13060055,13057115,
        13057117,13057121,13038382,13054772,13061521,13055042,13057012,13061677,13037855,13037860,13037880,13048556,13084590,13084598,
        13084610,13084720,13085390,13047474,13086512,13048060,13055193,13048255,13045805,13045829,13045860,13046086,13047570,13055039,
        13048551,13061625,13086000,13059505,13059510,13059515,13059520,13060500,13060501,13038115,13038151,13038183,13057140,13057143,
        13055205,13055295,13047681,13048265,13038350,13055263,13055295,13058015,13038075,13038081,13048080,13047900,13055032,13055033,
        13055036,13055037,13055039,13038363,13048280,13048275,13057013,13055315,13055325,13038050,13045810,13045811,13038392,13038415,
        13062504,13062505,13057145,13057146,13061523,13085350,13038365,13038210,13038147,13038384,13053951,13053971,13054031,13054042
    };

    /// <summary>Reach gage numbers JRN(1..49) in reach order (SECTION 2-2, PART 6); the .NAL "F" records are keyed by these.</summary>
    public static readonly int[] JRN =
    {
        0, 13011000,13032500,13037500,13038389,13057155,13062500,13077000,13081500,13088000,13050590,13039500,13042500,13046023,
        13046510,13046995,13049500,13050500,13055000,13055340,13056500,13057000,13063600,13057940,13058000,13058520,13050016,13050018,
        13058550,13037977,13046450,13060000,13038500,13022500,13027500,13023000,13057260,13038000,13069500,13075500,13075983,13057132,
        13050102,13050108,13065500,13064500,13055250,13055300,13085349,13085351
    };

    private static readonly int[] IRESN = { 0, 13010500, 13032450, 13039000, 13042000, 13046500, 13057950, 13076500, 13081000, 13087900 };
    private static readonly double[] ARINT = { 0, 0.0, 200.0, 0.0, 20.0, 0.0, 10.0, 200.0, 20.0, 0.0, 0.0 };
    private static readonly double[,] SA = BuildSurfaceAreas();
    private const int MD1 = 121, MD2 = 304;

    private static double[,] BuildSurfaceAreas()
    {
        var sa = new double[12, 11]; // SA(i,L), i = 1..11, L = 1..10
        void Set(int l, params double[] v) { for (int i = 0; i < v.Length; i++) sa[i + 1, l] = v[i]; }
        Set(2, 3.8, 6.1, 8.0, 9.6, 11.4, 13.6, 15.2, 18.2, 18.2, 18.2, 18.2);
        Set(4, 0.0, 1.2, 2.9, 4.4, 5.6, 6.5, 7.4, 8.1, 8.1, 8.1, 8.1);
        Set(6, 0.4, 0.6, 0.8, 0.9, 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.7);
        Set(7, 0.0, 20.0, 26.6, 32.6, 38.9, 44.2, 49.5, 53.3, 56.9, 59.7, 62.2);
        Set(8, 6.9, 7.7, 8.3, 8.7, 9.0, 9.5, 10.5, 10.5, 10.5, 10.5, 10.5);
        return sa;
    }

    // ---------------------------------------------------------------- input files

    private static int Int(string line, int start, int len)
    {
        if (start >= line.Length) return 0;
        var s = line.AsSpan(start, Math.Min(len, line.Length - start)).Trim();
        return s.Length == 0 ? 0 : int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    /// <summary>Fortran Fw.d input: a field without a decimal point carries d implied decimals.</summary>
    private static double Real(string line, int start, int len, int implied = 0)
    {
        if (start >= line.Length) return 0;
        string s = line.Substring(start, Math.Min(len, line.Length - start)).Trim();
        if (s.Length == 0) return 0;
        double v = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        return s.Contains('.') || implied == 0 ? v : v / Math.Pow(10, implied);
    }

    /// <summary>Reads n integers with FORMAT(16I5) starting at line <paramref name="pos"/> (blanks read as zero).</summary>
    private static int[] Read16I5(string[] lines, ref int pos, int n)
    {
        var a = new int[n + 1];
        for (int k = 0; k < n; k++)
        {
            string ln = lines[pos + k / 16];
            a[k + 1] = Int(ln, (k % 16) * 5, 5);
        }
        pos += (n + 15) / 16;
        return a;
    }

    /// <summary>Only the reach section of a WRA control file (SNKWRA.IND, or SNKAyy.WRAIND before 2007): NR, IDA, ICF and LAG by reach.</summary>
    public static (int NR, int[] IDA, int[] ICF, int[] LAG) LoadReachControl(string indPath)
    {
        var ind = File.ReadAllLines(indPath, Encoding.Latin1);
        int pos = 0;
        var hdr = Read16I5(ind, ref pos, 19);
        int nr = hdr[2], nrc = hdr[15];
        Read16I5(ind, ref pos, 4); Read16I5(ind, ref pos, nr); Read16I5(ind, ref pos, nr); Read16I5(ind, ref pos, nr);
        var ida = Read16I5(ind, ref pos, nr); var icf = Read16I5(ind, ref pos, nr); Read16I5(ind, ref pos, nrc); var lag = Read16I5(ind, ref pos, nr);
        return (nr, ida, icf, lag);
    }

    public static SnkwraInputs LoadInputs(string yearDir, SnkwraVersion? version = null, string rtsName = "SNKWRA.RTS")
    {
        string[] Lines(string name) => File.ReadAllLines(Path.Combine(yearDir, name), Encoding.Latin1);
        var x = new SnkwraInputs { V = version ?? SnkwraVersion.V196 };
        var ind = Lines("SNKWRA.IND");
        int pos = 0;
        var hdr = Read16I5(ind, ref pos, 19);
        (x.ND, x.NR, x.NLL, x.IFR, x.NCR, x.NP, x.NEP, x.NSR, x.NRC) = (hdr[1], hdr[2], hdr[3], hdr[4], hdr[5], hdr[7], hdr[9], hdr[11], hdr[15]);
        Read16I5(ind, ref pos, 4); // KOUT
        x.IDS = Read16I5(ind, ref pos, x.NR);
        x.IORD = Read16I5(ind, ref pos, x.NR);
        x.IRS = Read16I5(ind, ref pos, x.NR);
        x.IDA = Read16I5(ind, ref pos, x.NR);
        x.ICF = Read16I5(ind, ref pos, x.NR);
        x.KNRC = Read16I5(ind, ref pos, x.NRC);
        x.LAG = Read16I5(ind, ref pos, x.NR);
        x.LGD = Read16I5(ind, ref pos, x.NR);
        x.LGG = Read16I5(ind, ref pos, x.NP);
        x.ReachNames = new string[x.NR + 1];
        for (int l = 0; l < x.NR; l++) { string ln = ind[pos + l / 3].PadRight(72); x.ReachNames[l + 1] = ln.Substring((l % 3) * 24, 24).Trim(); }

        var dpl = Lines("SNKWRA.DPL");
        x.IDN = new int[x.ND + 2]; x.IRCH = new int[x.ND + 2]; x.JC = new int[x.ND + 2]; x.DivNames = new string[x.ND + 2];
        for (int l = 1; l <= x.ND; l++)
        {
            string ln = dpl[l - 1];
            x.IDN[l] = Int(ln, 0, 10); x.IRCH[l] = Int(ln, 10, 10); x.JC[l] = Int(ln, 20, 3);
            x.DivNames[l] = ln.Length > 25 ? ln.Substring(25, Math.Min(16, ln.Length - 25)).Trim() : "";
        }
        x.DivNames[x.ND + 1] = "";

        var epl = Lines("SNKWRA.EPL");
        x.IEN = new int[x.NEP + 1]; x.IER = new int[x.NEP + 1]; x.ExcNames = new string[x.NEP + 1];
        for (int l = 1; l <= x.NEP; l++)
        {
            string ln = epl[l - 1];
            x.IEN[l] = Int(ln, 0, 10); x.IER[l] = Int(ln, 10, 10);
            x.ExcNames[l] = ln.Length > 25 ? ln.Substring(25, Math.Min(16, ln.Length - 25)).Trim() : "";
        }

        var rrt = Lines("SNKRRT.IND");
        x.ResRightNames = new string[x.NSR + 1]; x.MR = new int[x.NSR + 1]; x.RST = new double[x.NSR + 1];
        for (int l = 1; l <= x.NSR; l++)
        {
            string ln = rrt[l - 1];
            x.ResRightNames[l] = ln[..Math.Min(18, ln.Length)].Trim(); x.MR[l] = Int(ln, 18, 4); x.RST[l] = Real(ln, 22, 10);
        }

        // SECTION 4-1 .. 6-1: rights, canal order numbers (binary search on IDN), volume-limit order numbers, JC from JR
        var rts = Lines(rtsName).Where(l => l.Trim().Length > 0).ToArray();
        int n = x.NLL;
        x.IDATE = new int[n + 1]; x.ICNL = new int[n + 1]; x.IV = new int[n + 1]; x.JR = new int[n + 1]; x.KBG = new int[n + 1]; x.KEN = new int[n + 1];
        x.IVO = new int[n + 1]; x.P = new double[n + 1]; x.SVL = new double[n + 1];
        var idnIndex = new Dictionary<int, int>();
        for (int l = 1; l <= x.ND; l++) idnIndex.TryAdd(x.IDN[l], l);
        int nsvl = 0;
        for (int l = 1; l <= n; l++)
        {
            string ln = rts[l - 1];
            int iy = Int(ln, 0, 6), im = Int(ln, 6, 2), id = Int(ln, 8, 2);
            x.P[l] = Real(ln, 15, 10, 3);
            int icn = Int(ln, 25, 10);
            x.IV[l] = Int(ln, 35, 5); x.JR[l] = Int(ln, 40, 5); x.SVL[l] = Real(ln, 45, 6);
            x.KBG[l] = Int(ln, 51, 5); x.KEN[l] = Int(ln, 56, 5);
            x.IDATE[l] = id + 100 * im + 10000 * iy;
            if (x.KBG[l] <= 0) x.KBG[l] = 1;
            if (x.KEN[l] <= 0) x.KEN[l] = 365;
            x.ICNL[l] = icn > 0 && idnIndex.TryGetValue(icn, out int ia) ? ia : 0;
            if (x.ICNL[l] <= 0) continue;
            if (x.SVL[l] > 0.0) x.IVO[l] = ++nsvl;
            x.JC[x.ICNL[l]] = x.JR[l];
        }

        // SECTION 8-1 / 9-1: special canal order numbers
        // later versions append to ISPEC; an I-number beyond this version's list is "not on the .DPL" (ND+1, an always-zero diversion)
        x.I = new int[IspecStations.Length + 1];
        for (int k = 0; k < IspecStations.Length; k++) x.I[k + 1] = k < x.V.IspecCount && idnIndex.TryGetValue(IspecStations[k], out int j) ? j : x.ND + 1;
        return x;
    }

    /// <summary>Reads SNKWRA.HST: I8 station, A1 type (F flow, D/P diversion, E exchange well, R reservoir), I7 yyyyddd, then 7-column
    /// values (R: content, elevation, pan evaporation, precipitation).</summary>
    public static SnkwraHistory LoadHst(string path)
    {
        var h = new SnkwraHistory();
        foreach (var raw in File.ReadLines(path, Encoding.Latin1))
        {
            if (raw.Length < 17 || !int.TryParse(raw.AsSpan(0, 8), out int stn) || !int.TryParse(raw.AsSpan(9, 7), out int ydd)) continue;
            var date = new DateOnly(ydd / 1000, 1, 1).AddDays(ydd % 1000 - 1);
            double V(int s) { try { return Real(raw, s, 7); } catch (FormatException) { return 0; } }
            switch (raw[8])
            {
                case 'F': h.Flow[(stn, date)] = V(16); break;
                case 'D': case 'P': h.Div[(stn, date)] = V(16); break;
                case 'E': h.Exch[(stn, date)] = V(16); break;
                case 'R': h.Res[(stn, date)] = (V(16), V(30), V(37)); break;
            }
        }
        return h;
    }

    /// <summary>Overlays the per-run extracts SNKWRA.HSF/.HSD/.HSE/.HSR (the exact inputs of the year's last legacy run, which can be newer
    /// than SNKWRA.HST: WY2010's Mar 3 2011 HSD has revised late-September diversions) onto <paramref name="h"/>: for each file, every
    /// record of that kind on the dates it covers is replaced. .HSR columns: content, pan evaporation, precipitation.</summary>
    public static List<string> OverlayRunHistory(string yearDir, SnkwraHistory h)
    {
        var notes = new List<string>();
        foreach (var (ext, kind) in new[] { ("HSF", 'F'), ("HSD", 'D'), ("HSE", 'E'), ("HSR", 'R') })
        {
            string p = Path.Combine(yearDir, "SNKWRA." + ext);
            if (!File.Exists(p)) continue;
            var recs = new List<(int Stn, DateOnly Date, string Line)>();
            foreach (var raw in File.ReadLines(p, Encoding.Latin1))
                if (raw.Length >= 17 && int.TryParse(raw.AsSpan(0, 8), out int stn) && int.TryParse(raw.AsSpan(9, 7), out int ydd))
                    recs.Add((stn, new DateOnly(ydd / 1000, 1, 1).AddDays(ydd % 1000 - 1), raw));
            if (recs.Count == 0) continue;
            var covered = recs.Select(r => r.Date).ToHashSet();
            double V(string s, int at) { try { return Real(s, at, 7); } catch (FormatException) { return 0; } }
            int changed = 0;
            void Replace<TV>(Dictionary<(int, DateOnly), TV> d, Func<string, TV> val)
            {
                var old = d.Where(kv => covered.Contains(kv.Key.Item2)).ToDictionary(kv => kv.Key, kv => kv.Value);
                foreach (var k in old.Keys) d.Remove(k);
                foreach (var r in recs) d[(r.Stn, r.Date)] = val(r.Line);
                changed = recs.Count(r => !old.TryGetValue((r.Stn, r.Date), out var o) || !EqualityComparer<TV>.Default.Equals(o, d[(r.Stn, r.Date)]));
            }
            switch (kind)
            {
                case 'F': Replace(h.Flow, l => V(l, 16)); break;
                case 'D': Replace(h.Div, l => V(l, 16)); break;
                case 'E': Replace(h.Exch, l => V(l, 16)); break;
                case 'R': Replace(h.Res, l => (V(l, 16), V(l, 23), V(l, 30))); break;
            }
            notes.Add($"SNKWRA.{ext}: {covered.Min():yyyy-MM-dd}..{covered.Max():yyyy-MM-dd}, {changed} of {recs.Count} values differ from SNKWRA.HST");
        }
        return notes;
    }

    /// <summary>SNKSYS.IND reset file: reservoir evaporation totals (CEV), reservoir storage right fills (BRST) and system totals GT(1..9).</summary>
    public static void ApplySysReset(string path, SnkwraInputs x, SnkwraState s)
    {
        var vals = File.ReadAllLines(path, Encoding.Latin1).Where(l => l.Contains('|') && !l.TrimStart().StartsWith("--"))
            .Select(l => double.TryParse(l[(l.IndexOf('|') + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0.0).ToList();
        int k = 0;
        for (int l = 1; l <= x.NP; l++) s.CEV[l] = vals[k++];
        for (int l = 1; l <= x.NSR; l++) s.BRST[l] = vals[k++];
        for (int l = 1; l <= 9; l++) s.GT[l] = vals[k++];
    }

    /// <summary>SNKCAN.IND reset file (FORMAT(I8,2F10.0)): season storage use (STOR) and remaining allocation (SRM) per diversion in .DPL order.</summary>
    public static void ApplyCanReset(string path, SnkwraInputs x, SnkwraState s)
    {
        var lines = File.ReadAllLines(path, Encoding.Latin1);
        for (int l = 1; l <= x.ND && l <= lines.Length; l++)
        {
            if (Int(lines[l - 1], 0, 8) != x.IDN[l]) throw new InvalidDataException($"SNKCAN line {l}: station {lines[l - 1][..8]} does not match .DPL {x.IDN[l]}");
            s.STOR[l] = Real(lines[l - 1], 8, 10); s.SRM[l] = Real(lines[l - 1], 18, 10); s.TDIV[l] = 0.0;
        }
    }

    // ---------------------------------------------------------------- daily accounting

    private static bool IsLeap(int y) => y % 4 == 0; // SECTION 16-1, PART 2: FEB = JYE/4 fractional part

    /// <summary>Runs SNKWRAPC for regulated days <paramref name="firstDay"/>..<paramref name="lastDay"/>: the history window starts 16 days
    /// earlier (gain averaging needs them, SECTION 16-1). <paramref name="state"/> is updated in place.</summary>
    public static List<SnkwraDay> Run(SnkwraInputs x, SnkwraHistory h, DateOnly firstDay, DateOnly lastDay, SnkwraState state)
    {
        int ND = x.ND, NR = x.NR, NLL = x.NLL, NP = x.NP, NEP = x.NEP, NSR = x.NSR;
        var start = firstDay.AddDays(-16);
        int NED = lastDay.DayNumber - start.DayNumber + 1;
        var JDY = new int[NED + 2]; var JYE = new int[NED + 2]; var dates = new DateOnly[NED + 2];
        for (int l = 1; l <= NED; l++) { dates[l] = start.AddDays(l - 1); JDY[l] = dates[l].DayOfYear; JYE[l] = dates[l].Year; }
        int[] I = x.I;
        int I_(int k) => I[k];

        // SECTION 10-1: flows A(J,L) for the NRC reaches with history; missing or >= 9,000,000 -> previous day's value
        var A = new double[NR + 1, NED + 2];
        for (int k = 1; k <= x.NRC; k++)
        {
            int j = x.KNRC[k];
            for (int l = 1; l <= NED; l++)
                A[j, l] = h.Flow.TryGetValue((JRN[j], dates[l]), out double v) && (v < 9_000_000 || l == 1) ? v : (l > 1 ? A[j, l - 1] : 0.0);
        }

        // SECTION 12-1 .. 12-3: diversions DVV(I,L); during May 1 - Oct 31 every measured diversion must be present (else previous day)
        var DVV = new double[ND + 2, NED + 2];
        for (int l = 1; l <= NED; l++)
        {
            int md1 = MD1, md2 = MD2;
            if (IsLeap(JYE[l]) && JDY[l] > 59) { md1++; md2++; }
            bool window = JDY[l] >= md1 && JDY[l] <= md2;
            for (int i = 1; i <= ND; i++)
            {
                bool required = window && !(x.JC[i] > 0 || x.JC[i] == -1 || i == I_(9) || i == I_(92));
                if (h.Div.TryGetValue((x.IDN[i], dates[l]), out double v))
                {
                    if (window && !required) continue;  // the in-season read loop skips these diversions' records
                    DVV[i, l] = v < 9_000_000 || l == 1 ? v : DVV[i, l - 1];
                }
                else if (required && l > 1) DVV[i, l] = DVV[i, l - 1];
            }
            DVV[I_(20), l] -= DVV[I_(22), l];
            if (DVV[I_(20), l] < 0.0) { DVV[I_(22), l] += DVV[I_(20), l]; DVV[I_(20), l] = 0.0; }
        }

        // SECTION 12-4 / 12-5: exchange wells
        var EXC = new double[NEP + 1, NED + 2];
        for (int l = 1; l <= NED; l++)
        {
            int md1 = MD1, md2 = MD2;
            if (IsLeap(JYE[l]) && JDY[l] > 59) { md1++; md2++; }
            bool window = JDY[l] >= md1 && JDY[l] <= md2;
            for (int i = 1; i <= NEP; i++)
                EXC[i, l] = h.Exch.TryGetValue((x.IEN[i], dates[l]), out double v) ? v : (window && l > 1 ? EXC[i, l - 1] : 0.0);
        }

        // SECTION 13-1: reservoir content RSS, pan evaporation EVP, precipitation PPT
        var RSS = new double[NP + 1, NED + 2]; var EVP = new double[NP + 1, NED + 2]; var PPT = new double[NP + 1, NED + 2];
        for (int l = 1; l <= NED; l++)
            for (int i = 1; i <= NP; i++)
            {
                if (!h.Res.TryGetValue((IRESN[i], dates[l]), out var r)) { if (l > 1) { RSS[i, l] = RSS[i, l - 1]; EVP[i, l] = EVP[i, l - 1]; } continue; }
                RSS[i, l] = r.Content < 9_000_000 || l == 1 ? r.Content : RSS[i, l - 1];
                EVP[i, l] = r.Evap < 90000 || l == 1 || i != 7 ? r.Evap : EVP[i, l - 1];
                PPT[i, l] = r.Precip < 90000 || l == 1 || i != 7 ? r.Precip : 0.0;
            }

        // state
        double[] STOR = state.STOR, SRM = state.SRM, TDIV = state.TDIV, BRST = state.BRST, CEV = state.CEV, GT = state.GT, VRD = state.VRD, TSE = state.TSE;
        double CAFGD = GT[9] / C;

        var G = new double[NR + 1, 17]; var GAV = new double[NR + 1, 6];
        var DIV = new double[ND + 2]; var RD = new double[ND + 2]; var DM = new double[ND + 2]; var AD = new double[ND + 2];
        var ECH = new double[NEP + 1];
        var EV = new double[NP + 1]; var PP = new double[NP + 1]; var RES1 = new double[NP + 1]; var RES2 = new double[NP + 1];
        var EVAP = new double[NP + 1]; var DS = new double[NP + 1]; var DRA = new double[NP + 1];
        var RIN = new double[NR + 1]; var TRD = new double[NR + 1]; var TRE = new double[NR + 1]; var F = new double[NR + 1];
        var AF = new double[NR + 1]; var AG = new double[NR + 1]; var RF = new double[NR + 1]; var TD = new double[NR + 1]; var PF = new double[NR + 1];
        var IRT = new int[NR + 1]; var PCT = new double[NR + 1]; var TRM = new double[NR + 1]; var CTR = new double[NR + 1]; var TR = new double[NR + 1];
        var SF = new double[NR + 1];
        var T = new double[NLL + 1]; var JDATE = new int[NLL + 1]; var JCNL = new int[NLL + 1]; var JJ = new int[NLL + 1];
        var results = new List<SnkwraDay>();

        for (int KD = 3; KD <= NED; KD++)
        {
            // SECTION 16-1, PART 3: diversions lagged to Milner time
            for (int l = 1; l <= ND; l++)
            {
                int ir = x.IRCH[l];
                if (ir <= 0) continue;
                int kdpil = KD + x.LGD[ir];
                DIV[l] = kdpil > 0 ? DVV[l, kdpil] : 0.0;
            }
            // SECTION 16-2, PART 1A/1B: Dry Bed canals (I32..I33) and North Fork Teton below the gage (I103..I104)
            double SDB = 0.0; for (int l = I_(32); l <= I_(33); l++) SDB += DIV[l];
            double TNFD = 0.0; for (int l = I_(103); l <= I_(104); l++) TNFD += DIV[l];
            // SECTION 16-2, PART 2: Northside, Crosscut
            DIV[I_(5)] /= 0.985; DIV[I_(6)] /= 0.985;
            double XCUT = 0.0;
            {
                int l = KD + x.LAG[26];
                if (l > 0)
                {
                    DIV[I_(9)] = DIV[I_(10)] - A[26, l];
                    double frcf = A[43, l] - A[42, l];
                    if (frcf > 0.0) DIV[I_(9)] += frcf;
                    if (DIV[I_(9)] < 0.0) DIV[I_(9)] = 0.0;
                    XCUT = DIV[I_(10)];
                    DIV[I_(10)] -= DIV[I_(9)];
                }
            }
            // SECTION 16-3: exchange wells
            for (int l = 1; l <= NEP; l++)
            {
                int ir = x.IER[l];
                if (ir <= 0) continue;
                int kdpil = KD + x.LGD[ir];
                ECH[l] = kdpil > 0 ? EXC[l, kdpil] : 0.0;
            }
            // SECTION 17-1: reservoirs
            for (int l = 1; l <= NP; l++)
            {
                int kdpil = KD + x.LGG[l];
                if (kdpil <= 0) { EV[l] = PP[l] = RES1[l] = RES2[l] = 0.0; continue; }
                int ld = JDY[KD];
                if (IsLeap(JYE[KD]) && ld > 59) ld--;
                if (ld >= 91 && ld <= 304)
                {
                    EV[l] = EVP[l, kdpil];
                    if (l is 2 or 4 or 6) EV[l] = 0.0;
                    if (EVP[7, kdpil] > 0.50 || EVP[7, kdpil] < 0.0) EVP[7, kdpil] = 0.25;
                    if (EVP[7, kdpil] > 0.04)
                    {
                        if (l == 2) EV[l] = 1.18 * EVP[7, kdpil] * 0.91 - 0.03;
                        if (l == 4) EV[l] = 1.18 * EVP[7, kdpil] * 0.67 - 0.03;
                        if (l == 6) EV[l] = 1.18 * EVP[7, kdpil] * 0.95 - 0.02;
                    }
                    if (l is 7 or 8) EV[l] = 1.18 * EVP[7, kdpil];
                    PP[l] = PPT[l, kdpil];
                }
                else { EV[l] = 0.0; PP[l] = 0.0; }
                RES2[l] = RSS[l, kdpil];
                RES1[l] = kdpil - 1 > 0 ? RSS[l, kdpil - 1] : RES2[l];
            }
            // SECTION 18-1
            Array.Clear(RIN); Array.Clear(TRD); Array.Clear(TRE); Array.Clear(F);
            for (int l = 1; l <= ND; l++) if (x.IRCH[l] > 0) TRD[x.IRCH[l]] += DIV[l];
            for (int l = 1; l <= NEP; l++) if (x.IER[l] > 0) TRE[x.IER[l]] += ECH[l];
            // SECTION 18-2: reservoir evaporation and American Falls phreatophyte ET
            double AFETPH = 0.0;
            for (int l = 1; l <= NP; l++)
            {
                EVAP[l] = 0.0;
                double evnet = 0.7 * EV[l] - PP[l];
                if (evnet < 0.0) evnet = 0.0;
                if (ARINT[l] <= 0.0 || evnet == 0.0) continue;
                double ri = RES1[l] / (ARINT[l] * 1000.0);
                if (ri < 0.0) ri = 0.0;
                int iw = (int)ri;
                double r = ri - iw;
                if (iw > 9) iw = 9;
                double area = SA[iw + 1, l] + r * (SA[iw + 2, l] - SA[iw + 1, l]);
                if (l == 7)
                {
                    double areaTot = area;
                    if (area > 8.0) area = 8.0;
                    AFETPH = (areaTot - area) * (evnet / 0.012) / C;
                }
                EVAP[l] = area * evnet / 0.012 / C;
            }
            // SECTION 19-1, PART 1: shift gain history
            for (int l = 1; l <= NR; l++)
            {
                int ka = Math.Max(x.IDA[l], 5);
                for (int nn = 1; nn <= ka - 1; nn++) { int j = ka - nn; G[l, j + 1] = G[l, j]; }
            }
            // SECTION 19-1, PART 2 .. 22-1, PART 2: lagged reach flows, unmeasured outflows, reach inflows
            for (int j = 1; j <= NR; j++)
            {
                int l = x.IORD[j];
                if (l <= 0) continue;
                int kdpil = KD + x.LAG[l];
                if (kdpil <= 0) { AF[l] = 0.0; continue; }
                AF[l] = A[l, kdpil];
                if (x.ICF[l] == 1)
                {
                    AF[l] = RIN[l] - TRD[l] + TRE[l];
                    if (l == 4) AF[l] -= AF[37] - SDB;
                    if (AF[l] < 0.0) AF[l] = 0.0;
                }
                int io = x.IDS[l];
                if (io > 0 && l != 47) RIN[io] += AF[l];
            }
            // SECTION 22-1, PART 3: North Fork Teton (reach 47)
            double SFTN = AF[19];
            AF[19] += AF[46];
            RIN[47] += AF[46];
            AF[47] = AF[46] - TNFD;
            if (AF[47] <= 0.0) AF[47] = 0.0;
            AF[47] += SFTN;
            RIN[20] += AF[47];
            // SECTION 23-1, PART 1: reach gains
            for (int l = 1; l <= NR; l++)
            {
                int ir = x.IORD[l];
                if (ir <= 0) continue;
                double dstor = 0.0, evpr = 0.0;
                if (x.IRS[ir] != 0) { int isr = x.IRS[ir]; dstor = (RES2[isr] - RES1[isr]) / C; DS[isr] = dstor; evpr = EVAP[isr]; }
                G[ir, 1] = AF[ir] + dstor + evpr - RIN[ir] + TRD[ir] - TRE[ir];
            }
            // SECTION 23-1, PART 2/3: Dry Bed flow and Great Western spill
            double DBC = AF[37] - SDB;
            G[4, 1] += DBC; G[5, 1] -= DBC;
            G[5, 1] += AF[41]; G[31, 1] -= AF[41];
            // SECTION 24-1, PART 1: Crosscut water is not natural to the Teton
            double CCWS = AF[27], CCWT = AF[27];
            if (CCWS > DIV[I_(10)]) CCWS = DIV[I_(10)];
            G[18, 1] -= CCWS;
            // SECTION 24-1, PART 2: Willow Creek / Eagle Rock
            double WCSL = 0.0;
            if (G[25, 1] < 0.0)
            {
                double wcnf = AF[23], wcsf = AF[24] - AF[23];
                if (AF[24] < AF[23]) { wcnf = AF[24]; wcsf = 0.0; }
                double twcf = AF[29] + wcnf + wcsf;
                double erl = twcf != 0 ? AF[29] / twcf * G[25, 1] : 0.0;
                double wcnl = twcf != 0 ? wcnf / twcf * G[25, 1] : 0.0;
                WCSL = twcf != 0 ? wcsf / twcf * G[25, 1] : 0.0;
                G[25, 1] = wcnl;
                G[29, 1] += erl;
            }
            double ERC = G[29, 1];
            double TWCD = TRD[25] - DIV[I_(22)];
            if (TWCD < ERC) ERC = TWCD;
            G[29, 1] -= ERC;
            double RWCEX = TWCD - ERC;
            double RIRL = G[24, 1];
            G[24, 1] = 0.0;
            // SECTION 25-1, PART 1: running-average gains
            for (int l = 1; l <= NR; l++)
            {
                for (int nn = 1; nn <= 3; nn++) { int j = 4 - nn; GAV[l, j + 1] = GAV[l, j]; }
                GAV[l, 1] = 0.0;
                int kt = Math.Clamp(x.IDA[l], 1, 15);
                for (int nn = 1; nn <= kt; nn++) GAV[l, 1] += G[l, nn] / kt;
            }
            if (KD < 17) continue;

            // SECTION 25-2: American Falls reach gain from Spring Creek (modified Kjelstrom), corrected toward the inflow-outflow gain
            double AMFG = 5.2 * AF[40] + 970.0;
            AMFG -= AFETPH;
            CAFGD += GAV[7, 1] - AMFG;
            double AMFGC = Math.Abs(CAFGD * 0.0001);
            AMFG += AMFGC * CAFGD;
            CAFGD -= AMFGC * CAFGD;
            // SECTION 26-1
            for (int l = 1; l <= NR; l++) AG[l] = l == 7 ? AMFG : GAV[l, 1];
            // SECTION 27-1, PART 1: natural flow accumulated downstream
            for (int l = 1; l <= NR; l++)
            {
                int ic = x.IORD[l];
                if (ic <= 0 || x.ICF[ic] == 2) continue;
                F[ic] += AG[ic];
                int io = x.IDS[ic];
                if (io > 0) F[io] += F[ic];
            }
            // SECTION 27-1, PART 2 / 27-2: remaining diversions and combined (common-right) canals
            for (int l = 1; l <= ND + 1; l++) { DM[l] = 0.0; RD[l] = DIV[l]; }
            void Combine(int main, params int[] others) { foreach (int o in others) { RD[I_(main)] += DIV[I_(o)]; } foreach (int o in others) RD[I_(o)] = 0.0; }
            foreach (var (main, others) in x.V.Combines) Combine(main, others);

            // SECTION 28-1
            for (int l = 1; l <= NR; l++) { TD[l] = 0.0; PF[l] = 0.0; IRT[l] = NLL; RF[l] = F[l]; }
            Array.Clear(DRA);

            // SECTION 29-1 / 29-2: rights in effect today (period of use, power rights, variable rights)
            int ISWB1 = 0, ISWT1 = 0, ISWM1 = 0, ISWB2 = 0, ISWT2 = 0, ISWM2 = 0;
            for (int l = 1; l <= NLL; l++)
            {
                int j = x.ICNL[l];
                if (j == 0) continue;
                int ir = x.IRCH[j];
                int kdpil = KD + x.LGD[ir];
                int ld = JDY[Math.Max(1, kdpil)];
                if (IsLeap(JYE[Math.Max(1, kdpil)]) && ld > 59) ld--;
                T[l] = x.P[l];
                if (x.JR[l] == -1 && ir != 8) T[l] = 0.0;
                if (x.KBG[l] > x.KEN[l]) { if (ld < x.KBG[l] && ld > x.KEN[l]) T[l] = 0.0; }
                else if (ld < x.KBG[l] || ld > x.KEN[l]) T[l] = 0.0;
                int ivv = x.IV[l];
                if (ivv <= 0) continue;
                if (ivv >= 13 && ivv <= 18)
                {
                    switch (ivv) { case 13: ISWB1 = l; break; case 14: ISWT1 = l; break; case 15: ISWM1 = l; break; case 16: ISWB2 = l; break; case 17: ISWT2 = l; break; case 18: ISWM2 = l; break; }
                    continue;
                }
                if (ivv == 10 || ivv == 11)
                {
                    if (ivv == 10 && ld < 121) T[l] = 0.0;
                    if (ivv == 10 && ld >= 258) T[l] = 0.0;
                    if (ivv == 11 && ld >= 121) T[l] = 850.0;
                    if (ivv == 11 && ld >= 258) T[l] = 0.0;
                    continue;
                }
                if (ld < 182) continue;
                if (ivv == 1) { if (ld >= 183 && ld <= 197) T[l] -= 100.0; if (ld >= 213) T[l] -= 100.0; continue; }
                if (ivv == 3) { if (ld >= 183 && ld <= 197) T[l] -= 100.0; if (ld >= 213) T[l] -= 100.0; continue; }
                if (ivv == 6) { if (ld >= 182 && ld <= 196) T[l] = 360.0; if (ld >= 213) T[l] = 360.0; continue; }
                if (ivv == 2) T[l] *= 0.7826;
                if (ivv == 4) T[l] = 240.0;
                if (ivv == 5) T[l] = 7.68;
                if (ivv == 7) T[l] = 120.0;
                if (ivv == 8) T[l] = 160.0;
                if (ivv is 9 or 12) T[l] = 0.0;
            }
            // SECTION 29-3: SWID right transfer from Aberdeen-Springfield (I85) to Minidoka (I1), Twin Falls South (I8), Milner Low Lift (I86)
            RD[I_(85)] = 0.0;
            double TBID = T[ISWB1], TTFSS = T[ISWT1], TMLL = T[ISWM1];
            if (x.SVL[ISWB2] > VRD[x.V.VrdSwb2]) TBID += T[ISWB2];
            if (x.V.VrdSwt2 > 0 && x.SVL[ISWT2] > VRD[x.V.VrdSwt2]) TTFSS += T[ISWT2];
            if (x.SVL[ISWM2] > VRD[x.V.VrdSwm2]) TMLL += T[ISWM2];
            if (DIV[I_(1)] >= TBID) { RD[I_(1)] -= TBID; RD[I_(85)] += TBID; } else TBID = 0.0;
            if (DIV[I_(8)] >= TTFSS) { RD[I_(8)] -= TTFSS; RD[I_(85)] += TTFSS; } else TTFSS = 0.0;
            if (DIV[I_(86)] >= TMLL) { RD[I_(86)] -= TMLL; RD[I_(85)] += TMLL; } else TMLL = 0.0;
            // SECTION 30-1, PART 1
            for (int l = 1; l <= NLL; l++) { JDATE[l] = x.IDATE[l]; JCNL[l] = x.ICNL[l]; JJ[l] = x.JR[l]; }

            // SECTION 30-1, PART 2 .. 35-1: allocation by priority with proportioning of equal priorities
            int L1 = 1, NLK = NLL;
            bool allDone = false;
            while (!allDone)
            {
                int L2 = L1;
                for (int l = L1; l <= NLK; l++)
                {
                    L2 = l;
                    if (l == NLK) break;
                    if (JDATE[l + 1] < JDATE[l]) throw new InvalidDataException($"Right following {JDATE[l]} is out of order");
                    if (JDATE[l + 1] > JDATE[l]) break;
                }
                int LN = L2 - L1 + 1;
                if (LN > 1) for (int l = 1; l <= NR; l++) PCT[l] = 1.0;
                int JCOUNT = 0;
                while (true)
                {
                    if (LN > 1)
                    {
                        // SECTION 31-1, PART 3/4
                        Array.Clear(TRM); Array.Clear(CTR); Array.Clear(TR);
                        for (int l = L1; l <= L2; l++)
                        {
                            int ic = JCNL[l];
                            if (ic <= 0) continue;
                            int ir = x.IRCH[ic];
                            if (PCT[ir] <= 0.0 || (RD[ic] <= 0.001 && JJ[l] == 0)) T[l] = 0.0;
                            if (x.IVO[l] > 0 && x.SVL[l] <= VRD[x.IVO[l]]) T[l] = 0.0;
                            TR[ir] += T[l];
                        }
                        // SECTION 32-1
                        for (int l = 1; l <= NR; l++)
                        {
                            int ir = x.IORD[l];
                            if (ir <= 0 || x.ICF[ir] == 2) continue;
                            CTR[ir] += TR[ir];
                            TRM[ir] += TR[ir];
                            double trf = RF[ir] - TRM[ir];
                            if (trf >= 0.0 || CTR[ir] <= 0.0) PCT[ir] = 1.0;
                            else
                            {
                                PCT[ir] = RF[ir] / CTR[ir];
                                if (RF[ir] <= 0.1) PCT[ir] = 0.0;
                                TRM[ir] += trf;
                            }
                            int io = x.IDS[ir];
                            if (io == 0) continue;
                            CTR[io] += CTR[ir];
                            TRM[io] += TRM[ir];
                        }
                        // SECTION 33-1
                        for (int k = 1; k <= x.NCR; k++)
                            for (int l = 1; l <= NR; l++)
                            {
                                int ir = x.IORD[l];
                                if (ir <= 0 || x.ICF[ir] == 2) continue;
                                int io = x.IDS[ir];
                                if (io == 0) continue;
                                if (PCT[io] < PCT[ir]) PCT[ir] = PCT[io];
                            }
                    }
                    // SECTION 33-2
                    for (int ll = L1; ll <= L2; ll++)
                    {
                        int ic = JCNL[ll];
                        if (ic <= 0) continue;
                        int ir = x.IRCH[ic];
                        if (LN == 1) PCT[ir] = 1.0;
                        double r = T[ll] * PCT[ir];
                        if (r == 0.0) continue;
                        if (RD[ic] < r && JJ[ll] == 0) r = RD[ic];
                        int ig = ir;
                        if (JJ[ll] < 0)
                        {
                            if (r > RF[ig]) r = RF[ig];
                            if (r <= 0.0) continue;
                            double chk = AF[ir] + RD[ic];
                            if (r > chk) r = chk;
                            PF[ir] += r;
                        }
                        else
                        {
                            bool skip = false;
                            while (true)
                            {
                                if (r > RF[ig]) r = RF[ig];
                                if (r <= 0.0) { skip = true; break; }
                                ig = x.IDS[ig];
                                if (ig == 0) break;
                            }
                            if (skip) continue;
                            if (JJ[ll] != 0)
                            {
                                int lrrt = JJ[ll];
                                double rs = (x.RST[lrrt] - BRST[lrrt]) / C;
                                if (rs <= 0.01) T[ll] = 0.0;
                                if (r > rs) r = rs;
                                if (r <= 0.0) continue;
                                BRST[lrrt] += r * C;
                                DRA[x.MR[lrrt]] += r;
                            }
                            else
                            {
                                if (x.IVO[ll] > 0)
                                {
                                    int lv = x.IVO[ll];
                                    double rr = (x.SVL[ll] - VRD[lv]) / C;
                                    if (r > rr) r = rr;
                                    if (lv != x.V.VrdTribal && lv != x.V.VrdNonTribal)
                                    {
                                        if (r <= 0.0) continue;
                                        VRD[lv] += r * C;
                                    }
                                }
                                if (ir == 25 && ic != I_(22))
                                {
                                    if (r > RWCEX) r = RWCEX;
                                    if (r <= 0.0) { T[ll] = 0.0; continue; }
                                    RWCEX -= r;
                                }
                            }
                        }
                        // label 14
                        ig = ir;
                        if (JJ[ll] < 0)
                        {
                            RF[ig] -= r;
                            if (RF[ig] <= 0.1 && IRT[ig] == NLK) IRT[ig] = ll;
                        }
                        else
                        {
                            while (true)
                            {
                                RF[ig] -= r;
                                if (RF[ig] <= 0.1 && IRT[ig] == NLK) IRT[ig] = ll;
                                ig = x.IDS[ig];
                                if (ig == 0) break;
                            }
                        }
                        T[ll] -= r;
                        RD[ic] -= r;
                        if (JJ[ll] >= 0) TD[ir] += r;
                    }
                    // SECTION 34-1
                    if (RF[x.IFR] <= 0.1) { allDone = true; break; }
                    if (LN == 1) break;
                    JCOUNT++;
                    if (JCOUNT > 25) break;
                    bool again = false;
                    for (int l = 1; l <= NR; l++) if (PCT[l] > 0.00001 && PCT[l] < 0.999) again = true;
                    if (!again) break;
                }
                if (allDone) break;
                L1 = L2 + 1;
                if (L1 > NLK) break;
            }

            // SECTION 36-1, PART 4: Reservation Canal tribal (I91) / non-tribal (I92) split and volume limits VRD(1), VRD(2)
            {
                int i91 = I_(91), i92 = I_(92), vt = x.V.VrdTribal, vn = x.V.VrdNonTribal;
                double res1891nfd = 0.0;
                DM[i91] = DIV[i91] - RD[i91];
                if (!x.V.ReservationCases || (VRD[vt] < 100000.0 && VRD[vn] < 60000.0))
                {
                    if (DM[i91] > 13.0)
                    {
                        res1891nfd = DM[i91] - 13.0;
                        if (res1891nfd > 260.0) res1891nfd = 260.0;
                        double rem = (60000.0 - VRD[vn]) / C;
                        if (rem < 260.0) { res1891nfd = rem; if (res1891nfd < 0.0) res1891nfd = 0.0; }
                        DIV[i92] = res1891nfd + 13.0;
                    }
                    if (DM[i91] > 0.0 && DM[i91] <= 13.0) DIV[i92] = DM[i91];
                    DIV[i91] -= DIV[i92];
                    if (DIV[i91] > 390.0) { DIV[i92] += DIV[i91] - 390.0; RD[i92] = DIV[i91] - 390.0; DIV[i91] = 390.0; RD[i91] -= RD[i92]; }
                    double tribal = AF[44] - DIV[i92];
                    double tribalMax = (100000.0 - VRD[vt]) / C;
                    if (tribal > tribalMax) tribal = tribalMax;
                    if (tribal < 0.0) tribal = 0.0;
                    VRD[vt] += tribal * C;
                    VRD[vn] += res1891nfd * C;
                }
                else if (VRD[vt] >= 100000.0 && VRD[vn] < 60000.0)
                {
                    DIV[i92] = DIV[i91]; RD[i92] = RD[i91]; DIV[i91] = 0; RD[i91] = 0;
                    if (DM[i91] > 13.0)
                    {
                        res1891nfd = DM[i91] - 13.0;
                        if (res1891nfd > 260.0) res1891nfd = 260.0;
                        double rem = (60000.0 - VRD[vn]) / C;
                        if (rem < 260.0) { res1891nfd = rem; if (res1891nfd < 0.0) res1891nfd = 0.0; }
                    }
                    if (DM[i91] > 273 && DIV[i92] > 273) RD[i92] = DIV[i92] - 273;
                    double tribalNon = res1891nfd;
                    if (tribalNon > AF[44]) tribalNon = AF[44];
                    VRD[vn] += tribalNon * C;
                }
                else if (VRD[vt] < 100000.0 && VRD[vn] > 60000.0)
                {
                    if (DM[i91] > 13.0) DIV[i92] = 13;
                    if (DM[i91] > 0.0 && DM[i91] <= 13.0) DIV[i92] = DM[i91];
                    DIV[i91] -= DIV[i92];
                    if (DIV[i91] > 390.0) { DIV[i92] += DIV[i91] - 390.0; RD[i92] = DIV[i91] - 390.0; DIV[i91] = 390.0; RD[i91] -= RD[i92]; }
                    double tribal = AF[44] - DIV[i92];
                    double tribalMax = (100000.0 - VRD[vt]) / C;
                    if (tribal > tribalMax) tribal = tribalMax;
                    if (tribal < 0.0) tribal = 0.0;
                    VRD[vt] += tribal * C;
                }
                else if (VRD[vt] > 100000.0 && VRD[vn] > 60000.0)
                {
                    DIV[i92] = DIV[i91]; DIV[i91] = 0; RD[i91] = 0;
                    if (DM[i91] > 13.0) RD[i92] = DIV[i92] - 13;
                }
            }

            // SECTION 37-1: reach corrections for natural flow diverted downstream by canals sharing a right
            double cornf;
            cornf = RD[I_(17)] - DIV[I_(9)];
            if (cornf < 0.0) { TD[16] += cornf; RF[16] -= cornf; TD[17] -= cornf; }
            cornf = RD[I_(18)] - DIV[I_(19)];
            if (cornf < 0.0) { TD[17] += cornf; RF[17] -= cornf; TD[10] -= cornf; }
            cornf = RD[I_(15)] - DIV[I_(16)];
            if (cornf < 0.0) { TD[5] += cornf; RF[5] -= cornf; TD[36] -= cornf; }
            cornf = RD[I_(51)] - DIV[I_(52)] - DIV[I_(55)] - DIV[I_(56)] - DIV[I_(57)] - DIV[I_(96)] - DIV[I_(97)];
            if (cornf < 0.0) { TD[4] += cornf; RF[4] -= cornf; RF[32] -= cornf; RF[21] -= cornf; RF[5] -= cornf; TD[36] -= cornf; }
            cornf = RD[I_(53)] - DIV[I_(54)];
            if (cornf < 0.0) { TD[31] += cornf; RF[31] -= cornf; TD[6] -= cornf; }
            cornf = RD[I_(42)] - DIV[I_(78)] - DIV[I_(79)] - DIV[I_(80)];
            if (cornf < 0.0) { TD[16] += cornf; RF[16] -= cornf; TD[13] -= cornf; RF[13] += cornf; RF[30] += cornf; }
            cornf = RD[I_(49)] - DIV[I_(81)];
            if (cornf < 0.0) { TD[16] += cornf; RF[16] -= cornf; TD[30] -= cornf; RF[30] += cornf; }
            cornf = RD[I_(1)] - DIV[I_(68)] - DIV[I_(69)] - DIV[I_(70)] - DIV[I_(71)] - DIV[I_(72)];
            if (cornf < 0.0) { TD[8] += cornf; RF[8] -= cornf; TD[9] -= cornf; }
            // SECTION 37-1, PART 8: SWID recharge delivery
            double TSWID = TBID + TTFSS + TMLL;
            if (TSWID > 0.0)
            {
                if (RD[I_(85)] > 0.0)
                {
                    RD[I_(1)] += TBID / TSWID * RD[I_(85)];
                    RD[I_(8)] += TTFSS / TSWID * RD[I_(85)];
                    RD[I_(86)] += TMLL / TSWID * RD[I_(85)];
                    TBID = TBID / TSWID * (TSWID - RD[I_(85)]);
                    TTFSS = TTFSS / TSWID * (TSWID - RD[I_(85)]);
                    TMLL = TMLL / TSWID * (TSWID - RD[I_(85)]);
                    RD[I_(85)] = 0.0;
                    TSWID = TBID + TTFSS + TMLL;
                }
                TD[6] -= TSWID; RF[6] += TSWID; RF[22] += TSWID; RF[38] += TSWID; RF[7] += TSWID;
                RF[8] += TTFSS + TMLL; TD[8] += TBID; TD[9] += TTFSS + TMLL;
            }
            state.AVSWID += TSWID * C;
            // SECTION 37-2: Eagle Rock credit to Willow Creek canals (I38..I39, then Sand Creek I20 and Willow Creek I21)
            {
                double rerc = ERC;
                bool done = false;
                for (int l = I_(38); l <= I_(39); l++)
                {
                    if (l == I_(20) || l == I_(21) || l == I_(22)) continue;
                    RD[l] -= rerc;
                    if (RD[l] >= 0.0) { rerc = 0.0; done = true; break; }
                    rerc = -RD[l]; RD[l] = 0.0;
                }
                if (!done)
                {
                    int l = I_(20);
                    while (true)
                    {
                        RD[l] -= rerc;
                        if (RD[l] >= 0.0) { rerc = 0.0; break; }
                        rerc = -RD[l]; RD[l] = 0.0;
                        if (l == I_(21)) break;
                        l = I_(21);
                    }
                }
            }
            // SECTION 38-1
            RD[I_(10)] = DIV[I_(10)] - CCWT;
            if (RD[I_(10)] < 0.0) RD[I_(10)] = 0.0;
            for (int l = 1; l <= ND; l++)
            {
                DM[l] = x.JC[l] >= 0 ? DIV[l] - RD[l] : 0.0;
                if (x.JC[l] != 0) RD[l] = 0.0;
                AD[l] = RD[l] * C;
                SRM[l] -= AD[l];
                STOR[l] += AD[l];
                TDIV[l] += DIV[l] * C;
            }
            // SECTION 39-1
            for (int l = 1; l <= NR; l++) SF[l] = AF[l] - RF[l] - PF[l];
            for (int k = 1; k <= x.NCR; k++)
                for (int j = 1; j <= NR; j++)
                {
                    int ir = x.IORD[j];
                    if (ir <= 0 || x.ICF[ir] == 2) continue;
                    int io = x.IDS[ir];
                    if (io == 0) continue;
                    if (IRT[io] < IRT[ir]) IRT[ir] = IRT[io];
                }
            // SECTION 40-1: system totals
            double tt4 = 0, tt15 = 0;
            for (int l = 1; l <= NP; l++) { tt15 += DRA[l]; CEV[l] += EVAP[l] * C; tt4 += DS[l]; }
            double tt9 = 0; for (int l = 1; l <= ND; l++) tt9 += STOR[l];
            GT[1] += tt4 * C;
            if (SF[9] > 0.0) GT[2] += SF[9] * C;
            GT[3] += tt15 * C;
            if (SF[9] < 0.0) GT[4] += -SF[9] * C;
            GT[6] += RIRL * C;
            GT[7] += WCSL * C;
            GT[8] += ERC * C;
            GT[9] = CAFGD * C;
            var brstOut = (double[])BRST.Clone();
            // SECTION 40-2: September 15 - reservoir rights may fill again
            if (JDY[KD] == 258) Array.Clear(BRST);
            // SECTION 41-1
            for (int l = 1; l <= NEP; l++) TSE[l] += ECH[l] * C;

            var lastRight = new int[NR + 1];
            for (int l = 1; l <= NR; l++) lastRight[l] = x.IDATE[Math.Clamp(IRT[l], 1, NLL)];
            results.Add(new SnkwraDay(dates[KD], (double[])F.Clone(), (double[])AF.Clone(), (double[])RF.Clone(), (double[])PF.Clone(), (double[])SF.Clone(),
                (double[])TD.Clone(), (double[])TRD.Clone(), (double[])AG.Clone(), lastRight, (double[])DIV.Clone(), (double[])RD.Clone(),
                (double[])STOR.Clone(), (double[])SRM.Clone(), (double[])TDIV.Clone(), (double[])DRA.Clone(), brstOut, (double[])VRD.Clone(), RES2.Skip(1).Sum(),
                (double[])EVAP.Clone(), AFETPH));
        }
        return results;
    }

    // ---------------------------------------------------------------- validation against SNKWRA.NAL

    /// <summary>SNKWRA.NAL records: D (DIV, RD, STOR, SRM, TDIV), R (CEV, EVAP, DRA, SAC, content), F (F, AF, SF, AG, last right), M (misc).</summary>
    public static Dictionary<(int Stn, char Type, DateOnly Date), double[]> LoadNal(string path)
    {
        var d = new Dictionary<(int, char, DateOnly), double[]>();
        foreach (var raw in File.ReadLines(path, Encoding.Latin1))
        {
            if (raw.Length < 26 || !int.TryParse(raw.AsSpan(0, 8), out int stn) || !int.TryParse(raw.AsSpan(9, 7), out int ydd)) continue;
            var date = new DateOnly(ydd / 1000, 1, 1).AddDays(ydd % 1000 - 1);
            var v = new List<double>();
            for (int s = 16; s + 10 <= raw.Length + 9 && s < raw.Length; s += 10)
                v.Add(double.TryParse(raw.AsSpan(s, Math.Min(10, raw.Length - s)).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double z) ? z : 0.0);
            d[(stn, raw[8], date)] = v.ToArray();
        }
        return d;
    }

    /// <summary>Season comparison of the port with SNKWRA.NAL: per reach, mean |difference| of natural flow F, actual flow AF, stored flow SF
    /// and gain AG (cfs) and days whose last-right-in-priority differs; per diversion, season storage use STOR and remaining SRM at the
    /// last day, and days whose remaining (storage) diversion RD differs by more than 0.5 cfs.</summary>
    public static string Compare(SnkwraInputs x, IReadOnlyList<SnkwraDay> days, Dictionary<(int, char, DateOnly), double[]> nal, int maxRows = 40)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== SNKWRA port vs SNKWRA.NAL: {days.Count} days {days[0].Date:yyyy-MM-dd} .. {days[^1].Date:yyyy-MM-dd} ===");
        sb.AppendLine($"  {"rch",3} {"name",-24}{"days",5}{"|dF|",8}{"|dAF|",8}{"|dSF|",8}{"|dAG|",8}{"maxdF",8}  {"lastRt",6}");
        int reachDays = 0; double sumAbsF = 0; int irtBad = 0;
        for (int r = 1; r <= x.NR; r++)
        {
            int n = 0, irtDiff = 0; double dF = 0, dAF = 0, dSF = 0, dAG = 0, mx = 0;
            foreach (var d in days)
            {
                if (!nal.TryGetValue((JRN[r], 'F', d.Date), out var v) || v.Length < 5) continue;
                n++;
                double e = Math.Abs(d.F[r] - v[0]);
                dF += e; mx = Math.Max(mx, e); dAF += Math.Abs(d.AF[r] - v[1]); dSF += Math.Abs(d.SF[r] - v[2]); dAG += Math.Abs(d.AG[r] - v[3]);
                if ((int)v[4] != d.LastRightDate[r]) irtDiff++;
            }
            if (n == 0) continue;
            reachDays += n; sumAbsF += dF; irtBad += irtDiff;
            sb.AppendLine($"  {r,3} {x.ReachNames[r],-24}{n,5}{dF / n,8:F1}{dAF / n,8:F1}{dSF / n,8:F1}{dAG / n,8:F1}{mx,8:F0}  {irtDiff,6}");
        }
        sb.AppendLine($"  reaches: mean |dF| {sumAbsF / Math.Max(1, reachDays):F2} cfs; last-right-in-priority differs on {irtBad} of {reachDays} reach-days");

        // volume-limit totals VRD (.NAL "M" lines 7..): first day each slot departs from the legacy by more than 1 AF
        var vrdNotes = new List<string>();
        for (int k = 1; k <= 40; k++)
            foreach (var d in days)
            {
                var vals = Enumerable.Range(7, x.V.NalVrdLines).SelectMany(m => nal.TryGetValue((99999900 + m, 'M', d.Date), out var v) ? v : []).ToArray();
                if (k > vals.Length) break;
                if (Math.Abs(vals[k - 1] - d.VRD[k]) > 1.0) { vrdNotes.Add($"VRD({k}) from {d.Date:yyyy-MM-dd}: legacy {vals[k - 1]:F1}, port {d.VRD[k]:F1}"); break; }
            }
        sb.AppendLine(vrdNotes.Count == 0 ? "  volume-limit totals (VRD): all match within 1 AF" : "  volume-limit totals (VRD) differ: " + string.Join("; ", vrdNotes));

        var rows = new List<(int Stn, string Name, double LegStor, double EngStor, double LegSrm, double EngSrm, int RdDays, int Days)>();
        var last = days[^1];
        for (int l = 1; l <= x.ND; l++)
        {
            int rdDays = 0, n = 0;
            foreach (var d in days)
            {
                if (!nal.TryGetValue((x.IDN[l], 'D', d.Date), out var v) || v.Length < 4) continue;
                n++;
                if (Math.Abs(d.RD[l] - v[1]) > 0.5) rdDays++;
            }
            if (!nal.TryGetValue((x.IDN[l], 'D', last.Date), out var lv)) continue;
            rows.Add((x.IDN[l], x.DivNames[l], lv[2], last.STOR[l], lv[3], last.SRM[l], rdDays, n));
        }
        double tl = rows.Sum(r => r.LegStor), te = rows.Sum(r => r.EngStor);
        int match = rows.Count(r => Math.Abs(r.EngStor - r.LegStor) <= Math.Max(1.0, 0.001 * Math.Abs(r.LegStor)));
        sb.AppendLine($"\n  diversions: season storage use (STOR) matches within 1 AF / 0.1% for {match} of {rows.Count}; total legacy {tl:N0} AF, port {te:N0} AF");
        sb.AppendLine($"  {"stn",-9}{"name",-17}{"legSTOR",11}{"portSTOR",11}{"diff",9}{"legSRM",11}{"portSRM",11}  {"RDdays",6}");
        foreach (var r in rows.Where(r => Math.Abs(r.EngStor - r.LegStor) > Math.Max(1.0, 0.001 * Math.Abs(r.LegStor)) || r.RdDays > 0)
                     .OrderByDescending(r => Math.Abs(r.EngStor - r.LegStor)).Take(maxRows))
            sb.AppendLine($"  {r.Stn,-9}{r.Name,-17}{r.LegStor,11:F1}{r.EngStor,11:F1}{r.EngStor - r.LegStor,9:F1}{r.LegSrm,11:F1}{r.EngSrm,11:F1}  {r.RdDays,6}");
        return sb.ToString();
    }

    /// <summary>Daily detail for one reach: days whose natural flow F or gain AG differs from SNKWRA.NAL by more than 0.5 cfs.</summary>
    public static string DetailReach(SnkwraInputs x, IReadOnlyList<SnkwraDay> days, Dictionary<(int, char, DateOnly), double[]> nal, int reach)
    {
        var sb = new StringBuilder($"=== reach {reach} {x.ReachNames[reach]} ({JRN[reach]}): days with |dF| or |dAG| > 0.5 cfs ===\n");
        sb.AppendLine($"  {"date",-10}{"legF",9}{"portF",9}{"legAF",9}{"portAF",9}{"legAG",9}{"portAG",9}");
        foreach (var d in days)
            if (nal.TryGetValue((JRN[reach], 'F', d.Date), out var v) && (Math.Abs(v[0] - d.F[reach]) > 0.5 || Math.Abs(v[3] - d.AG[reach]) > 0.5))
                sb.AppendLine($"  {d.Date:yyyy-MM-dd}{v[0],9:F1}{d.F[reach],9:F1}{v[1],9:F1}{d.AF[reach],9:F1}{v[3],9:F1}{d.AG[reach],9:F1}");
        return sb.ToString();
    }

    /// <summary>Daily detail for one diversion: days whose DIV or remaining diversion RD differs from SNKWRA.NAL by more than 0.5 cfs.</summary>
    public static string DetailDiversion(SnkwraInputs x, IReadOnlyList<SnkwraDay> days, Dictionary<(int, char, DateOnly), double[]> nal, int stn)
    {
        int l = Array.IndexOf(x.IDN, stn);
        if (l <= 0) return $"station {stn} not on the .DPL\n";
        var sb = new StringBuilder($"=== {stn} {x.DivNames[l]} (order {l}, reach {x.IRCH[l]}, JC {x.JC[l]}): days with |dDIV| or |dRD| > 0.5 cfs ===\n");
        sb.AppendLine($"  {"date",-10}{"legDIV",9}{"portDIV",9}{"legRD",9}{"portRD",9}{"legSTOR",11}{"portSTOR",11}");
        foreach (var d in days)
            if (nal.TryGetValue((stn, 'D', d.Date), out var v) && (Math.Abs(v[0] - d.DIV[l]) > 0.5 || Math.Abs(v[1] - d.RD[l]) > 0.5))
                sb.AppendLine($"  {d.Date:yyyy-MM-dd}{v[0],9:F1}{d.DIV[l],9:F1}{v[1],9:F1}{d.RD[l],9:F1}{v[2],11:F1}{d.STOR[l],11:F1}");
        return sb.ToString();
    }

    /// <summary>State at the end of <paramref name="date"/> as SNKWRA.NAL records it (the allocation file the next run would read).</summary>
    public static SnkwraState StateFromNal(SnkwraInputs x, Dictionary<(int, char, DateOnly), double[]> nal, DateOnly date)
    {
        var s = SnkwraState.Zero(x);
        for (int l = 1; l <= x.ND; l++)
            if (nal.TryGetValue((x.IDN[l], 'D', date), out var v) && v.Length >= 5) { s.STOR[l] = v[2]; s.SRM[l] = v[3]; s.TDIV[l] = v[4]; }
        var res = new[] { 0, 13010500, 13032450, 13039000, 13042000, 13046500, 13057950, 13076500, 13081000, 13087900 };
        for (int l = 1; l <= x.NP; l++) if (nal.TryGetValue((res[l], 'R', date), out var v)) s.CEV[l] = v[0];
        double[] M(int k) => nal.TryGetValue((99999900 + k, 'M', date), out var v) ? v : [];
        var brst = Enumerable.Range(1, 4).SelectMany(M).ToArray();
        for (int l = 1; l <= x.NSR && l - 1 < brst.Length; l++) s.BRST[l] = brst[l - 1];
        var gt = M(5).Concat(M(6)).ToArray();
        for (int l = 1; l <= 10 && l - 1 < gt.Length; l++) s.GT[l] = gt[l - 1];
        var vrd = Enumerable.Range(7, x.V.NalVrdLines).SelectMany(M).ToArray();
        for (int l = 1; l <= 40 && l - 1 < vrd.Length; l++) s.VRD[l] = vrd[l - 1];
        int t0 = 7 + x.V.NalVrdLines;
        var tse = Enumerable.Range(t0, 5).SelectMany(M).ToArray();
        for (int l = 1; l <= 30 && l - 1 < tse.Length; l++) s.TSE[l] = tse[l - 1];
        s.AVSWID = M(t0 + 5).FirstOrDefault();
        return s;
    }

    /// <summary>The state before <paramref name="day"/> such that running that day reproduces the .NAL state at its end: start from the
    /// .NAL values and take back the port's own one-day change, a few times (the change depends only weakly on the state).</summary>
    public static SnkwraState BackOutFirstDay(SnkwraInputs x, SnkwraHistory h, Dictionary<(int, char, DateOnly), double[]> nal, DateOnly day)
    {
        var target = StateFromNal(x, nal, day);
        var s0 = target.Clone();
        static void Fix(double[] s0, double[] after, double[] target) { for (int i = 0; i < s0.Length; i++) s0[i] = target[i] - (after[i] - s0[i]); }
        for (int it = 0; it < 4; it++)
        {
            var t = s0.Clone();
            Run(x, h, day, day, t);
            Fix(s0.STOR, t.STOR, target.STOR); Fix(s0.SRM, t.SRM, target.SRM); Fix(s0.TDIV, t.TDIV, target.TDIV); Fix(s0.BRST, t.BRST, target.BRST);
            Fix(s0.CEV, t.CEV, target.CEV); Fix(s0.GT, t.GT, target.GT); Fix(s0.VRD, t.VRD, target.VRD); Fix(s0.TSE, t.TSE, target.TSE);
            s0.AVSWID = target.AVSWID - (t.AVSWID - s0.AVSWID);
        }
        return s0;
    }

    /// <summary>One legacy run of a water year: its first regulated day and what was reset at its start. <see cref="System"/> is an
    /// SNKSYS.IND-format file (reservoir evaporation, storage right fills, system totals); <see cref="Diversions"/> is "zero", an
    /// SNKCAN.IND-format file, or null to carry the diversion accounts on; <see cref="ZeroVolumes"/> zeroes the volume-limit, exchange
    /// and SWID totals; <see cref="SeedFromNal"/> takes the starting state from SNKWRA.NAL (when the reset file is not archived).</summary>
    public sealed record SnkwraRunSpec(DateOnly Start, string? System = null, string? Diversions = null, bool ZeroVolumes = false, bool SeedFromNal = false, string? Note = null, string? Version = null, bool ZeroGainDiff = false);

    /// <summary>How the final accounting of one water year was run: program version, rights file and the runs.</summary>
    public sealed record SnkwraYearSpec(string Version, string Rts, List<SnkwraRunSpec> Runs);

    public static Dictionary<int, SnkwraYearSpec> LoadRunSpecs(string path) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<int, SnkwraYearSpec>>(File.ReadAllText(path), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip })!;

    /// <summary>Runs a water year the way its final legacy accounting was run (<paramref name="spec"/>), with inputs from SNKWRA.HST.</summary>
    public static (SnkwraInputs Inputs, List<SnkwraDay> Days, List<string> Notes) RunWaterYear(string yearDir, int year, SnkwraYearSpec spec, Dictionary<(int, char, DateOnly), double[]> nal)
    {
        var byVersion = new Dictionary<string, SnkwraInputs>();
        SnkwraInputs For(string? v) { v ??= spec.Version; if (!byVersion.TryGetValue(v, out var xi)) byVersion[v] = xi = LoadInputs(yearDir, SnkwraVersion.Parse(v), spec.Rts); return xi; }
        var x = For(null);
        var h = LoadHst(Path.Combine(yearDir, "SNKWRA.HST"));
        var notes = new List<string> { $"SNKWRAPC VER {x.V.Name}, rights {spec.Rts} ({x.NLL}), {x.ND} diversions" };
        notes.AddRange(OverlayRunHistory(yearDir, h));
        var wyEnd = new DateOnly(year, 10, 31);
        var state = SnkwraState.Zero(x);
        var all = new List<SnkwraDay>();
        var runs = spec.Runs.OrderBy(r => r.Start).ToList();
        for (int k = 0; k < runs.Count; k++)
        {
            var r = runs[k];
            var xr = For(r.Version);
            var to = k + 1 < runs.Count ? runs[k + 1].Start.AddDays(-1) : wyEnd;
            if (r.SeedFromNal) state = BackOutFirstDay(xr, h, nal, r.Start);
            if (r.System is { Length: > 0 }) ApplySysReset(Path.Combine(yearDir, r.System), x, state);
            if (r.Diversions == "zero") { Array.Clear(state.STOR); Array.Clear(state.SRM); Array.Clear(state.TDIV); }
            else if (r.Diversions is { Length: > 0 }) ApplyCanReset(Path.Combine(yearDir, r.Diversions), x, state);
            if (r.ZeroVolumes) { Array.Clear(state.VRD); Array.Clear(state.TSE); state.AVSWID = 0.0; }
            if (r.ZeroGainDiff) state.GT[9] = 0.0;
            notes.Add($"run {r.Start:yyyy-MM-dd} .. {to:yyyy-MM-dd} VER {xr.V.Name}: {(r.SeedFromNal ? "state from .NAL; " : "")}system {r.System ?? "carried"}; diversions {r.Diversions ?? "carried"}{(r.ZeroVolumes ? "; volume/exchange totals zeroed" : "")}{(r.ZeroGainDiff ? "; American Falls gain difference zeroed" : "")}{(r.Note is null ? "" : $" ({r.Note})")}");
            all.AddRange(Run(xr, h, r.Start, to, state));
        }
        return (x, all, notes);
    }

    /// <summary>For network mode: a diversion's legacy reach gage and the gages below it (IDS chain), used to place stations that are not on
    /// the GIS graph into the graph-derived reach holding the first of those gages.</summary>
    public static Func<int, IEnumerable<int>> LegacyGageChain(SnkwraInputs x)
    {
        var reachOf = new Dictionary<int, int>();
        for (int l = 1; l <= x.ND; l++) reachOf.TryAdd(x.IDN[l], x.IRCH[l]);
        return stn =>
        {
            var chain = new List<int>();
            if (!reachOf.TryGetValue(stn, out int r)) return chain;
            for (int k = 0; r > 0 && k < 60; k++, r = x.IDS[r]) chain.Add(JRN[r]);
            return chain;
        };
    }

    /// <summary>Legacy mode of the engine for WD01: runs the year as its final SNKWRAPC accounting was run and returns it as the engine's
    /// yearly summary (flows by legacy reach number, diversion and natural-flow volume by station, remaining storage by canal), so the
    /// engine's validators and report writers see Snake through the same entry point as every basin.</summary>
    /// <summary>SNKWRAPC 17-1 / 18-2 reservoir evaporation for network mode: AF by (reservoir station, calendar day the reservoir was read,
    /// i.e. the Milner day + its LGG lag), and the American Falls phreatophyte ET (cfs) by Milner day, from a port run of the year
    /// (null when the year has no run spec).</summary>
    public static (Dictionary<(int Stn, DateOnly Date), double> EvapAf, Dictionary<DateOnly, double> AfEtphCfs)? ReservoirEvaporation(BasinConfiguration basin, string dataDir, int year)
    {
        string specPath = basin.LegacyRunSpecs ?? Path.Combine("basins", basin.BasinId, "snkwra_runs.json");
        if (!File.Exists(specPath) || !LoadRunSpecs(specPath).TryGetValue(year, out var spec)) return null;
        string yDir = Path.Combine(dataDir, year.ToString("D4"));
        string nalPath = Path.Combine(yDir, "SNKWRA.NAL");
        var (x, days, _) = RunWaterYear(yDir, year, spec, File.Exists(nalPath) ? LoadNal(nalPath) : new Dictionary<(int, char, DateOnly), double[]>());
        var ev = new Dictionary<(int, DateOnly), double>(); var et = new Dictionary<DateOnly, double>();
        foreach (var d in days)
        {
            et[d.Date] = d.AFETPH;
            if (d.EVAP is null) continue;
            for (int l = 1; l < d.EVAP.Length && l < IRESN.Length; l++)
                if (d.EVAP[l] != 0.0) { var k = (IRESN[l], d.Date.AddDays(x.LGG[l])); ev[k] = ev.GetValueOrDefault(k) + d.EVAP[l] * C; }
        }
        return (ev, et);
    }

    /// <summary>Reservoir storage-right fill counters (BRST, AF by right 1..NSR) at the start of the year's first legacy run, built as the
    /// port builds it (state backed out of SNKWRA.NAL and/or the SNKSYS reset file named by the run spec). For network mode when no
    /// Nov 1 SNKSYS file is archived (WY2010). Null when the year has no run spec.</summary>
    public static Dictionary<int, double>? InitialFillCounters(BasinConfiguration basin, string dataDir, int year)
    {
        string specPath = basin.LegacyRunSpecs ?? Path.Combine("basins", basin.BasinId, "snkwra_runs.json");
        if (!File.Exists(specPath) || !LoadRunSpecs(specPath).TryGetValue(year, out var spec) || spec.Runs.Count == 0) return null;
        string yDir = Path.Combine(dataDir, year.ToString("D4"));
        var first = spec.Runs.OrderBy(r => r.Start).First();
        var x = LoadInputs(yDir, SnkwraVersion.Parse(first.Version ?? spec.Version), spec.Rts);
        var h = LoadHst(Path.Combine(yDir, "SNKWRA.HST"));
        OverlayRunHistory(yDir, h);
        string nalPath = Path.Combine(yDir, "SNKWRA.NAL");
        var state = SnkwraState.Zero(x);
        if (first.SeedFromNal && File.Exists(nalPath)) state = BackOutFirstDay(x, h, LoadNal(nalPath), first.Start);
        if (first.System is { Length: > 0 }) ApplySysReset(Path.Combine(yDir, first.System), x, state);
        return Enumerable.Range(1, x.NSR).ToDictionary(k => k, k => state.BRST[k]);
    }

    public static YearlyRunSummary? RunAsEngineYear(BasinConfiguration basin, string dataDir, int year, Action<DailyLedgerEntry>? onDaySolved = null)
    {
        string specPath = basin.LegacyRunSpecs ?? Path.Combine("basins", basin.BasinId, "snkwra_runs.json");
        if (!File.Exists(specPath) || !LoadRunSpecs(specPath).TryGetValue(year, out var spec)) return null;
        string yDir = Path.Combine(dataDir, year.ToString("D4"));
        string nalPath = Path.Combine(yDir, "SNKWRA.NAL");
        var nal = File.Exists(nalPath) ? LoadNal(nalPath) : new Dictionary<(int, char, DateOnly), double[]>();
        var (x, days, _) = RunWaterYear(yDir, year, spec, nal);
        if (days.Count == 0) return null;
        var ledger = new List<DailyLedgerEntry>(days.Count);
        foreach (var d in days)
        {
            var reachNat = new Dictionary<int, double>(); var reachAct = new Dictionary<int, double>();
            for (int r = 1; r <= x.NR; r++) { reachNat[r] = d.F[r] * C; reachAct[r] = d.AF[r] * C; }
            var div = new Dictionary<int, double>(); var nat = new Dictionary<int, double>(); var bal = new Dictionary<string, double>();
            for (int l = 1; l <= x.ND; l++)
            {
                div[x.IDN[l]] = d.DIV[l] * C;
                nat[x.IDN[l]] = (d.DIV[l] - d.RD[l]) * C;
                bal[$"STN_{x.IDN[l]}"] = d.SRM[l];
            }
            var e = new DailyLedgerEntry(d.Date, d.ReservoirContentAf, Math.Max(0.0, d.SF[x.IFR]) * C, 0.0, bal, div, nat, reachAct, ReachNaturalFlowAf: reachNat);
            ledger.Add(e);
            onDaySolved?.Invoke(e);
        }
        var last = days[^1];
        var peak = ledger.MaxBy(e => e.PhysStorageAf)!;
        return new YearlyRunSummary(year, ledger.Count, ledger[0].Date, ledger[^1].Date, peak.Date, peak.PhysStorageAf, days.Sum(d => d.DRA.Sum()) * C,
            ledger.Sum(e => e.PassThroughAf), ledger[^1].PhysStorageAf, new Dictionary<string, double>(ledger[^1].Balances), ledger);
    }
}
