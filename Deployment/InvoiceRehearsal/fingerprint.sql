-- Shared comparison. Only counts and digests persist in the rehearsal database.
CREATE TEMP TABLE invoice_probe ON COMMIT DROP AS
WITH finance AS (
    SELECT 'invoices' AS check_name, to_jsonb(f) - ARRAY['ResmiElektronikMi','SistemKayitNo','TedarikciFaturaNo'] AS item FROM public."Faturalar" f
    UNION ALL SELECT 'invoice_lines', to_jsonb(t) FROM public."FaturaKalemleri" t
    UNION ALL SELECT 'cash_movements', to_jsonb(t) FROM public."KasaHareketleri" t
    UNION ALL SELECT 'cash_accounts', to_jsonb(t) FROM public."KasaHesaplar" t
    UNION ALL SELECT 'cash_transfers', to_jsonb(t) FROM public."KasaTransferler" t
    UNION ALL SELECT 'customer_cards', to_jsonb(t) FROM public."CariKartlar" t
    UNION ALL SELECT 'invoice_counters', to_jsonb(t) FROM public."FaturaNumaraAyarlari" t
    UNION ALL SELECT 'audit', to_jsonb(t) FROM public."IslemGecmisleri" t
    UNION ALL SELECT 'migration_history_except_two', to_jsonb(t) FROM public."__EFMigrationsHistory" t
        WHERE t."MigrationId" NOT IN ('20261207130000_ManuelFaturaNumaralari','20261208130000_OrtakFaturaNumarasi')
),
doc_rels AS (
    SELECT c.* FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
    WHERE n.nspname='public' AND c.relname IN
        ('CompanyStoredFiles','CompanyStoredFileReferences','CompanyFileCleanupJobs','firmova_document_file_gates','EkDosyalar','Cekler','Firmalar')
),
catalog_rels AS (
    SELECT * FROM doc_rels
    UNION ALL
    SELECT c.* FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
    WHERE n.nspname='public' AND c.relname='Faturalar'
),
document AS (
    SELECT 'document_objects' AS check_name, jsonb_build_array(relname, relkind, pg_get_userbyid(relowner), relacl, relrowsecurity, relforcerowsecurity) AS item FROM catalog_rels
    UNION ALL SELECT 'document_files',to_jsonb(t) FROM public."CompanyStoredFiles" t
    UNION ALL SELECT 'document_refs',to_jsonb(t) FROM public."CompanyStoredFileReferences" t
    UNION ALL SELECT 'document_jobs',to_jsonb(t) FROM public."CompanyFileCleanupJobs" t
    UNION ALL SELECT 'document_file_gates',to_jsonb(t) FROM public.firmova_document_file_gates t
    UNION ALL SELECT 'document_attachments',to_jsonb(t) FROM public."EkDosyalar" t
    UNION ALL SELECT 'document_cheques',to_jsonb(t) FROM public."Cekler" t
    UNION ALL SELECT 'companies',to_jsonb(t) FROM public."Firmalar" t
    UNION ALL SELECT 'existing_constraints', jsonb_build_array(r.relname,c.conname,pg_get_constraintdef(c.oid),c.convalidated)
        FROM catalog_rels r JOIN pg_constraint c ON c.conrelid=r.oid
        WHERE NOT (
            c.conrelid = 'public."Faturalar"'::regclass
            AND c.conname = 'Faturalar_ResmiElektronikMi_not_null'
            AND c.contype = 'n' AND c.convalidated AND c.conenforced
            AND EXISTS (
                SELECT FROM pg_attribute a
                WHERE a.attrelid = c.conrelid AND a.attname = 'ResmiElektronikMi'
                  AND a.attnum > 0 AND NOT a.attisdropped AND c.conkey = ARRAY[a.attnum]
            )
        )
    UNION ALL SELECT 'existing_columns', jsonb_build_array(r.relname,a.attname,format_type(a.atttypid,a.atttypmod),a.attnotnull,a.attacl,a.attidentity,pg_get_expr(d.adbin,d.adrelid))
        FROM catalog_rels r JOIN pg_attribute a ON a.attrelid=r.oid
        LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
        WHERE a.attnum>0 AND NOT a.attisdropped AND NOT
           (r.relname='Faturalar' AND a.attname IN ('ResmiElektronikMi','SistemKayitNo','TedarikciFaturaNo'))
    UNION ALL SELECT 'preserved_indexes', jsonb_build_array(r.relname,pg_get_indexdef(i.indexrelid),i.indisvalid,i.indisready)
        FROM catalog_rels r JOIN pg_index i ON i.indrelid=r.oid
        JOIN pg_class ix ON ix.oid=i.indexrelid
        WHERE r.relname <> 'Faturalar' OR ix.relname NOT IN (
          'IX_Faturalar_FirmaId_FaturaNo','IX_Faturalar_AktifManuelSatisNo','IX_Faturalar_AktifManuelAlisNo',
          'IX_Faturalar_ResmiElektronikNo','IX_Faturalar_Firma_SistemKayitNo','IX_Faturalar_TedarikciFaturaNo')
    UNION ALL SELECT 'preserved_triggers', jsonb_build_array(r.relname,pg_get_triggerdef(t.oid),t.tgenabled)
        FROM catalog_rels r JOIN pg_trigger t ON t.tgrelid=r.oid WHERE NOT t.tgisinternal
    UNION ALL SELECT 'public_functions', jsonb_build_array(p.oid::regprocedure::text,pg_get_functiondef(p.oid),pg_get_userbyid(p.proowner),p.proacl,p.proconfig)
        FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND p.prokind IN ('f','p')
    UNION ALL SELECT 'public_sequences', to_jsonb(s) FROM pg_sequences s WHERE schemaname='public'
    UNION ALL SELECT 'public_permissions', jsonb_build_array(nspacl,pg_get_userbyid(nspowner))
        FROM pg_namespace WHERE nspname='public'
    UNION ALL SELECT 'document_policies', jsonb_build_array(r.relname,p.polname,p.polcmd,p.polroles,p.polpermissive,
          pg_get_expr(p.polqual,p.polrelid),pg_get_expr(p.polwithcheck,p.polrelid))
        FROM doc_rels r JOIN pg_policy p ON p.polrelid=r.oid
),
-- HareketTipi: Giris=1, Cikis=2. KasaHesapService includes inactive accounts.
cash AS (
    SELECT "FirmaId" AS firm, "KasaHesapId" AS account,
           sum(CASE "Tip" WHEN 1 THEN "Tutar" WHEN 2 THEN -"Tutar" ELSE 0 END) AS total
    FROM public."KasaHareketleri" GROUP BY 1,2
),
transfers AS (
    SELECT "FirmaId" AS firm, account, sum(amount) total
    FROM (
        SELECT "FirmaId", "HedefHesapId" account, "Tutar" amount FROM public."KasaTransferler"
        UNION ALL SELECT "FirmaId", "KaynakHesapId", -"Tutar" FROM public."KasaTransferler"
    ) x GROUP BY 1,2
),
balances AS (
    SELECT 'account_balances' AS check_name, jsonb_build_array(a."FirmaId",a."Id",a."Tur",
        a."AcilisBakiyesi"+coalesce(c.total,0)+coalesce(t.total,0)) AS item
    FROM public."KasaHesaplar" a
    LEFT JOIN cash c ON c.firm=a."FirmaId" AND c.account=a."Id"
    LEFT JOIN transfers t ON t.firm=a."FirmaId" AND t.account=a."Id"
    UNION ALL SELECT 'unassigned_cash_balances',jsonb_build_array(firm,total) FROM cash WHERE account IS NULL
    -- Cari Detay: active non-cancelled invoices (Satis=1, Alis=2, Iptal=4) and all firm/customer cash movements.
    UNION ALL
    SELECT 'customer_balances',jsonb_build_array(c."FirmaId",c."Id",coalesce(f.total,0)-coalesce(k.total,0))
    FROM public."CariKartlar" c
    LEFT JOIN LATERAL (
        SELECT sum(CASE x."Tip" WHEN 1 THEN x."GenelToplam" WHEN 2 THEN -x."GenelToplam" ELSE 0 END) total
        FROM public."Faturalar" x
        WHERE x."FirmaId"=c."FirmaId" AND x."CariKartId"=c."Id" AND x."AktifMi" AND x."Durum"<>4
    ) f ON true
    LEFT JOIN LATERAL (
        SELECT sum(CASE x."Tip" WHEN 1 THEN x."Tutar" WHEN 2 THEN -x."Tutar" ELSE 0 END) total
        FROM public."KasaHareketleri" x WHERE x."FirmaId"=c."FirmaId" AND x."CariKartId"=c."Id"
    ) k ON true
),
row_hashes AS (
    SELECT check_name, encode(sha256(convert_to(item::text,'UTF8')),'hex') AS digest
    FROM (SELECT * FROM finance UNION ALL SELECT * FROM document UNION ALL SELECT * FROM balances) all_rows
)
SELECT categories.check_name,count(row_hashes.digest) AS row_count,
       encode(sha256(convert_to(coalesce(string_agg(row_hashes.digest,'' ORDER BY row_hashes.digest COLLATE "C"),''),'UTF8')),'hex') AS digest
FROM (VALUES
    ('invoices'),
    ('invoice_lines'),
    ('cash_movements'),
    ('cash_accounts'),
    ('cash_transfers'),
    ('customer_cards'),
    ('invoice_counters'),
    ('audit'),
    ('migration_history_except_two'),
    ('document_objects'),
    ('document_files'),
    ('document_refs'),
    ('document_jobs'),
    ('document_file_gates'),
    ('document_attachments'),
    ('document_cheques'),
    ('companies'),
    ('existing_constraints'),
    ('existing_columns'),
    ('preserved_indexes'),
    ('preserved_triggers'),
    ('public_functions'),
    ('public_sequences'),
    ('public_permissions'),
    ('document_policies'),
    ('account_balances'),
    ('unassigned_cash_balances'),
    ('customer_balances')
) AS categories(check_name)
LEFT JOIN row_hashes USING (check_name)
GROUP BY categories.check_name;
