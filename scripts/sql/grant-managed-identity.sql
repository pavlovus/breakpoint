-- Contained Entra users for the managed identities and the pipeline identity (§13.6). Run once per database
-- by the SQL Entra admin (portal Query editor or sqlcmd -G), connected to that database, not master.
-- FROM EXTERNAL PROVIDER resolves names through Entra; WITH OBJECT_ID pins the exact principal, so a
-- same-named app can never take its place.

-- ===== Database: breakpoint =====
CREATE USER [app-breakpoint-pv7002] FROM EXTERNAL PROVIDER WITH OBJECT_ID = 'a1bca2ce-fbdc-4e75-bfeb-08ad9100db47';
ALTER ROLE db_datareader ADD MEMBER [app-breakpoint-pv7002];
ALTER ROLE db_datawriter ADD MEMBER [app-breakpoint-pv7002];

-- Azure DevOps pipeline identity: runs the EF migration bundles (§15.3). The user name MUST equal the
-- service principal's display name.
CREATE USER [pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4] FROM EXTERNAL PROVIDER WITH OBJECT_ID = 'bc84f77d-9724-4516-9986-e3ca80729b38';
ALTER ROLE db_ddladmin ADD MEMBER [pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4];
ALTER ROLE db_datareader ADD MEMBER [pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4];
ALTER ROLE db_datawriter ADD MEMBER [pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4];

-- ===== Database: slowshop =====
-- CREATE USER [app-slowshop-pv7002] FROM EXTERNAL PROVIDER WITH OBJECT_ID = 'd4277b72-c667-43d4-81b1-bd73942f5d3d';
-- ALTER ROLE db_datareader ADD MEMBER [app-slowshop-pv7002];
-- ALTER ROLE db_datawriter ADD MEMBER [app-slowshop-pv7002];
-- + the same four pipeline-identity statements as above.
