\ir guard.sql
BEGIN ISOLATION LEVEL REPEATABLE READ;
SET LOCAL search_path=pg_catalog, public;
SET LOCAL TIME ZONE 'UTC';
\ir fingerprint.sql
-- Parse the same predicates in this server to compare the full canonical expression.
CREATE TEMP TABLE expected_invoice_index_shape (
    "FirmaId" integer, "FaturaNo" text, "CariKartId" integer, "AktifMi" boolean,
    "ResmiElektronikMi" boolean, "Tip" integer, "SistemKayitNo" integer, "TedarikciFaturaNo" text
) ON COMMIT DROP;
CREATE UNIQUE INDEX "IX_Faturalar_AktifManuelSatisNo" ON expected_invoice_index_shape ("FirmaId","FaturaNo")
    WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip"=1;
CREATE UNIQUE INDEX "IX_Faturalar_AktifManuelAlisNo" ON expected_invoice_index_shape ("FirmaId","CariKartId","FaturaNo")
    WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip"=2;
CREATE UNIQUE INDEX "IX_Faturalar_ResmiElektronikNo" ON expected_invoice_index_shape ("FirmaId","FaturaNo") WHERE "ResmiElektronikMi";
CREATE UNIQUE INDEX "IX_Faturalar_Firma_SistemKayitNo" ON expected_invoice_index_shape ("FirmaId","SistemKayitNo") WHERE "SistemKayitNo" IS NOT NULL;
CREATE UNIQUE INDEX "IX_Faturalar_TedarikciFaturaNo" ON expected_invoice_index_shape ("FirmaId","CariKartId","TedarikciFaturaNo")
    WHERE "AktifMi" AND NOT "ResmiElektronikMi" AND "Tip"=2 AND "TedarikciFaturaNo" IS NOT NULL;

-- Copy the unchanged repository control SQL to this path inside the isolated container.
\set integrity_sql `cat /tmp/InvoiceRehearsal/FaturaButunlukKontrolu.sql`
CREATE TEMP TABLE invoice_integrity_findings ON COMMIT DROP AS
:integrity_sql

CREATE TEMP TABLE invoice_results ON COMMIT DROP AS
SELECT coalesce(b.check_name,a.check_name) AS check_name,
       b.check_name IS NOT NULL AND a.check_name IS NOT NULL
           AND b.row_count=a.row_count AND b.digest=a.digest AS passed
FROM invoice_rehearsal_private.baseline b FULL JOIN invoice_probe a USING (check_name)
UNION ALL
SELECT 'expected_history', count(*)=39 AND count(*) FILTER (WHERE "MigrationId" IN
    ('20261207130000_ManuelFaturaNumaralari','20261208130000_OrtakFaturaNumarasi') AND "ProductVersion"='10.0.4')=2
FROM public."__EFMigrationsHistory"
UNION ALL
SELECT 'legacy_rows_have_only_expected_defaults', NOT EXISTS (
    SELECT FROM public."Faturalar" WHERE "ResmiElektronikMi" IS DISTINCT FROM false
        OR "SistemKayitNo" IS NOT NULL OR "TedarikciFaturaNo" IS NOT NULL)
UNION ALL
SELECT 'expected_official_invoice_not_null', count(*) = 1
FROM pg_constraint c JOIN pg_attribute a ON a.attrelid = c.conrelid
WHERE c.conrelid = 'public."Faturalar"'::regclass
  AND c.conname = 'Faturalar_ResmiElektronikMi_not_null'
  AND c.contype = 'n' AND c.convalidated AND c.conenforced
  AND a.attname = 'ResmiElektronikMi' AND a.attnum > 0 AND NOT a.attisdropped
  AND c.conkey = ARRAY[a.attnum]
UNION ALL
SELECT 'expected_invoice_columns', count(*)=3 AND bool_and(
    CASE attname
        WHEN 'ResmiElektronikMi' THEN atttypid='boolean'::regtype AND attnotnull AND pg_get_expr(d.adbin,d.adrelid)='false'
        WHEN 'SistemKayitNo' THEN atttypid='integer'::regtype AND NOT attnotnull AND d.oid IS NULL
        WHEN 'TedarikciFaturaNo' THEN atttypid='text'::regtype AND NOT attnotnull AND d.oid IS NULL
    END IS TRUE)
FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
WHERE a.attrelid='public."Faturalar"'::regclass AND a.attnum>0 AND NOT a.attisdropped
  AND attname IN ('ResmiElektronikMi','SistemKayitNo','TedarikciFaturaNo')
UNION ALL
SELECT 'expected_invoice_indexes',
    to_regclass('public."IX_Faturalar_FirmaId_FaturaNo"') IS NULL
    AND count(*)=5 AND bool_and(coalesce(actual.indisunique AND actual.indisvalid AND actual.indisready
        AND actual.indnkeyatts = expected.indnkeyatts AND actual.indnatts = expected.indnatts
        AND actual_class.relam = expected_class.relam
        AND pg_get_expr(actual.indpred, actual.indrelid) = pg_get_expr(expected.indpred, expected.indrelid)
        AND ARRAY(SELECT pg_get_indexdef(actual.indexrelid, pos, false)
                  FROM generate_series(1, actual.indnatts) AS s(pos) ORDER BY pos)
          = ARRAY(SELECT pg_get_indexdef(expected.indexrelid, pos, false)
                  FROM generate_series(1, expected.indnatts) AS s(pos) ORDER BY pos), false))
FROM pg_index expected JOIN pg_class expected_class ON expected_class.oid=expected.indexrelid
LEFT JOIN pg_class actual_class
    ON actual_class.relname=expected_class.relname AND actual_class.relnamespace='public'::regnamespace
LEFT JOIN pg_index actual
    ON actual.indexrelid=actual_class.oid AND actual.indrelid='public."Faturalar"'::regclass
WHERE expected.indrelid='pg_temp.expected_invoice_index_shape'::regclass
UNION ALL
SELECT 'invoice_integrity', NOT EXISTS (SELECT FROM invoice_integrity_findings);

SELECT check_name,CASE WHEN passed THEN 'PASS' ELSE 'FAIL' END AS result FROM invoice_results ORDER BY check_name;
DO $$ BEGIN
    IF NOT EXISTS (SELECT FROM invoice_results) OR EXISTS (SELECT FROM invoice_results WHERE passed IS DISTINCT FROM true)
    THEN RAISE EXCEPTION 'FAIL: rehearsal comparison'; END IF;
END $$;
ROLLBACK;
