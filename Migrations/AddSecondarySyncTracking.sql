-- ============================================================================
-- Adds secondary-database push tracking to HR_Swap_Record:
--
--   Secondary_Sent_Date   DATETIME2(0)   NULL   when the row was confirmed in the
--                                               secondary database; NULL = still to send
--   Secondary_Failed      BIT            NOT NULL DEFAULT 0   last attempt failed
--   Secondary_Fail_Error  NVARCHAR(1000) NULL   last error (with timestamp)
--
-- The Windows service (AttendenceService) runs this same script itself at startup
-- when SecondaryDatabaseType is set, so running it by hand is optional. Run it by
-- hand when the service's SQL login has no ALTER permission on HR_Swap_Record, or
-- to add the columns at a time you choose (on SQL Server Standard edition adding a
-- column with values rewrites the table, so pick a quiet moment for a large table).
--
-- Existing rows are stamped 1900-01-01 ("sent before tracking existed"), except rows
-- created in the last @LookbackDays days. Those stay pending: the service checks each
-- one against the secondary database and pushes only the ones missing there.
--
-- Safe to run more than once. Keep the body in sync with
-- DatabaseHelper.SecondarySyncMigrationSql in AttendenceService.
-- ============================================================================

DECLARE @LookbackDays INT = 7;

SET XACT_ABORT ON;

IF OBJECT_ID('HR_Swap_Record', 'U') IS NULL
    THROW 50001, 'Table HR_Swap_Record was not found in this database.', 1;
IF COL_LENGTH('HR_Swap_Record', 'PK_line_id') IS NULL
    THROW 50002, 'HR_Swap_Record.PK_line_id was not found - secondary sync tracking needs this identity column.', 1;

BEGIN TRAN;

IF COL_LENGTH('HR_Swap_Record', 'Secondary_Sent_Date') IS NULL
BEGIN
    -- WITH VALUES stamps every existing row in the same pass ...
    ALTER TABLE HR_Swap_Record ADD Secondary_Sent_Date DATETIME2(0) NULL
        CONSTRAINT DF_HR_Swap_Record_Secondary_Sent_Date DEFAULT ('19000101') WITH VALUES;
    -- ... then the default is dropped so NEW rows start as NULL (pending).
    ALTER TABLE HR_Swap_Record DROP CONSTRAINT DF_HR_Swap_Record_Secondary_Sent_Date;
    -- Dynamic SQL: the column did not exist when this batch was compiled.
    EXEC sp_executesql
        N'UPDATE HR_Swap_Record SET Secondary_Sent_Date = NULL WHERE Creation_Date >= DATEADD(DAY, -@Days, SYSDATETIME());',
        N'@Days INT', @Days = @LookbackDays;
END;

IF COL_LENGTH('HR_Swap_Record', 'Secondary_Failed') IS NULL
    ALTER TABLE HR_Swap_Record ADD Secondary_Failed BIT NOT NULL
        CONSTRAINT DF_HR_Swap_Record_Secondary_Failed DEFAULT (0);

IF COL_LENGTH('HR_Swap_Record', 'Secondary_Fail_Error') IS NULL
    ALTER TABLE HR_Swap_Record ADD Secondary_Fail_Error NVARCHAR(1000) NULL;

-- Plain (not filtered) index: a filtered index would make every INSERT/UPDATE on
-- HR_Swap_Record fail for any session running with QUOTED_IDENTIFIER OFF (old
-- sqlcmd scripts, some stored procedures), so the safe form is used.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_HR_Swap_Record_Secondary_Pending'
                 AND object_id = OBJECT_ID('HR_Swap_Record'))
    EXEC (N'CREATE NONCLUSTERED INDEX IX_HR_Swap_Record_Secondary_Pending
              ON HR_Swap_Record (Secondary_Sent_Date, PK_line_id) INCLUDE (Secondary_Failed);');

COMMIT;
GO

-- ----------------------------------------------------------------------------
-- Status after running: rows still to send, split into pending / failed.
-- ----------------------------------------------------------------------------
SELECT CASE Secondary_Failed WHEN 1 THEN 'Failed' ELSE 'Pending' END AS State,
       COUNT(*)           AS Rows,
       MIN(Creation_Date) AS Oldest
  FROM HR_Swap_Record
 WHERE Secondary_Sent_Date IS NULL
 GROUP BY Secondary_Failed;
GO

-- ============================================================================
-- ROLLBACK (only if you need to remove the feature again)
-- ============================================================================
-- DROP INDEX IF EXISTS IX_HR_Swap_Record_Secondary_Pending ON HR_Swap_Record;
-- ALTER TABLE HR_Swap_Record DROP CONSTRAINT IF EXISTS DF_HR_Swap_Record_Secondary_Failed;
-- ALTER TABLE HR_Swap_Record DROP COLUMN IF EXISTS Secondary_Sent_Date, Secondary_Failed, Secondary_Fail_Error;
