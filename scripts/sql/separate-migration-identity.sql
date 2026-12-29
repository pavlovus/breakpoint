-- Moves the right to change the schema from the pipeline's identity to one used for migrations only (ADR-063).
-- Runbook with the order of the steps: docs/runbooks/migration-identity.md. Run by the SQL Entra admin, once in EACH
-- database (breakpoint and slowshop), not in master.

-- ===== Step 1: before the pipeline is switched =====
-- <name> = display name of the new service principal (the user name MUST equal it), <object id> = its object id
-- (Entra → Enterprise applications; not the one shown under App registrations).
CREATE USER [<name>] FROM EXTERNAL PROVIDER WITH OBJECT_ID = '<object id>';
ALTER ROLE db_ddladmin ADD MEMBER [<name>];
-- Migrations also read their history table and may move data.
ALTER ROLE db_datareader ADD MEMBER [<name>];
ALTER ROLE db_datawriter ADD MEMBER [<name>];

-- ===== Step 2: only after a pipeline run has migrated with the new identity =====
-- The deploying identity then has no access to the data at all.
-- DROP USER [pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4];

-- Check: who may do what in this database.
SELECT member.name AS [user], role.name AS [role]
FROM sys.database_role_members AS m
JOIN sys.database_principals AS member ON member.principal_id = m.member_principal_id
JOIN sys.database_principals AS role ON role.principal_id = m.role_principal_id
ORDER BY member.name, role.name;
