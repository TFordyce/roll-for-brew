-- ef-scripted: 20261207232854_WhitelistLeastPrivilege
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261207232854_WhitelistLeastPrivilege.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

revoke all on public.whitelist from rfb_api;
grant select, insert, delete on public.whitelist to rfb_api;

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261207232854_WhitelistLeastPrivilege', '10.0.4');
