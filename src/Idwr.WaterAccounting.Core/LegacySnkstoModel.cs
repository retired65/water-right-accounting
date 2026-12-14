using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

/// <summary>Operator answers of an SNKSTO run (the program is interactive): the season evaporation total entered at the YIELDCALC prompt
/// (0 = use INDIN.DAT's evaporation column), and the reservoirs (1-based account numbers K of the allocation loop) for which the failure to
/// fill was answered "Y" (flood control / no carryover privileges: carryover wiped out).</summary>
public sealed record SnkstoAnswers(double TotalEvaporation = 0.0, int[]? FloodAccounts = null);

/// <summary>Result per storage user (1-based, SPACEIN.DAT order): allocation by account after yield (STOR 1..13), total allocation
/// STOR(14), rental/bank supply STOR(15), total supply STOR(16), the season accounts (used, reverted to the bank, returned from the
/// rental pool, balance, adjustment, excess use, carryover) and the end-of-season carryover by account.</summary>
public sealed class SnkstoResult
{
    public int JE, JEN;
    public int[] ID = [];
    public string[] Name = [];
    public double[] Space = [], Fill = [], Evap = [], Yield = [];
    public double[,] Alloc = new double[0, 0];   // after yield, accounts 1..16 (14 total, 15 bank, 16 total supply)
    public double[,] Carry = new double[0, 0];   // end-of-season carryover by account 1..13
    public double[] Used = [], Wbrv = [], Rfwb = [], Baln = [], Adju = [], Excs = [], Tcryo = [];
}

/// <summary>
/// Port of SNKSTO.FOR (WD01 Upper Snake storage allocation and accounting, rev. Feb 2008 / Jul 2009, the build used for the WY2010 and
/// WY2011 final storage reports): yield of each reservoir after evaporation, allocation of each reservoir's new fill to spaceholders in
/// proportion to space (Palisades and American Falls by whole-reservoir contract shares, Jackson Lake's Twin Falls space last to fill,
/// Palisades water users as one account, rental last-to-fill space), the per-canal supply (SNKCAN.IND), the season accounts (use,
/// reversion to the rental pool, balance, excess use) and the carryover by reservoir, taken out in the IOR order after last-to-fill.
/// Arrays are 1-based like the Fortran.
/// </summary>
public static class LegacySnkstoModel
{
    private static readonly int[] KREND = { 0, 13038150, 13038500, 13046450, 13049500, 13050590, 13055351, 13057260, 13058550, 13069500, 13088000, 99999999 };
    private static readonly int[] IOR = { 0, 6, 7, 11, 9, 10, 3, 4, 2, 1, 5, 8, 13 };

    private static double F(string line, int start, int len, int implied = 1)
    {
        if (start >= line.Length) return 0.0;
        string s = line.Substring(start, Math.Min(len, line.Length - start)).Trim();
        if (s.Length == 0) return 0.0;
        double v = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        return s.Contains('.') ? v : v / Math.Pow(10, implied);
    }

    public static SnkstoResult Run(string dir, SnkstoAnswers ans, StringBuilder? log = null)
    {
        string[] Lines(string name) => File.ReadAllLines(Path.Combine(dir, name), Encoding.Latin1).Where(l => l.Trim().Length > 0).ToArray();
        // ---- SPACEIN.DAT (I8,A1,A14,13F8.1) and reach groups NDEND
        var sp = Lines("SPACEIN.DAT");
        int JE = sp.Length;
        var ID = new int[JE + 1]; var UNAME = new string[JE + 1];
        var STOR = new double[JE + 1, 17]; var SPAC = new double[JE + 1, 14]; var CRYO = new double[JE + 1, 14];
        var SPLF = new double[JE + 1, 13]; var STLF = new double[JE + 1, 14]; var NSTO = new double[JE + 1, 14];
        var NDEND = new int[12];
        int L = 1, IPALU = 0, JNSTF = 0, JSSTF = 0;
        for (int i = 1; i <= JE; i++)
        {
            string ln = sp[i - 1];
            ID[i] = int.Parse(ln.AsSpan(0, 8)); UNAME[i] = ln.Substring(9, 14).Trim();
            for (int k = 1; k <= 13; k++) STOR[i, k] = F(ln, 23 + 8 * (k - 1), 8);
            if (ID[i] == 99999300) IPALU = i;
            if (ID[i] == 13087000) JNSTF = i;
            if (ID[i] == 13087500) JSSTF = i;
            if (ID[i] >= KREND[L]) { NDEND[L] = i - 1; L++; }
        }
        NDEND[L] = JE;
        int JEN = NDEND[10];
        for (int i = 1; i <= JE; i++) for (int k = 1; k <= 13; k++) SPAC[i, k] = STOR[i, k];
        // ---- CARRYIN.DAT, LTFIN.DAT (I8,1X,A14,13F8.1 / 11F8.1)
        var cr = Lines("CARRYIN.DAT"); var lt = Lines("LTFIN.DAT");
        for (int i = 1; i <= JE; i++)
        {
            if (int.Parse(cr[i - 1].AsSpan(0, 8)) != ID[i]) throw new InvalidDataException($"CARRYIN line {i}: {cr[i - 1][..8]} != SPACEIN {ID[i]}");
            if (int.Parse(lt[i - 1].AsSpan(0, 8)) != ID[i]) throw new InvalidDataException($"LTFIN line {i}: {lt[i - 1][..8]} != SPACEIN {ID[i]}");
            for (int k = 1; k <= 13; k++) CRYO[i, k] = F(cr[i - 1], 23 + 8 * (k - 1), 8);
            for (int k = 1; k <= 11; k++) SPLF[i, k] = F(lt[i - 1], 23 + 8 * (k - 1), 8);
        }
        // ---- INDIN.DAT (9X,A14,2X,4F10.0)
        var ind = Lines("INDIN.DAT");
        var RNAME = new string[14]; var SPACE = new double[14]; var FILL = new double[14]; var EVAP = new double[14]; var FILLATE = new double[14];
        for (int k = 1; k <= 13; k++)
        {
            string ln = ind[k - 1];
            RNAME[k] = ln.Substring(9, 14).Trim(); SPACE[k] = F(ln, 25, 10, 0); FILL[k] = F(ln, 35, 10, 0); EVAP[k] = F(ln, 45, 10, 0); FILLATE[k] = F(ln, 55, 10, 0);
        }

        // ---- SUBROUTINE YIELDCALC: last-to-fill space and yield, evaporation, percent available
        var TLFSPC = new double[14];
        for (int k = 1; k <= 11; k++) for (int j = 1; j <= JE; j++) TLFSPC[k] += SPLF[j, k];
        for (int k = 1; k <= 11; k++) TLFSPC[12] += TLFSPC[k];
        if (Math.Abs(TLFSPC[12] - SPACE[11]) > 0.5) log?.AppendLine($"  ---TOTAL LAST TO FILL SPACE {TLFSPC[12]:F1} DOESNT MATCH WRAs SPACE {SPACE[11]:F1}---");
        if (TLFSPC[12] != 0.0)
            for (int kr = 1; kr <= 11; kr++)
                for (int kd = 1; kd <= JE; kd++)
                {
                    SPLF[kd, 12] += SPLF[kd, kr];
                    STLF[kd, kr] = FILL[11] * SPLF[kd, kr] / TLFSPC[12];
                    STLF[kd, 12] += STLF[kd, kr];
                }
        if (FILL[6] > 0.0) { FILL[5] += FILL[6]; FILL[6] = 0.0; }
        double FLL = 0.0; for (int k = 1; k <= 12; k++) FLL += FILL[k];
        if (ans.TotalEvaporation != 0.0) for (int k = 1; k <= 12; k++) EVAP[k] = ans.TotalEvaporation * FILL[k] / FLL;
        var YIELD = new double[14]; var PAVAIL = new double[14];
        for (int k = 1; k <= 13; k++) { YIELD[k] = FILL[k] - EVAP[k]; PAVAIL[k] = FILL[k] > 0.0 ? YIELD[k] / FILL[k] : 0.0; }

        // ---- PART 1: total space by account (TABLE sums STOR(I,1..13) over all users in the eleven groups)
        var TSPAC = new double[14];
        for (int i = 1; i <= JE; i++) for (int k = 1; k <= 13; k++) TSPAC[k] += STOR[i, k];

        // ---- allocation of new fill
        var CTOTC = new double[14]; var CNSTO = new double[14];
        for (int k = 1; k <= 13; k++) for (int i = 1; i <= JE; i++) CTOTC[k] += CRYO[i, k];
        int IJKSN = 0;
        bool FLD = false;
        double PUNSTO = 0.0, PUTSTO = 0.0, TJNSTFSP = 0, TJSSTFSP = 0, TJTFSP = 0, TJNSTFCO = 0, TJSSTFCO = 0, JKTFNSTO = 0;
        var flood = new HashSet<int>(ans.FloodAccounts ?? []);
        for (int K = 1; K <= 13; K++)
        {
            int KRS = K > 3 ? K - 1 : K;
            double TSP = K == 2 ? TSPAC[2] + TSPAC[3] : TSPAC[K];
            if (TSP <= 0.0) continue;
            double FIL = FILL[KRS];
            string RNAM = RNAME[KRS];
            if (K == 3) { FIL = PUTSTO; RNAM = "PALISADES USRS"; }
            if (FIL > TSP) throw new InvalidOperationException($"{RNAM} has fill = {FIL:F1} > total space = {TSP:F1}");
            bool zeroCarry = FIL == TSP;
            if (!zeroCarry)
            {
                FLD = flood.Contains(K);
                log?.AppendLine($"  {RNAM} has fill {FIL:F1} < total space {TSP:F1}; flood control / no carryover answered {(FLD ? "Y" : "N")}");
                zeroCarry = FLD;
            }
            double TCR, WAT;
            int J;
            // labels 23 / 24 (and the Jackson Lake Twin Falls last-to-fill pass, which may return to 23)
            while (true)
            {
                if (zeroCarry)
                {
                    for (int KC = K; ; KC++)
                    {
                        for (int i = 1; i <= JE; i++) CRYO[i, KC] = 0.0;
                        CTOTC[KC] = 0.0;
                        if (KC != 2) break;
                    }
                }
                TCR = K == 2 ? CTOTC[2] + CTOTC[3] : CTOTC[K];
                CNSTO[K] = FIL - TCR;
                WAT = CNSTO[K];
                if (WAT <= -0.5) log?.AppendLine($"  {RNAM} has total carryover {TCR:F1} > total fill {FIL:F1}");
                J = 0;
                if (K == 1 && IJKSN == 0 && FIL != TSP && !FLD)
                {
                    IJKSN = 1;
                    TJNSTFSP = SPAC[JNSTF, 1] + SPLF[JNSTF, 1];
                    TJSSTFSP = SPAC[JSSTF, 1] + SPLF[JSSTF, 1];
                    SPAC[JNSTF, 1] = 0.0; SPAC[JSSTF, 1] = 0.0;
                    TJTFSP = TJNSTFSP + TJSSTFSP;
                    TJNSTFCO = CRYO[JNSTF, 1]; TJSSTFCO = CRYO[JSSTF, 1];
                    double TJTFCO = TJNSTFCO + TJSSTFCO;
                    CRYO[JNSTF, 1] = 0.0; CRYO[JSSTF, 1] = 0.0;
                    TSP = TSP + TLFSPC[1] - TJTFSP;
                    FIL -= TJTFCO;
                    if (FIL >= TSP) { JKTFNSTO = FIL - TSP; FIL = TSP; zeroCarry = true; continue; }
                    JKTFNSTO = 0.0;
                }
                break;
            }

            // label 6: distribute WAT in passes until less than 0.07 AF is left
            while (true)
            {
                double TNSTOR = 0.0;
                if (++J > 5000) throw new InvalidOperationException($"runaway loop allocating {RNAM} storage");
                if (!FLD)
                {
                    if (K == 2 || K == 4) TSP = 1200000.0;
                    else if (K == 9 || K == 10) TSP = 1672590.0;
                    else if (K < 12) TSP = TSPAC[K] + TLFSPC[K];
                }
                int KS = K;
                for (int i = 1; i <= JE; i++)
                {
                    double SPC = SPAC[i, KS];
                    if (!FLD)
                    {
                        if (KS == 2 || KS == 4) SPC = SPAC[i, 2] + SPAC[i, 4] + SPLF[i, 2] + SPLF[i, 4];
                        else if (KS == 9 || KS == 10) SPC = SPAC[i, 9] + SPAC[i, 10] + SPLF[i, 9] + SPLF[i, 10];
                        else if (KS < 12) SPC += SPLF[i, KS];
                    }
                    NSTO[i, KS] = SPC / TSP * WAT + NSTO[i, KS];
                    STOR[i, KS] = NSTO[i, KS] + CRYO[i, KS];
                    if (STOR[i, KS] > SPAC[i, KS]) { STOR[i, KS] = SPAC[i, KS]; NSTO[i, KS] = STOR[i, KS] - CRYO[i, KS]; }
                    TNSTOR += NSTO[i, KS];
                }
                if (KS == 2)
                {
                    KS = 3;
                    double SPC = TSPAC[3];
                    if (!FLD) SPC = SPAC[IPALU, 4] + SPAC[IPALU, 12] + TSPAC[KS];
                    PUNSTO = SPC / TSP * WAT + PUNSTO;
                    PUTSTO = PUNSTO + CTOTC[KS];
                    if (PUTSTO > TSPAC[KS]) { PUTSTO = TSPAC[KS]; PUNSTO = PUTSTO - CTOTC[KS]; }
                    TNSTOR += PUNSTO;
                }
                WAT = CNSTO[K] - TNSTOR;
                if (WAT <= 0.07) break;
            }
            // Jackson Lake: the Twin Falls canals' space fills last
            if (K == 1 && IJKSN == 1)
            {
                J = 0;
                WAT = JKTFNSTO;
                SPAC[JNSTF, 1] = TJNSTFSP; SPAC[JSSTF, 1] = TJSSTFSP;
                CRYO[JNSTF, 1] = TJNSTFCO; CRYO[JSSTF, 1] = TJSSTFCO;
                while (true)
                {
                    double TNSTOR = 0.0;
                    if (++J > 5000) throw new InvalidOperationException("runaway loop allocating Twin Falls Jackson Lake storage");
                    for (int i = JNSTF; i <= JSSTF; i++)
                    {
                        NSTO[i, 1] = SPAC[i, 1] / TJTFSP * WAT + NSTO[i, 1];
                        STOR[i, 1] = NSTO[i, 1] + CRYO[i, 1];
                        if (STOR[i, 1] > SPAC[i, 1]) { STOR[i, 1] = SPAC[i, 1]; NSTO[i, 1] = STOR[i, 1] - CRYO[i, 1]; }
                        TNSTOR += NSTO[i, 1];
                    }
                    WAT = JKTFNSTO - TNSTOR;
                    if (WAT <= 0.1) break;
                }
            }
        }

        // ---- USEIN.DAT (I8,15X,4F10.0): use, adjustment, rental bank supply, return from rental pool; apply percent available
        var us = Lines("USEIN.DAT");
        var USED = new double[JE + 1]; var ADJU = new double[JE + 1]; var RFWB = new double[JE + 1];
        for (int i = 1; i <= JE; i++)
        {
            string ln = us[i - 1];
            if (int.Parse(ln.AsSpan(0, 8)) != ID[i]) throw new InvalidDataException($"USEIN line {i}: {ln[..8]} != SPACEIN {ID[i]}");
            USED[i] = F(ln, 23, 10, 0); ADJU[i] = F(ln, 33, 10, 0); double bank = F(ln, 43, 10, 0); RFWB[i] = F(ln, 53, 10, 0);
            STOR[i, 15] = bank;
            for (int k = 1; k <= 13; k++) STOR[i, k] *= PAVAIL[k >= 3 ? k - 1 : k];
        }
        // PART 2 TABLE: total allocation and total supply
        for (int i = 1; i <= JE; i++)
        {
            STOR[i, 14] = 0.0;
            for (int k = 1; k <= 13; k++) STOR[i, 14] += STOR[i, k];
            STOR[i, 16] = STOR[i, 14] + STOR[i, 15];
        }
        var result = new SnkstoResult { JE = JE, JEN = JEN, ID = ID, Name = UNAME, Space = SPACE, Fill = FILL, Evap = EVAP, Yield = YIELD, Alloc = (double[,])STOR.Clone() };

        // ---- season accounts (tables 21+)
        int JM = 0;
        for (int i = 1; i <= JE; i++) if (ID[i] == 99999950) { STOR[i, 14] += YIELD[13]; JM = i; }
        var EXCS = new double[JE + 1]; var TCRYO = new double[JE + 1]; var WBRV = new double[JE + 1]; var BALN = new double[JE + 1];
        for (int i = 1; i <= JE; i++)
        {
            BALN[i] = STOR[i, 15] - USED[i];
            if (BALN[i] > 0.0) { WBRV[i] = BALN[i]; BALN[i] = STOR[i, 14]; }
            else BALN[i] += STOR[i, 14];
            BALN[i] += RFWB[i];
            if (!(ADJU[i] >= 0.0 || WBRV[i] <= 0.0 || ID[i] < 90000000))
            {
                double add = WBRV[i];
                WBRV[i] += ADJU[i];
                if (WBRV[i] < 0.0) WBRV[i] = 0.0;
                add -= WBRV[i];
                BALN[i] += add;
            }
            TCRYO[i] = BALN[i] + ADJU[i];
            if (TCRYO[i] >= 0.0)
            {
                if (TCRYO[i] - STOR[i, 14] > 0.5) log?.AppendLine($"  WARNING! {ID[i]} carryover {TCRYO[i]:F1} greater than total allocation of {STOR[i, 14]:F1}");
                continue;
            }
            EXCS[i] = -TCRYO[i];
            TCRYO[i] = 0.0;
        }

        // ---- carryover by reservoir: net use DIFF taken out of last-to-fill first, then each account in IOR order
        var RDIFF = new double[JE + 1];
        for (int i = 1; i <= JE; i++) RDIFF[i] = STOR[i, 14] - TCRYO[i];
        for (int lo = 1; lo <= 12; lo++)
        {
            int IO = IOR[lo];
            for (int i = 1; i <= JE; i++)
            {
                STLF[i, IO] *= IO >= 3 ? PAVAIL[IO - 1] : PAVAIL[IO];
                double df = RDIFF[i];
                if (df <= 0.0) continue;
                double stlfTmp = STLF[i, IO];
                STLF[i, IO] -= df;
                if (STLF[i, IO] >= 0.0) { RDIFF[i] -= df; STOR[i, 12] -= df; }
                else
                {
                    RDIFF[i] = -STLF[i, IO];
                    STLF[i, IO] = 0.0;
                    if (stlfTmp < STOR[i, 12]) STOR[i, 12] -= stlfTmp; else STOR[i, 12] = 0.0;
                }
            }
            for (int i = 1; i <= JE; i++)
            {
                double df = RDIFF[i];
                if (df <= 0.0) continue;
                STOR[i, IO] -= df;
                if (STOR[i, IO] >= 0.0) RDIFF[i] -= df;
                else { RDIFF[i] = -STOR[i, IO]; STOR[i, IO] = 0.0; }
            }
        }
        var carry = new double[JE + 1, 14];
        for (int i = 1; i <= JE; i++) for (int k = 1; k <= 13; k++) carry[i, k] = STOR[i, k];
        result.Carry = carry; result.Used = USED; result.Wbrv = WBRV; result.Rfwb = RFWB; result.Baln = BALN; result.Adju = ADJU; result.Excs = EXCS; result.Tcryo = TCRYO;
        return result;
    }

    // ---------------------------------------------------------------- validation against the archived report and files

    /// <summary>Parses an SNKSTO report: PART 2 total supply STOR(16) per user, the stored-water account tables (9 columns) and the
    /// carryover-by-user tables (carryover then 13 accounts).</summary>
    public static (Dictionary<int, double> Supply, Dictionary<int, double[]> Accounts, Dictionary<int, double[]> Carry) ParseReport(string path)
    {
        var supply = new Dictionary<int, double>(); var accounts = new Dictionary<int, double[]>(); var carry = new Dictionary<int, double[]>();
        string section = "";
        foreach (var raw in File.ReadAllText(path, Encoding.Latin1).Replace("\r", "").Replace("\f", "\n").Split('\n'))
        {
            string ln = raw.TrimEnd();
            if (Regex.IsMatch(ln, @"^\s+PART\s+2(\s|$)")) { section = "P2"; continue; }
            if (Regex.IsMatch(ln, @"^\s+PART\s+1(\s|$)")) { section = "P1"; continue; }
            if (ln.Contains("STORED WATER ACCOUNTS -")) { section = "T"; continue; }
            if (ln.Contains("CARRYOVER STORAGE BY USER")) { section = "C"; continue; }
            var m = Regex.Match(ln, @"^\s{0,4}(\d{8}) ");
            if (!m.Success) continue;
            int id = int.Parse(m.Groups[1].Value);
            int at = m.Index + m.Length + 14; // past the 14-character name
            try
            {
                if (section == "P2") supply[id] = double.Parse(ln.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1], CultureInfo.InvariantCulture);
                else if (section == "T") accounts[id] = Enumerable.Range(0, 9).Select(k => F(ln, at + 11 * k, 11)).ToArray();
                else if (section == "C") carry[id] = new[] { F(ln, at, 9) }.Concat(Enumerable.Range(0, 13).Select(k => F(ln, at + 9 + 8 * k, 8))).ToArray();
            }
            catch (FormatException) { }
        }
        return (supply, accounts, carry);
    }

    /// <summary>Compares the port with the report (and, when given, an archived SNKCAN.IND and carryover file SNK09.CRY).</summary>
    public static string Compare(SnkstoResult r, string reportPath, string? snkcanPath = null, string? cryPath = null)
    {
        var sb = new StringBuilder();
        var (supply, accounts, carry) = ParseReport(reportPath);
        int n1 = 0, ok1 = 0, n2 = 0, ok2 = 0, n3 = 0, ok3 = 0;
        var bad = new List<string>();
        string[] cols = { "allocated", "supply", "used", "to pool", "from pool", "balance", "adjust", "excess", "carryover" };
        for (int i = 1; i <= r.JE; i++)
        {
            int id = r.ID[i];
            if (supply.TryGetValue(id, out double s))
            {
                n1++;
                if (Math.Abs(r.Alloc[i, 16] - s) <= 0.15) ok1++; else bad.Add($"{id} {r.Name[i],-14} supply: report {s:F1}, port {r.Alloc[i, 16]:F1}");
            }
            if (accounts.TryGetValue(id, out var a))
            {
                n2++;
                double[] p = { r.Alloc[i, 14] + (r.ID[i] == 99999950 ? r.Yield[13] : 0.0), r.Alloc[i, 15], r.Used[i], r.Wbrv[i], r.Rfwb[i], r.Baln[i], r.Adju[i], r.Excs[i], r.Tcryo[i] };
                var diff = Enumerable.Range(0, 9).Where(k => Math.Abs(p[k] - a[k]) > 0.15).ToList();
                if (diff.Count == 0) ok2++; else bad.Add($"{id} {r.Name[i],-14} accounts: " + string.Join(", ", diff.Select(k => $"{cols[k]} report {a[k]:F1} port {p[k]:F1}")));
            }
            if (carry.TryGetValue(id, out var c))
            {
                n3++;
                var diff = Enumerable.Range(1, 13).Where(k => Math.Abs(r.Carry[i, k] - c[k]) > 0.15).ToList();
                if (diff.Count == 0) ok3++; else bad.Add($"{id} {r.Name[i],-14} carryover: " + string.Join(", ", diff.Select(k => $"acct {k} report {c[k]:F1} port {r.Carry[i, k]:F1}")));
            }
        }
        sb.AppendLine($"  reservoirs: yield {string.Join(", ", Enumerable.Range(1, 13).Where(k => r.Fill[k] > 0).Select(k => $"{k}:{r.Yield[k]:F1}"))}");
        sb.AppendLine($"  report PART 2 total supply by user:   {ok1} of {n1} match within 0.1 AF");
        sb.AppendLine($"  report stored water account tables:   {ok2} of {n2} users match in all 9 columns");
        sb.AppendLine($"  report carryover by user and account: {ok3} of {n3} match");
        if (snkcanPath is not null && File.Exists(snkcanPath))
        {
            var lines = File.ReadAllLines(snkcanPath).Where(l => l.Length >= 28).ToList();
            var byId = Enumerable.Range(1, r.JE).GroupBy(i => r.ID[i]).ToDictionary(g => g.Key, g => g.First());
            int ok = lines.Count(l => byId.TryGetValue(int.Parse(l[..8]), out int i) && Math.Abs(r.Alloc[i, 16] - F(l, 18, 10)) <= 0.15);
            sb.AppendLine($"  {Path.GetFileName(snkcanPath)} (allocation read by SNKWRA): {ok} of {lines.Count} match");
        }
        if (cryPath is not null && File.Exists(cryPath))
        {
            var lines = File.ReadAllLines(cryPath).Where(l => l.Length >= 23).ToList();
            var byId = Enumerable.Range(1, r.JE).GroupBy(i => r.ID[i]).ToDictionary(g => g.Key, g => g.First());
            int ok = lines.Count(l => byId.TryGetValue(int.Parse(l[..8]), out int i) && Enumerable.Range(1, 13).All(k => Math.Abs(r.Carry[i, k] - F(l, 23 + 8 * (k - 1), 8)) <= 0.15));
            sb.AppendLine($"  {Path.GetFileName(cryPath)} (carryover file): {ok} of {lines.Count} users match in all 13 accounts");
        }
        foreach (var b in bad.Take(25)) sb.AppendLine("    " + b);
        if (bad.Count > 25) sb.AppendLine($"    ... {bad.Count - 25} more");
        return sb.ToString();
    }
}
