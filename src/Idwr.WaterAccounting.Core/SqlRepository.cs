using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace Idwr.WaterAccounting.Core;

public record StoredCarryoverRow(int IrrigationYear, string Mode, string Spaceholder, double EndingCarryoverAf);

public static class SqlRepository
{
    public static void EnsureSchema(string connectionString)
    {
        using var conn = new SqlConnection(connectionString);
        conn.Open();
        using (var cmd = new SqlCommand(SchemaSql, conn)) cmd.ExecuteNonQuery();
        foreach (var batch in ViewsSql.Split("\nGO", StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(batch)) continue;
            using var vcmd = new SqlCommand(batch, conn);
            vcmd.ExecuteNonQuery();
        }
    }

    public static int SaveRun(string connectionString, YearlyRunSummary summary, ReconciliationMode mode)
    {
        using var conn = new SqlConnection(connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();

        const string insertRun = """
            INSERT INTO dbo.AccountingRuns
                (IrrigationYear, ReconciliationMode, DaysSimulated, StartDate, EndDate,
                 DayOfAllocationPeak, PeakPhysStorageAf, TotalResNfAccrualAf, TotalPassThroughAf, EndingPhysStorageAf)
            OUTPUT INSERTED.RunId
            VALUES (@yr, @mode, @days, @sDate, @eDate, @pDate, @peakAf, @nfAf, @ptAf, @endAf);
            """;

        int runId;
        using (var cmd = new SqlCommand(insertRun, conn, tx))
        {
            cmd.Parameters.AddWithValue("@yr", summary.Year);
            cmd.Parameters.AddWithValue("@mode", mode.ToString());
            cmd.Parameters.AddWithValue("@days", summary.DaysSimulated);
            cmd.Parameters.AddWithValue("@sDate", summary.StartDate.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@eDate", summary.EndDate.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@pDate", summary.DayOfAllocationPeak.ToDateTime(TimeOnly.MinValue));
            cmd.Parameters.AddWithValue("@peakAf", summary.PeakPhysStorageAf);
            cmd.Parameters.AddWithValue("@nfAf", summary.TotalResNfAccrualAf);
            cmd.Parameters.AddWithValue("@ptAf", summary.TotalPassThroughAf);
            cmd.Parameters.AddWithValue("@endAf", summary.EndingPhysStorageAf);
            runId = (int)cmd.ExecuteScalar()!;
        }

        var userTable = new DataTable();
        userTable.Columns.Add("RunId", typeof(int));
        userTable.Columns.Add("SpaceholderName", typeof(string));
        userTable.Columns.Add("EndingCarryoverAf", typeof(decimal));
        foreach (var (user, bal) in summary.EndingUserBalances)
            userTable.Rows.Add(runId, user, (decimal)bal);

        using (var bulkUsers = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx))
        {
            bulkUsers.DestinationTableName = "dbo.UserCarryover";
            bulkUsers.WriteToServer(userTable);
        }

        var ledgerTable = new DataTable();
        ledgerTable.Columns.Add("RunId", typeof(int));
        ledgerTable.Columns.Add("AccountingDate", typeof(DateTime));
        ledgerTable.Columns.Add("PhysStorageAf", typeof(decimal));
        ledgerTable.Columns.Add("PassThroughAf", typeof(decimal));
        ledgerTable.Columns.Add("FloodReleaseAf", typeof(decimal));
        ledgerTable.Columns.Add("AccountBalancesJson", typeof(string));
        foreach (var row in summary.Ledger)
            ledgerTable.Rows.Add(runId, row.Date.ToDateTime(TimeOnly.MinValue), (decimal)row.PhysStorageAf, (decimal)row.PassThroughAf, (decimal)row.FloodReleaseAf, JsonSerializer.Serialize(row.Balances));

        using (var bulkLedger = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx))
        {
            bulkLedger.DestinationTableName = "dbo.DailyLedger";
            bulkLedger.WriteToServer(ledgerTable);
        }

        tx.Commit();
        return runId;
    }

    public static List<StoredCarryoverRow> QueryLatestRuns(string connectionString, string? modeFilter = null, int? yearFilter = null)
    {
        using var conn = new SqlConnection(connectionString);
        conn.Open();
        const string sql = """
            WITH LatestRuns AS (
                SELECT RunId, IrrigationYear, ReconciliationMode,
                       ROW_NUMBER() OVER (PARTITION BY IrrigationYear, ReconciliationMode ORDER BY RunId DESC) AS rn
                FROM dbo.AccountingRuns
                WHERE (@mode IS NULL OR ReconciliationMode = @mode)
                  AND (@yr IS NULL OR IrrigationYear = @yr)
            )
            SELECT lr.IrrigationYear, lr.ReconciliationMode, c.SpaceholderName, c.EndingCarryoverAf
            FROM LatestRuns lr
            INNER JOIN dbo.UserCarryover c ON c.RunId = lr.RunId
            WHERE lr.rn = 1
            ORDER BY lr.IrrigationYear ASC, c.EndingCarryoverAf DESC;
            """;

        using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@mode", (object?)modeFilter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@yr", (object?)yearFilter ?? DBNull.Value);

        var results = new List<StoredCarryoverRow>();
        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
            results.Add(new StoredCarryoverRow(rdr.GetInt32(0), rdr.GetString(1), rdr.GetString(2), (double)rdr.GetDecimal(3)));
        return results;
    }

    private const string SchemaSql = """
        IF OBJECT_ID('dbo.AccountingRuns', 'U') IS NULL
        CREATE TABLE dbo.AccountingRuns (
            RunId INT IDENTITY(1,1) PRIMARY KEY, IrrigationYear INT NOT NULL, ReconciliationMode NVARCHAR(40) NOT NULL,
            DaysSimulated INT NOT NULL, StartDate DATE NOT NULL, EndDate DATE NOT NULL, DayOfAllocationPeak DATE NOT NULL,
            PeakPhysStorageAf DECIMAL(14,2) NOT NULL, TotalResNfAccrualAf DECIMAL(14,2) NOT NULL,
            TotalPassThroughAf DECIMAL(14,2) NOT NULL, EndingPhysStorageAf DECIMAL(14,2) NOT NULL,
            CreatedAtUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
        );
        IF OBJECT_ID('dbo.UserCarryover', 'U') IS NULL
        CREATE TABLE dbo.UserCarryover (
            RunId INT NOT NULL FOREIGN KEY REFERENCES dbo.AccountingRuns(RunId) ON DELETE CASCADE,
            SpaceholderName NVARCHAR(64) NOT NULL, EndingCarryoverAf DECIMAL(14,2) NOT NULL, PRIMARY KEY (RunId, SpaceholderName)
        );
        IF OBJECT_ID('dbo.DailyLedger', 'U') IS NULL
        CREATE TABLE dbo.DailyLedger (
            RunId INT NOT NULL FOREIGN KEY REFERENCES dbo.AccountingRuns(RunId) ON DELETE CASCADE,
            AccountingDate DATE NOT NULL, PhysStorageAf DECIMAL(14,2) NOT NULL, PassThroughAf DECIMAL(14,2) NOT NULL,
            FloodReleaseAf DECIMAL(14,2) NOT NULL, AccountBalancesJson NVARCHAR(MAX) NOT NULL, PRIMARY KEY (RunId, AccountingDate)
        );
        """;

    private const string ViewsSql = """
        CREATE OR ALTER VIEW dbo.vw_BoiseAnnualSummary AS
        SELECT RunId, IrrigationYear,
               CASE WHEN IrrigationYear <= 1995 THEN 'Pre-LTF (1986-1995)' ELSE 'Post-LTF (1999-2011)' END AS Era,
               ReconciliationMode, DaysSimulated, DayOfAllocationPeak, PeakPhysStorageAf,
               ROUND(PeakPhysStorageAf / 1015170.0 * 100.0, 1) AS PeakFillPct,
               TotalResNfAccrualAf, EndingPhysStorageAf, CreatedAtUtc
        FROM dbo.AccountingRuns;
        GO
        CREATE OR ALTER VIEW dbo.vw_SpaceholderModeComparison AS
        SELECT r.IrrigationYear, r.ReconciliationMode, c.SpaceholderName, c.EndingCarryoverAf,
               r.PeakPhysStorageAf, r.EndingPhysStorageAf AS BasinEndingStorageAf
        FROM dbo.UserCarryover c INNER JOIN dbo.AccountingRuns r ON r.RunId = c.RunId;
        """;
}
