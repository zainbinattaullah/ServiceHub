-- ============================================================================
-- Adds Employee_Biometric_Log.MachineId so biometric logs are tracked per
-- terminal. Needed when several attendance machines share one IP address and are
-- told apart only by port (NAT / port forwarding).
--
-- Run this against the ServiceHub database BEFORE deploying the new ServiceHub
-- build: the portal's EF model now maps this column, so without it every query on
-- Employee_Biometric_Log fails. The Windows service detects the column itself and
-- keeps working in IP-only mode until this has been run.
--
-- Safe to run more than once.
-- ============================================================================

IF COL_LENGTH('Employee_Biometric_Log', 'MachineId') IS NULL
BEGIN
    ALTER TABLE Employee_Biometric_Log ADD MachineId INT NULL;
    PRINT 'Employee_Biometric_Log.MachineId column added.';
END
ELSE
BEGIN
    PRINT 'Employee_Biometric_Log.MachineId already exists — skipped.';
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE name = 'IX_Employee_Biometric_Log_MachineId'
                 AND object_id = OBJECT_ID('Employee_Biometric_Log'))
BEGIN
    CREATE INDEX IX_Employee_Biometric_Log_MachineId
        ON Employee_Biometric_Log (MachineId);
    PRINT 'IX_Employee_Biometric_Log_MachineId created.';
END
GO

-- Backfill existing rows ONLY where the IP belongs to exactly one machine. Rows for
-- an IP shared by several terminals cannot be attributed safely and are left NULL;
-- the code treats a NULL MachineId as "any terminal on that IP".
UPDATE b
   SET b.MachineId = m.Id
  FROM Employee_Biometric_Log b
  JOIN AttendenceMachines m ON m.IpAddress = b.MachineIP
 WHERE b.MachineId IS NULL
   AND (SELECT COUNT(*) FROM AttendenceMachines m2 WHERE m2.IpAddress = b.MachineIP) = 1;

PRINT CONCAT('Backfilled MachineId on ', @@ROWCOUNT, ' existing row(s).');
GO

-- Report rows that could not be backfilled because their IP is shared.
SELECT b.MachineIP, COUNT(*) AS UnattributedRows
  FROM Employee_Biometric_Log b
 WHERE b.MachineId IS NULL
 GROUP BY b.MachineIP;
GO

-- Report any IP + port pair registered more than once. The portal now blocks this on
-- create/edit; existing duplicates must be fixed by hand.
SELECT IpAddress, Port, COUNT(*) AS Machines, STRING_AGG(CAST(Id AS VARCHAR(10)), ', ') AS MachineIds
  FROM AttendenceMachines
 GROUP BY IpAddress, Port
HAVING COUNT(*) > 1;
GO
