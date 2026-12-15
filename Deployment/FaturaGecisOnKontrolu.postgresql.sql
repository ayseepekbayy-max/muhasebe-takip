-- psql -X -v ON_ERROR_STOP=1 -f Deployment/FaturaGecisOnKontrolu.postgresql.sql
-- Run only with approved read-only access; results may contain accounting data.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '2min';
SET LOCAL search_path = public, pg_catalog;

SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId";
SELECT indexname, indexdef FROM pg_indexes
WHERE schemaname = 'public' AND tablename = 'Faturalar' ORDER BY indexname;

\ir ../Tests/InvoiceNumbering/FaturaButunlukKontrolu.sql

SELECT k."FirmaId" AS company_id, k."FaturaId" AS invoice_id, k."Id" AS movement_id,
       k."KasaHesapId" AS account_id
FROM public."KasaHareketleri" k
LEFT JOIN public."KasaHesaplar" a ON a."Id" = k."KasaHesapId" AND a."FirmaId" = k."FirmaId"
WHERE k."FaturaId" IS NOT NULL AND k."KasaHesapId" IS NOT NULL AND a."Id" IS NULL
ORDER BY company_id, invoice_id, movement_id;

-- Numeric historical numbers at or above the existing Int32 counter ceiling.
WITH numbers AS (
    SELECT "FirmaId", "Id", "FaturaNo", ltrim(btrim("FaturaNo"), '0') AS bare
    FROM public."Faturalar"
    WHERE btrim("FaturaNo") ~ '^[0-9]+$'
)
SELECT "FirmaId", "Id", "FaturaNo" FROM numbers
WHERE length(bare) > 10 OR (length(bare) = 10 AND bare COLLATE "C" >= '2147483647')
ORDER BY "FirmaId", "Id";

SELECT "FirmaId", MAX("SonNumara") AS counter_at_limit
FROM public."FaturaNumaraAyarlari"
GROUP BY "FirmaId" HAVING MAX("SonNumara") >= 2147483647;

ROLLBACK;
