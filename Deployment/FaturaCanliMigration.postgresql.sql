-- Production only, after approved write freeze and verified fresh backup.
\set ON_ERROR_STOP on
BEGIN;
SET LOCAL search_path = pg_catalog, public;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '10min';
SELECT current_database() = 'muhasebe_db'
   AND session_user = 'muhasebe_rotation_2026'
   AND current_user = session_user
   AND pg_has_role(session_user, 'muhasebe_db_user', 'SET')
   AND EXISTS (SELECT FROM pg_stat_ssl WHERE pid=pg_backend_pid() AND ssl)
   AS deployment_target_ok \gset
\if :deployment_target_ok
\else
DO $$ BEGIN RAISE EXCEPTION 'FAIL: database, session role or TLS'; END $$;
\endif
SET LOCAL ROLE muhasebe_db_user;
LOCK TABLE public."__EFMigrationsHistory", public."Faturalar" IN ACCESS EXCLUSIVE MODE;
DO $$
BEGIN
    IF current_user <> 'muhasebe_db_user'
       OR (SELECT count(*) FROM public."__EFMigrationsHistory") <> 37
       OR (SELECT max("MigrationId") FROM public."__EFMigrationsHistory") <> '20261119160000_PreserveEmployeeSalaryIdentity'
       OR NOT EXISTS (SELECT FROM public."__EFMigrationsHistory" WHERE "MigrationId"='20261113153351_TrackCompanyFiles')
       OR NOT EXISTS (
           SELECT FROM pg_index i WHERE i.indexrelid=to_regclass('public."IX_Faturalar_FirmaId_FaturaNo"')
             AND i.indrelid='public."Faturalar"'::regclass AND i.indisunique AND i.indisvalid
       )
       OR EXISTS (
           SELECT FROM pg_attribute WHERE attrelid='public."Faturalar"'::regclass
             AND attnum>0 AND NOT attisdropped AND attname IN ('ResmiElektronikMi','SistemKayitNo','TedarikciFaturaNo')
       )
    THEN RAISE EXCEPTION 'FAIL: unexpected migration history or invoice schema'; END IF;
END $$;

-- EF resolves Microsoft.EntityFrameworkCore 10.0.4 (project.assets.json).
ALTER TABLE public."Faturalar" ADD COLUMN "ResmiElektronikMi" boolean NOT NULL DEFAULT FALSE;
CREATE UNIQUE INDEX "IX_Faturalar_AktifManuelSatisNo" ON public."Faturalar" ("FirmaId","FaturaNo")
    WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip"=1;
CREATE UNIQUE INDEX "IX_Faturalar_AktifManuelAlisNo" ON public."Faturalar" ("FirmaId","CariKartId","FaturaNo")
    WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip"=2;
CREATE UNIQUE INDEX "IX_Faturalar_ResmiElektronikNo" ON public."Faturalar" ("FirmaId","FaturaNo") WHERE "ResmiElektronikMi";
DROP INDEX public."IX_Faturalar_FirmaId_FaturaNo";
INSERT INTO public."__EFMigrationsHistory" ("MigrationId","ProductVersion") VALUES ('20261207130000_ManuelFaturaNumaralari','10.0.4');

ALTER TABLE public."Faturalar" ADD COLUMN "SistemKayitNo" integer, ADD COLUMN "TedarikciFaturaNo" text;
CREATE UNIQUE INDEX "IX_Faturalar_Firma_SistemKayitNo" ON public."Faturalar" ("FirmaId","SistemKayitNo") WHERE "SistemKayitNo" IS NOT NULL;
CREATE UNIQUE INDEX "IX_Faturalar_TedarikciFaturaNo" ON public."Faturalar" ("FirmaId","CariKartId","TedarikciFaturaNo")
    WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip"=2 AND "TedarikciFaturaNo" IS NOT NULL;
INSERT INTO public."__EFMigrationsHistory" ("MigrationId","ProductVersion") VALUES ('20261208130000_OrtakFaturaNumarasi','10.0.4');
COMMIT;
