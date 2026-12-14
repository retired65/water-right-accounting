using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Idwr.WaterAccounting.Core;

/// <summary>One user's rows from a BOISTO storage report (Tables 2–5). Arrays hold the numeric columns in report order.</summary>
public sealed class BoistoUserRows
{
    public int StationId { get; init; }
    public string Name { get; set; } = "";
    public double[] Space = Array.Empty<double>();      // Table 2: tier spaces..., total
    public double[] Accounts = Array.Empty<double>();   // Table 3 part 1: Arrowrock sto, Anderson carry/new/sto, Lucky Peak carry/new/sto
    public double[] LastFill = Array.Empty<double>();   // Table 3 part 2: Anderson LF carry/new/sto, Lucky Peak LF carry/new/sto, total carry/new/sto
    public double[] Net = Array.Empty<double>();        // Table 4: Arrowrock, Anderson, Lucky Peak, subtotal, transfers, rental pool, total, [after loss]
    public double[] Oct31 = Array.Empty<double>();      // Table 5: init, used, balance, ...
    public HashSet<string> Footnotes { get; } = new();
}

/// <summary>A parsed BOISTO storage report: Table 1 per tier (space, fill, evaporation), the per-user rows, and the footnote texts.</summary>
public sealed class BoistoReport
{
    public int Year { get; init; }
    public string Source { get; init; } = "";
    public Dictionary<int, (double Space, double Fill, double Evap)> Reservoirs { get; } = new();
    public SortedDictionary<int, BoistoUserRows> Users { get; } = new();
    public bool HasAfterLossColumn { get; set; }
    public Dictionary<string, string> FootnoteText { get; } = new();
}

public record BoistoReplayCheck(string Check, int StationId, string Name, double Legacy, double Replayed, string Footnotes);

public record BoistoReplayResult(int Year, string Source, int Users, Dictionary<string, (int Compared, int Matched)> Summary, List<BoistoReplayCheck> Mismatches, double LossFactor, Dictionary<string, string> FootnoteText);

/// <summary>
/// Storage-accounting replay: recomputes the BOISTO steps from a year's published storage report and compares each step with the
/// published result. (1) new fill per user = the reservoir's fill above carryover, distributed pro rata by space with caps (Table 3);
/// (2) reservoir evaporation yield per tier (Table 1 -> Table 4 reservoir columns); (3) subtotal + transfers + rental pool and the
/// operational loss with its exempt accounts (Table 4); (4) Oct 31 balance = initial storage - use (Table 5). Works on legacy STORPT
/// files (WY2001-2011) and on the text of the original IDWR PDF storage reports (WY2015+, "&lt;yr&gt;-boise-storage-report.pdf.txt").
/// </summary>
public static partial class LegacyBoistoReplay
{
    private const double Tolerance = 0.25;

    [GeneratedRegex(@"^\s*TABLE\s+(\d+)(?:\.(\d+))?\s*(\(CONTINUED\))?")] // case-sensitive: footnote text says "Table 5.2: ..."
    private static partial Regex TableHeaderRegex();

    [GeneratedRegex(@"^\s*(\d{8})\s+(.*)$")]
    private static partial Regex StationRowRegex();

    // A report value: optional sign, digits, one decimal; extra digits glued on are footnote markers (PDF text: "780.11" = 780.1, note 1).
    [GeneratedRegex(@"(?<![\w.])(-?\d+\.\d)(\d*)\*?(?![\w.])")]
    private static partial Regex ValueRegex();

    [GeneratedRegex(@"^\s*(\d{1,2})\s*([A-Z][^:]{2,60}):\s*(.+)$")]
    private static partial Regex FootnoteRegex();

    public static BoistoReport? Load(string dataDir, int year)
    {
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        string? pdfText = Directory.Exists(yf) ? Directory.EnumerateFiles(yf, "*-boise-storage-report.pdf.txt").FirstOrDefault() : null;
        string? content = pdfText is not null ? File.ReadAllText(pdfText) : LegacySpaceholderLoader.FindStorageReportContent(dataDir, year);
        return string.IsNullOrEmpty(content) ? null : Parse(content, year, pdfText is not null ? Path.GetFileName(pdfText) : "STORPT");
    }

    public static BoistoReport Parse(string content, int year, string source)
    {
        var rep = new BoistoReport { Year = year, Source = source };
        string table = "";
        BoistoUserRows? last = null;
        string lastTable = "";
        var footnoteLines = new List<string>();
        bool inFootnotes = false;
        string? pendingFootnote = null;

        foreach (var raw in content.Split('\n'))
        {
            string line = raw.TrimEnd('\r', '\f');
            if (Regex.IsMatch(line, @"^\s*\d+\s+\d+\s*$") || line.Trim().Length == 0) continue; // PDF line-number noise

            var th = TableHeaderRegex().Match(line);
            if (th.Success)
            {
                int n = int.Parse(th.Groups[1].Value);
                bool second = th.Groups[3].Success || th.Groups[2].Value == "2";
                table = n == 3 && second ? "3b" : n.ToString(CultureInfo.InvariantCulture);
                if (n == 4 && line.Contains("AFTER LOSS", StringComparison.OrdinalIgnoreCase)) rep.HasAfterLossColumn = true;
                last = null; inFootnotes = false;
                continue;
            }
            if (table == "4" && line.Contains("AFTER LOSS", StringComparison.OrdinalIgnoreCase)) rep.HasAfterLossColumn = true;

            // Footnotes (PDF reports, usually after Table 4 or 6): "1Trinity Springs Carryover: 780.8 AF ... = 780.1 AF". A footnote
            // number can sit alone on its line with the text on the next ("2" / " Table 5.2: ..." in WY2024); text continues until the
            // next table row or header.
            if (!StationRowRegex().IsMatch(line))
            {
                if (Regex.IsMatch(line, @"^\s*\d{1,2}\s*$")) { pendingFootnote = line.Trim(); continue; }
                bool ownNumber = Regex.IsMatch(line, @"^\s*\d");
                var fm = FootnoteRegex().Match(pendingFootnote is null || ownNumber ? line : pendingFootnote + line.TrimStart());
                pendingFootnote = null;
                if (fm.Success) { inFootnotes = true; footnoteLines.Add($"{fm.Groups[1].Value}|{fm.Groups[2].Value.Trim()}: {fm.Groups[3].Value.Trim()}"); continue; }
                if (inFootnotes && !ValueRegex().IsMatch(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "")) { footnoteLines[^1] += " " + line.Trim(); continue; }
            }
            else { inFootnotes = false; pendingFootnote = null; }

            if (table == "1")
            {
                string t = Regex.Replace(line.Trim(), @"\s+", " ").ToUpperInvariant();
                var nums = ValueRegex().Matches(t).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
                int tier = t.StartsWith("ARROWROCK LTF") || t.StartsWith("ARROWROCK LST") ? 6
                         : t.StartsWith("ANDERSON LST FIL") || t.StartsWith("ANDERSON RANCH LTF") || t.StartsWith("ANDERSON LTF") ? 4
                         : t.StartsWith("LUCKY PEAK LST FIL") || t.StartsWith("LUCKY PEAK LTF") ? 5
                         : t.StartsWith("ARROWROCK") ? 1 : t.StartsWith("ANDERSON RANCH") ? 2 : t.StartsWith("LUCKY PEAK") ? 3 : 0;
                // SPACE FILL EVAPORATION YIELD; the WY2022 PDF text drops the FILL column out of the rows (rows read SPACE EVAP YIELD),
                // so rebuild FILL = YIELD + EVAPORATION when only three values are present.
                if (tier > 0 && nums.Count >= 4) rep.Reservoirs[tier] = (nums[0], nums[1], nums[2]);
                else if (tier > 0 && nums.Count == 3) rep.Reservoirs[tier] = (nums[0], nums[2] + nums[1], nums[1]);
                continue;
            }

            if (table is not ("2" or "3" or "3b" or "4" or "5")) continue;
            var sm = StationRowRegex().Match(line);
            string rest;
            BoistoUserRows? user;
            if (sm.Success)
            {
                int stn = int.Parse(sm.Groups[1].Value);
                rest = sm.Groups[2].Value;
                if (!rep.Users.TryGetValue(stn, out user)) rep.Users[stn] = user = new BoistoUserRows { StationId = stn };
                var firstVal = ValueRegex().Match(rest);
                string name = (firstVal.Success ? rest[..firstVal.Index] : rest).Trim();
                if (user.Name.Length == 0 && name.Length > 0) user.Name = Regex.Replace(name, @"\s+", " ");
                if (firstVal.Success) rest = rest[firstVal.Index..]; else rest = "";
                last = user; lastTable = table;
            }
            else if (last is not null && lastTable == table && ValueRegex().IsMatch(line) && !Regex.IsMatch(line, @"[A-Za-z]{3,}"))
            {
                user = last; rest = line; // wrapped continuation of the previous row
            }
            else continue;

            var vals = new List<double>();
            foreach (Match m in ValueRegex().Matches(rest))
            {
                vals.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                if (m.Groups[2].Value.Length > 0) user.Footnotes.Add(m.Groups[2].Value);
            }
            double[] Append(double[] a) => a.Concat(vals).ToArray();
            switch (table)
            {
                case "2": user.Space = Append(user.Space); break;
                case "3": user.Accounts = Append(user.Accounts); break;
                case "3b": user.LastFill = Append(user.LastFill); break;
                case "4": user.Net = Append(user.Net); break;
                case "5": user.Oct31 = Append(user.Oct31); break;
            }
        }
        foreach (var fl in footnoteLines) { var p = fl.Split('|', 2); rep.FootnoteText[p[0]] = p[1]; }
        return rep;
    }

    public static BoistoReplayResult Replay(BoistoReport rep)
    {
        var summary = new Dictionary<string, (int Compared, int Matched)>();
        var mism = new List<BoistoReplayCheck>();
        void Check(string check, BoistoUserRows u, double legacy, double replayed)
        {
            var s = summary.GetValueOrDefault(check);
            bool ok = Math.Abs(legacy - replayed) <= Tolerance + 1e-4 * Math.Abs(legacy);
            summary[check] = (s.Compared + 1, s.Matched + (ok ? 1 : 0));
            if (!ok) mism.Add(new BoistoReplayCheck(check, u.StationId, u.Name, legacy, replayed, string.Join(",", u.Footnotes.Order())));
        }
        // Real users only: the reservoir rows (e.g. 13190000SANDERSON) and TOTAL lines carry no Table 2 space.
        var users = rep.Users.Values.Where(u => u.Space.Length >= 2).ToList();

        // (1) Fill distribution (BOISTO.FOR "COMPUTE NEW FILL TO EACH RESERVOIR"): WAT = FILL - total carryover is shared over every user
        // pro rata by space (STOR/CTOT), anything above a user's space is handed back and shared again until < 0.01 AF; WAT may be
        // negative (carryover shrinks pro rata by space). If a reservoir did not fill, the watermaster answers interactively whether that
        // was due to flood control: for Anderson "yes" zeroes its carryover; for Lucky Peak "yes" removes 60,000 AF from USBR's space and
        // the tier total, allocates the fill without it, adds any fill in that last 60,000 (FILLLPL) back to USBR, and zeroes Lucky Peak
        // carryover when none of it filled. Both answers are replayed and the better-matching one is reported. Compared on tier storage.
        (int Tier, int SpaceIdx, Func<BoistoUserRows, (double Carry, double Storage)?> Get)[] tiers =
        {
            (2, 1, u => u.Accounts.Length >= 4 ? (u.Accounts[1], u.Accounts[3]) : null),
            (3, 2, u => u.Accounts.Length >= 7 ? (u.Accounts[4], u.Accounts[6]) : null),
            (4, 3, u => u.LastFill.Length >= 3 ? (u.LastFill[0], u.LastFill[2]) : null),
            (5, 4, u => u.LastFill.Length >= 6 ? (u.LastFill[3], u.LastFill[5]) : null),
        };
        foreach (var (tier, spaceIdx, get) in tiers)
        {
            if (!rep.Reservoirs.TryGetValue(tier, out var res)) continue;
            var rows = users.Where(u => u.Space.Length > spaceIdx + 1 && get(u) is not null)
                .Select(u => (u, Space: u.Space[spaceIdx], Carry: get(u)!.Value.Carry, Storage: get(u)!.Value.Storage)).ToList();
            if (rows.Sum(r => r.Space) <= 0) continue;
            bool didNotFill = res.Space - res.Fill > 0.01;
            var variants = new List<(string Label, Dictionary<int, double> Totr)> { ("", BoistoAllocate(rows.Select(r => (r.u.StationId, r.Space, r.Carry)).ToList(), res.Fill)) };
            if (didNotFill && tier == 2)
                variants.Add((" (flood control: carryover zeroed)", BoistoAllocate(rows.Select(r => (r.u.StationId, r.Space, 0.0)).ToList(), res.Fill)));
            if (didNotFill && tier == 3 && rows.Any(r => r.u.StationId == 13201991))
            {
                var adj = rows.Select(r => (r.u.StationId, Space: r.u.StationId == 13201991 ? r.Space - 60000.0 : r.Space, r.Carry)).ToList();
                double ctot = adj.Sum(r => r.Space);
                double filllpl = Math.Max(0.0, res.Fill - ctot);
                var carry = filllpl == 0.0 ? adj.Select(r => (r.StationId, r.Space, Carry: 0.0)).ToList() : adj;
                var totr = BoistoAllocate(carry, res.Fill - filllpl);
                totr[13201991] = totr.GetValueOrDefault(13201991) + filllpl;
                variants.Add((filllpl == 0.0 ? " (flood control: last 60,000 empty, carryover zeroed)" : " (flood control: last 60,000 to USBR)", totr));
            }
            var best = variants.OrderBy(v => rows.Sum(r => Math.Abs(v.Totr.GetValueOrDefault(r.u.StationId) - r.Storage))).First();
            foreach (var r in rows) Check($"1 fill T{tier}{best.Label}", r.u, r.Storage, best.Totr.GetValueOrDefault(r.u.StationId));
        }

        // (2) Evaporation: tier storage x (fill - evap) / fill, combined into the Table 4 reservoir columns.
        double Yield(int tier) => rep.Reservoirs.TryGetValue(tier, out var r) && r.Fill > 0 ? (r.Fill - r.Evap) / r.Fill : 1.0;
        foreach (var u in users.Where(u => u.Net.Length >= 3 && u.Accounts.Length >= 7))
        {
            double alf = u.LastFill.Length >= 3 ? u.LastFill[2] : 0, lpf = u.LastFill.Length >= 6 ? u.LastFill[5] : 0;
            Check("2 evap Arrowrock", u, u.Net[0], u.Accounts[0] * Yield(1));
            Check("2 evap Anderson", u, u.Net[1], u.Accounts[3] * Yield(2) + alf * Yield(4));
            Check("2 evap Lucky Peak", u, u.Net[2], u.Accounts[6] * Yield(3) + lpf * Yield(5));
        }

        // (3) Transfers and operational loss: total = subtotal + transfers + rental pool; after loss = total x factor unless exempt.
        int totalIdx = rep.HasAfterLossColumn ? 6 : 6;
        var withTotal = users.Where(u => u.Net.Length >= 7).ToList();
        foreach (var u in withTotal) Check("3 total", u, u.Net[totalIdx], u.Net[3] + u.Net[4] + u.Net[5]);
        double factor = 1.0;
        if (rep.HasAfterLossColumn)
        {
            var ratios = withTotal.Where(u => u.Net.Length >= 8 && u.Net[6] > 1000 && u.Net[7] / u.Net[6] is > 0.8 and < 0.99999).Select(u => u.Net[7] / u.Net[6]).ToList();
            factor = ratios.Count == 0 ? 1.0 : ratios.GroupBy(r => Math.Round(r, 4)).OrderByDescending(g => g.Count()).First().Average();
            foreach (var u in withTotal.Where(u => u.Net.Length >= 8))
                Check("3 operational loss", u, u.Net[7], LossExempt(u.StationId) ? u.Net[6] : u.Net[6] * factor);
        }

        // (4) Oct 31: initial storage = net allotment; balance = initial - used.
        foreach (var u in users.Where(u => u.Oct31.Length >= 3))
        {
            if (u.Net.Length >= 7) Check("4 initial = net", u, u.Oct31[0], rep.HasAfterLossColumn && u.Net.Length >= 8 ? u.Net[7] : u.Net[6]);
            Check("4 balance = init - used", u, u.Oct31[2], u.Oct31[0] - u.Oct31[1]);
        }
        return new BoistoReplayResult(rep.Year, rep.Source, users.Count, summary, mism, factor, rep.FootnoteText);
    }

    /// <summary>BOISTO.FOR allocation loop: NSTO += STOR/CTOT * WAT for every user; TOTR = NSTO + CRYO capped at STOR, the excess
    /// becoming the next WAT, until the excess is below 0.01 AF. Returns TOTR (carryover + new fill) per station.</summary>
    private static Dictionary<int, double> BoistoAllocate(List<(int Stn, double Space, double Carry)> users, double fill)
    {
        double ctot = users.Sum(u => u.Space);
        var nsto = users.ToDictionary(u => u.Stn, _ => 0.0);
        var totr = users.ToDictionary(u => u.Stn, u => u.Carry);
        double wat = fill - users.Sum(u => u.Carry);
        for (int pass = 0; pass < 2500 && ctot > 0.001; pass++)
        {
            double excess = 0.0;
            foreach (var u in users)
            {
                nsto[u.Stn] += u.Space / ctot * wat;
                totr[u.Stn] = nsto[u.Stn] + u.Carry;
                if (totr[u.Stn] <= u.Space) continue;
                excess += totr[u.Stn] - u.Space;
                totr[u.Stn] = u.Space;
                nsto[u.Stn] = u.Space - u.Carry;
            }
            wat = excess;
            if (excess <= 0.01) break;
        }
        return totr;
    }

    /// <summary>BOISTO RRTOT = RTOT exemptions (instream, Anderson Dam power, uncontracted, water bank, flow augmentation, flood release).</summary>
    private static bool LossExempt(int stn) => stn is 13201990 or 13201991 or 99999050 or 99999080 or 99999090 or 99999950 or 99999200 or 99999300;

    /// <summary>One diversion's season-end values from the daily accounting report (AF for USED/RMNG). Glued = a fused token was split.</summary>
    public record WraDiversionEnd(int Index, string Name, double Used, double Remaining, bool Glued);

    /// <summary>
    /// Reads the last daily page (Oct 31) of the WY water-right accounting report text ("&lt;yr&gt;-boise-wr-accounting-report.pdf.txt"):
    /// the diversion block has 30 lines "L  L NAME DIVN STOR USED RMNG  L+N NAME ...  L+2N NAME ...  L" (N = rows per column). The PDF text sometimes fuses
    /// two fixed-width fields ("0 0364950" = STOR 0, USED 364950; "4684-4684"); a fused token is split only at a leading zero or an
    /// internal minus sign. Rows where the split is ambiguous are left out (Ambiguous lists them).
    /// </summary>
    public static (List<WraDiversionEnd> Rows, List<string> Ambiguous)? LoadWraSeasonEnd(string dataDir, int year)
    {
        string yf = Path.Combine(dataDir, year.ToString("D4"));
        string? path = Directory.Exists(yf) ? Directory.EnumerateFiles(yf, "*-boise-wr-accounting-report.pdf.txt").FirstOrDefault() : null;
        if (path is null) return null;
        var lines = File.ReadAllLines(path);
        int start = Array.FindLastIndex(lines, l => l.Contains("FLOW ACCOUNTING"));
        int block = Array.FindIndex(lines, Math.Max(start, 0), l => l.Contains("DIVERSION DIVN STOR"));
        if (block < 0) return null;
        var rows = new List<WraDiversionEnd>();
        var ambiguous = new List<string>();
        // Rows per column: the block's last numbered line (30 through WY2021, about 40 from WY2022 as diversions were added).
        int end = Array.FindIndex(lines, block + 1, l => l.Contains("NOTES:") || l.Contains("FLOW ACCOUNTING"));
        if (end < 0) end = lines.Length;
        int perCol = lines[(block + 1)..end].Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(t => t.Length > 3 && t[0] == t[1] && t[^1] == t[0] && int.TryParse(t[0], out _)).Select(t => int.Parse(t[0])).DefaultIfEmpty(30).Max();
        for (int i = block + 1; i < end; i++)
        {
            var tok = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tok.Count < 4 || !int.TryParse(tok[0], out int L) || tok[1] != tok[0] || tok[^1] != tok[0]) continue;
            tok = tok.GetRange(1, tok.Count - 2);
            // Entry boundaries: the tokens equal to L, L+30, L+60 that follow a numeric token (or begin the line).
            var starts = new List<int> { 0 };
            for (int k = 1; k < tok.Count; k++)
                foreach (int want in new[] { L + perCol, L + 2 * perCol })
                    if (tok[k] == want.ToString(CultureInfo.InvariantCulture) && starts.Count == (want - L) / perCol && Regex.IsMatch(tok[k - 1], @"^-?\d+$")
                        && k + 1 < tok.Count && !Regex.IsMatch(tok[k + 1], @"^-?\d+$"))
                        starts.Add(k);
            for (int e = 0; e < starts.Count; e++)
            {
                var ent = tok.GetRange(starts[e], (e + 1 < starts.Count ? starts[e + 1] : tok.Count) - starts[e]);
                int idx = int.Parse(ent[0]);
                int firstNum = ent.Count;
                while (firstNum > 1 && Regex.IsMatch(ent[firstNum - 1], @"^-?\d+(-\d+)?$")) firstNum--;
                var nums = ent.Skip(firstNum).ToList();
                var nameToks = ent.GetRange(1, firstNum - 1);
                while (nums.Count > 4) { nameToks.Add(nums[0]); nums.RemoveAt(0); } // names ending in a digit ("BID No 1")
                string name = string.Join(' ', nameToks);
                bool glued = false;
                if (nums.Count == 3)
                {
                    int g = nums.FindIndex(t => t.IndexOf('-', 1) > 0);
                    if (g >= 0) { int p = nums[g].IndexOf('-', 1); nums.Insert(g + 1, nums[g][p..]); nums[g] = nums[g][..p]; glued = true; }
                    else
                    {
                        var cand = Enumerable.Range(0, 3).Where(j => nums[j].Length > 1 && nums[j][0] == '0').ToList();
                        if (cand.Count == 1) { int j = cand[0]; nums.Insert(j + 1, nums[j][1..]); nums[j] = "0"; glued = true; }
                    }
                }
                if (nums.Count != 4) { ambiguous.Add($"{idx} {name}: {string.Join(' ', ent.Skip(firstNum))}"); continue; }
                rows.Add(new WraDiversionEnd(idx, name, double.Parse(nums[2], CultureInfo.InvariantCulture), double.Parse(nums[3], CultureInfo.InvariantCulture), glued));
            }
        }
        return (rows, ambiguous);
    }

    private static string NormName(string s) => Regex.Replace(Regex.Replace(s.ToUpperInvariant(), @"\(\d+\)", ""), @"[^A-Z0-9]", "");

    /// <summary>
    /// Storage use per user: Table 5 STORAGE USED vs the daily report's season-end USED. Each daily-report diversion is resolved to a
    /// station through the year's .DPL names (16-character names), else by a unique name match to a storage user (the daily report
    /// truncates names, so a shared prefix of at least 6 characters, or the whole name, counts). Stations in <paramref name="rollups"/>
    /// are added to their parent (Penitentiary -> New York, Caldwell Highline -> Phyllis, ...) before comparing.
    /// </summary>
    public static string CompareUseWithWra(BoistoReport rep, string dataDir, IReadOnlyDictionary<string, int>? dplNames = null, IReadOnlyDictionary<int, int>? rollups = null)
    {
        var wra = LoadWraSeasonEnd(dataDir, rep.Year);
        if (wra is null) return "";
        var (rows, ambiguous) = wra.Value;
        var users = rep.Users.Values.Where(u => u.Oct31.Length >= 3 && u.Space.Length >= 2).ToList();
        bool NameMatch(string a, string b) { string x = NormName(a), y = NormName(b); int n = Math.Min(x.Length, y.Length); return x == y || (n >= 6 && x[..n] == y[..n]); }

        var usedByStn = new Dictionary<int, (double Used, List<string> From, bool Split)>();
        var unresolved = new List<string>();
        foreach (var r in rows)
        {
            int stn = dplNames is not null && dplNames.TryGetValue(r.Name, out int s) ? s : 0;
            if (stn == 0 && users.Where(u => NameMatch(u.Name, r.Name)).ToList() is { Count: 1 } one) stn = one[0].StationId;
            if (stn == 0) { if (r.Used != 0) unresolved.Add($"{r.Name} {r.Used:F0}"); continue; }
            int target = rollups is not null && rollups.TryGetValue(stn, out int parent) && users.Any(u => u.StationId == parent) ? parent : stn; // only when the report carries the parent account (Eagle Island members are listed separately)
            var cur = usedByStn.TryGetValue(target, out var prev) ? prev : (Used: 0.0, From: new List<string>(), Split: false);
            cur.From.Add(target == stn ? r.Name : $"{r.Name} {r.Used:F0}");
            usedByStn[target] = (cur.Used + r.Used, cur.From, cur.Split || r.Glued);
        }

        int matched = 0, agree = 0;
        var diffs = new List<string>();
        var missing = new List<string>();
        foreach (var u in users)
        {
            if (!usedByStn.TryGetValue(u.StationId, out var w)) { if (u.Oct31[1] != 0) missing.Add($"{u.StationId} {u.Name} {u.Oct31[1]:F1}"); continue; }
            matched++;
            double d = w.Used - u.Oct31[1];
            string from = w.From.Count > 1 ? $" (= {string.Join(" + ", w.From)})" : "";
            if (Math.Abs(d) <= 1.0) { agree++; if (w.From.Count > 1) diffs.Add($"    ok  {u.StationId} {u.Name,-22} {u.Oct31[1],10:F1}{from}"); continue; }
            diffs.Add($"    {u.StationId} {u.Name,-22} Table 5 used {u.Oct31[1],10:F1}  daily USED {w.Used,9:F0}{from}{(w.Split ? " [split]" : "")}  diff {d,+9:F1}{(u.Footnotes.Count > 0 ? $"  [footnote {string.Join(",", u.Footnotes.Order())}]" : "")}");
        }
        var sb = new StringBuilder();
        sb.AppendLine($"  5 use vs daily report     {agree,4}/{matched,-4} within 1 AF ({rows.Count} daily-report diversions read)");
        foreach (var l in diffs) sb.AppendLine(l);
        if (missing.Count > 0) sb.AppendLine($"    storage use with no daily-report diversion: {string.Join("; ", missing)}");
        if (unresolved.Count > 0) sb.AppendLine($"    daily-report use with no station: {string.Join("; ", unresolved)}");
        if (ambiguous.Count > 0) sb.AppendLine($"    unparsed (ambiguous fused fields): {string.Join("; ", ambiguous)}");
        return sb.ToString();
    }

    public static string Format(BoistoReplayResult r, int maxDetail = 25)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== {r.Year} storage replay ({r.Source}): {r.Users} users, operational loss factor {r.LossFactor:F5}");
        foreach (var (check, (n, ok)) in r.Summary.OrderBy(kv => kv.Key))
            sb.AppendLine($"  {check,-26} {ok,4}/{n,-4} match");
        foreach (var m in r.Mismatches.OrderByDescending(m => Math.Abs(m.Legacy - m.Replayed)).Take(maxDetail))
        {
            sb.Append($"    {m.Check,-24} {m.StationId} {m.Name,-22} legacy {m.Legacy,10:F1}  replay {m.Replayed,10:F1}  diff {m.Replayed - m.Legacy,+9:F1}");
            if (m.Footnotes.Length > 0) sb.Append($"  [footnote {m.Footnotes}]");
            sb.AppendLine();
        }
        foreach (var (num, text) in r.FootnoteText.OrderBy(kv => int.Parse(kv.Key)))
            sb.AppendLine($"    note {num}: {(text.Length > 160 ? text[..160] + "..." : text)}");
        return sb.ToString();
    }
}
