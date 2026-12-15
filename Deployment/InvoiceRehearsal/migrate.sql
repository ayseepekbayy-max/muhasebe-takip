\ir guard.sql
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='10min';
DO $$
BEGIN
    IF to_regclass('invoice_rehearsal_private.baseline') IS NULL
       OR (SELECT count(*) FROM public."__EFMigrationsHistory") <> 37
       OR (SELECT max("MigrationId") FROM public."__EFMigrationsHistory") <> '20261119160000_PreserveEmployeeSalaryIdentity'
       OR NOT EXISTS (SELECT FROM public."__EFMigrationsHistory" WHERE "MigrationId"='20261113153351_TrackCompanyFiles')
       OR to_regclass('public."IX_Faturalar_FirmaId_FaturaNo"') IS NULL
       OR EXISTS (SELECT FROM pg_attribute WHERE attrelid='public."Faturalar"'::regclass
          AND attnum>0 AND NOT attisdropped AND attname IN ('ResmiElektronikMi','SistemKayitNo','TedarikciFaturaNo'))
    THEN RAISE EXCEPTION 'FAIL: unexpected migration history, baseline or invoice schema';
    END IF;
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
SELECT 'PASS' AS result, 'only two invoice migrations applied' AS check_name;
