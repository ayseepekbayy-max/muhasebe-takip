-- Read-only. Duplicate and amount findings require review, including legacy non-cash closures.
WITH linked AS (
    SELECT k."Id" AS movement_id, k."FirmaId" AS movement_company, k."CariKartId" AS movement_customer,
           k."Tip" AS movement_type, k."Tutar" AS amount, k."Tarih" AS movement_date,
           k."Aciklama" AS description, k."FaturaId" AS invoice_id,
           f."Id" AS found_invoice, f."FirmaId" AS company, f."CariKartId" AS customer, f."Tip" AS invoice_type,
           c."FirmaId" AS movement_customer_company
    FROM "KasaHareketleri" k
    LEFT JOIN "Faturalar" f ON f."Id" = k."FaturaId"
    LEFT JOIN "CariKartlar" c ON c."Id" = k."CariKartId"
    WHERE k."FaturaId" IS NOT NULL
),
valid_totals AS (
    SELECT invoice_id, SUM(CAST(amount AS numeric)) AS paid
    FROM linked
    WHERE found_invoice IS NOT NULL AND movement_company = company
      AND movement_customer IS NOT DISTINCT FROM customer
      AND (movement_customer IS NULL OR movement_customer_company = company)
      AND movement_type = invoice_type AND CAST(amount AS numeric) > 0
    GROUP BY invoice_id
)
SELECT 'fatura_cari_firma' AS issue, f."FirmaId" AS company_id, f."Id" AS invoice_id,
       CAST(NULL AS integer) AS movement_id,
       CAST(NULL AS numeric) AS expected_amount, CAST(NULL AS numeric) AS observed_amount
FROM "Faturalar" f LEFT JOIN "CariKartlar" c ON c."Id" = f."CariKartId"
WHERE f."CariKartId" IS NOT NULL AND (c."Id" IS NULL OR c."FirmaId" IS DISTINCT FROM f."FirmaId")
UNION ALL
SELECT 'hareket_fatura_firma', movement_company, invoice_id, movement_id, NULL, NULL
FROM linked WHERE found_invoice IS NULL OR movement_company IS DISTINCT FROM company
UNION ALL
SELECT 'hareket_cari', company, invoice_id, movement_id, NULL, NULL
FROM linked WHERE found_invoice IS NOT NULL AND
    (movement_customer IS DISTINCT FROM customer OR
     (movement_customer IS NOT NULL AND movement_customer_company IS DISTINCT FROM company))
UNION ALL
SELECT 'hareket_tipi', company, invoice_id, movement_id, NULL, NULL
FROM linked WHERE found_invoice IS NOT NULL AND movement_type <> invoice_type
UNION ALL
SELECT 'olasi_mukerrer', movement_company, invoice_id, MIN(movement_id), NULL, NULL
FROM linked GROUP BY movement_company, invoice_id, movement_customer, movement_type,
    CAST(amount AS numeric), movement_date, description
HAVING COUNT(*) > 1
UNION ALL
SELECT 'odenen_tutar_uyusmazligi', f."FirmaId", f."Id", NULL,
       CAST(f."OdenenToplam" AS numeric), COALESCE(t.paid, 0)
FROM "Faturalar" f LEFT JOIN valid_totals t ON t.invoice_id = f."Id"
WHERE ROUND(CAST(f."OdenenToplam" AS numeric), 2) <> ROUND(COALESCE(t.paid, 0), 2)
ORDER BY company_id, invoice_id, issue;
