-- ef-scripted: 20261204073829_Baseline
-- Written by `npm run ef:script` from api/src/RollForBrew.Api/Data/Migrations/20261204073829_Baseline.cs.
-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname = 'rfb_ef') THEN
        CREATE SCHEMA rfb_ef;
    END IF;
END $EF$;
CREATE TABLE IF NOT EXISTS rfb_ef."__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

revoke all on schema rfb_ef from public, anon, authenticated, service_role;
revoke all on all tables in schema rfb_ef from public, anon, authenticated, service_role;

INSERT INTO rfb_ef."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261204073829_Baseline', '10.0.4');
