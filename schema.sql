-- IDWR Water District 63 (Boise River) Accounting Schema (SQL Server)
IF OBJECT_ID('dbo.AccountingRuns', 'U') IS NULL
CREATE TABLE dbo.AccountingRuns (
    RunId               INT IDENTITY(1,1) PRIMARY KEY,
    IrrigationYear      INT NOT NULL,
    ReconciliationMode  NVARCHAR(40) NOT NULL,
    DaysSimulated       INT NOT NULL,
    StartDate           DATE NOT NULL,
    EndDate             DATE NOT NULL,
    DayOfAllocationPeak DATE NOT NULL,
    PeakPhysStorageAf   DECIMAL(14,2) NOT NULL,
    TotalResNfAccrualAf DECIMAL(14,2) NOT NULL,
    TotalPassThroughAf  DECIMAL(14,2) NOT NULL,
    EndingPhysStorageAf DECIMAL(14,2) NOT NULL,
    CreatedAtUtc        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

IF OBJECT_ID('dbo.UserCarryover', 'U') IS NULL
CREATE TABLE dbo.UserCarryover (
    RunId               INT NOT NULL FOREIGN KEY REFERENCES dbo.AccountingRuns(RunId) ON DELETE CASCADE,
    SpaceholderName     NVARCHAR(64) NOT NULL,
    EndingCarryoverAf   DECIMAL(14,2) NOT NULL,
    PRIMARY KEY (RunId, SpaceholderName)
);

IF OBJECT_ID('dbo.DailyLedger', 'U') IS NULL
CREATE TABLE dbo.DailyLedger (
    RunId               INT NOT NULL FOREIGN KEY REFERENCES dbo.AccountingRuns(RunId) ON DELETE CASCADE,
    AccountingDate      DATE NOT NULL,
    PhysStorageAf       DECIMAL(14,2) NOT NULL,
    PassThroughAf       DECIMAL(14,2) NOT NULL,
    FloodReleaseAf      DECIMAL(14,2) NOT NULL,
    AccountBalancesJson NVARCHAR(MAX) NOT NULL,
    PRIMARY KEY (RunId, AccountingDate)
);
