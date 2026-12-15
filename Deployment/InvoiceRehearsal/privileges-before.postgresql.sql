\set ON_ERROR_STOP on
\if :{?invoice_role_post}
\else
\set invoice_role_post false
\endif
\if :{?document_cleanup_enabled}
\else
\set document_cleanup_enabled false
\endif
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog;
SET LOCAL statement_timeout = '30s';
SET LOCAL lock_timeout = '3s';

SELECT current_database() = :'expected_database'
   AND EXISTS (SELECT FROM pg_roles WHERE rolname = :'app_role')
   AND EXISTS (SELECT FROM pg_roles WHERE rolname = :'migration_role')
   AND :'app_role' <> :'migration_role' AS target_ok \gset
\if :target_ok
\else
DO $$ BEGIN RAISE EXCEPTION 'FAIL: database or role parameters'; END $$;
\endif

-- Membership chains distinguish inherited privileges from roles reachable with SET ROLE.
SELECT a.rolname AS checked_role, b.rolname AS member_of,
       pg_has_role(a.oid,b.oid,'USAGE') AS inherited,
       pg_has_role(a.oid,b.oid,'SET') AS can_set_role
FROM pg_roles a CROSS JOIN pg_roles b
WHERE a.rolname IN (:'app_role', :'migration_role') AND a.oid <> b.oid
  AND pg_has_role(a.oid,b.oid,'MEMBER')
ORDER BY 1,2;

-- Default ACLs describe future objects, not new columns on an existing table.
SELECT pg_get_userbyid(d.defaclrole) AS creator, coalesce(n.nspname,'(global)') AS scope,
       d.defaclobjtype AS object_type, d.defaclacl AS default_acl
FROM pg_default_acl d LEFT JOIN pg_namespace n ON n.oid=d.defaclnamespace
WHERE (d.defaclnamespace=0 OR n.nspname='public')
  AND (d.defaclrole IN (:'app_role'::regrole, :'migration_role'::regrole)
       OR d.defaclrole IN (SELECT relowner FROM pg_class WHERE oid IN
          (to_regclass('public."Faturalar"'),to_regclass('public.firmova_document_file_gates'))))
ORDER BY 1,2,3;

WITH
roles AS (
    SELECT :'app_role'::regrole::oid AS app, :'migration_role'::regrole::oid AS migrator
),
-- '*' tracks full EF entity reads. Partial reads and writes are checked per column.
requirements(tbl, privilege, cols) AS (VALUES
 ('Faturalar','SELECT','*'),
 ('Faturalar','INSERT','FirmaId,CariKartId,FaturaNo,Tip,Tarih,VadeTarihi,AraToplam,KdvToplam,GenelToplam,OdenenToplam,Durum,Aciklama,OlusturmaTarihi,AktifMi,ArsivTarihi,ArsivNotu'),
 ('Faturalar','UPDATE','CariKartId,Tip,Tarih,VadeTarihi,Aciklama,AraToplam,KdvToplam,GenelToplam,Durum,OdenenToplam,AktifMi,ArsivTarihi,ArsivNotu'),
 ('FaturaKalemleri','SELECT','*'),
 ('FaturaKalemleri','INSERT','FaturaId,Aciklama,Miktar,BirimFiyat,KdvOrani,AraToplam,KdvTutar,GenelToplam'),
 ('FaturaKalemleri','DELETE',NULL),
 ('FaturaNumaraAyarlari','SELECT','*'),
 ('FaturaNumaraAyarlari','INSERT','FirmaId,Prefix,SonNumara,SiraUzunlugu,YilEkle'),
 ('FaturaNumaraAyarlari','UPDATE','SonNumara'),
 ('KasaHareketleri','SELECT','*'),
 ('KasaHareketleri','INSERT','FirmaId,KasaHesapId,Tarih,Tip,Tutar,Aciklama,CariKartId,FaturaId'),
 ('KasaHareketleri','UPDATE','Tarih,Tutar,Aciklama'),
 ('KasaHareketleri','DELETE',NULL),
 ('KasaHesaplar','SELECT','*'),
 ('KasaTransferler','SELECT','FirmaId,KaynakHesapId,HedefHesapId,Tutar'),
 ('CariKartlar','SELECT','*'),
 ('IslemGecmisleri','SELECT','*'),
 ('IslemGecmisleri','INSERT','FirmaId,KullaniciId,KullaniciAdi,Modul,IslemTuru,Aciklama,EskiDeger,YeniDeger,IpAdresi,TarayiciBilgisi,Tarih'),
 ('Firmalar','SELECT','*'),
 ('Kullanicilar','SELECT','Id,FirmaId,KullaniciAdi,Rol'),
 ('EkDosyalar','SELECT','*'),
 ('EkDosyalar','INSERT','FirmaId,FaturaId,CariKartId,DosyaAdi,DosyaYolu,IcerikTipi,Boyut,YuklemeTarihi'),
 ('Cekler','SELECT','ResimYolu'),
 ('CompanyStoredFiles','SELECT','*'),
 ('CompanyStoredFiles','INSERT','Id,OwnerCompanyId,Length,Sha256,RetiredAtUtc'),
 ('CompanyStoredFiles','UPDATE','RetiredAtUtc'),
 ('CompanyStoredFileReferences','SELECT','*'),
 ('CompanyStoredFileReferences','INSERT','FileId,CompanyId,AttachmentId,CheckId'),
 ('CompanyFileCleanupJobs','INSERT','FileId,CompanyId,OperationId,EnqueuedAtUtc'),
 ('CompanyFileCleanupJobs','SELECT','*'),
 ('CompanyFileCleanupJobs','UPDATE','CompletedAtUtc')
),
new_columns(col, privilege) AS (VALUES
 ('ResmiElektronikMi','SELECT'),
 ('SistemKayitNo','SELECT'), ('SistemKayitNo','INSERT'),
 ('TedarikciFaturaNo','SELECT'), ('TedarikciFaturaNo','INSERT'), ('TedarikciFaturaNo','UPDATE')
),
needed AS (
 SELECT r.tbl, r.privilege, x.col, c.oid AS rel
 FROM requirements r
 LEFT JOIN pg_class c ON c.oid=to_regclass(format('public.%I',r.tbl))
 LEFT JOIN LATERAL (
     SELECT a.attname::text AS col FROM pg_attribute a
     WHERE r.cols='*' AND a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped
       AND (r.tbl<>'Faturalar' OR a.attname NOT IN (SELECT col FROM new_columns))
     UNION ALL
     SELECT unnest(string_to_array(r.cols,',')) WHERE r.cols<>'*'
 ) x ON true
 WHERE :document_cleanup_enabled OR r.tbl<>'CompanyFileCleanupJobs' OR r.privilege='INSERT'
),
doc_functions(signature, oid) AS (
 SELECT s, to_regprocedure(s) FROM (VALUES
 ('public.firmova_document_file_id(text)'), ('public.firmova_guard_document_file()')) AS v(s)
),
gate AS (
 SELECT to_regclass('public.firmova_document_file_gates') AS rel,
        to_regprocedure('public.firmova_guard_document_file()') AS fn
),
checks(label, ok, detail) AS (
 SELECT 'runtime database CONNECT', has_database_privilege(app,current_database(),'CONNECT'),
        format('GRANT CONNECT ON DATABASE %I TO %I;',current_database(),:'app_role') FROM roles
 UNION ALL
 SELECT 'runtime public USAGE', has_schema_privilege(app,'public','USAGE'),
        format('GRANT USAGE ON SCHEMA public TO %I;',:'app_role') FROM roles
 UNION ALL
 SELECT 'runtime privilege boundary', r.rolcanlogin AND
        NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls)
        AND NOT has_database_privilege(app,current_database(),'CREATE')
        AND NOT has_schema_privilege(app,'public','CREATE')
        AND NOT has_parameter_privilege(app,'session_replication_role','SET')
        AND NOT EXISTS (
          SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
          WHERE n.nspname='public' AND (c.relname IN (SELECT tbl FROM requirements)
               OR c.relname='firmova_document_file_gates'
               OR (c.relkind='S' AND EXISTS (
                   SELECT FROM pg_depend d JOIN needed k ON k.rel=d.refobjid
                   WHERE d.classid='pg_class'::regclass AND d.objid=c.oid
                     AND d.refclassid='pg_class'::regclass AND d.deptype IN ('a','i'))))
            AND (pg_has_role(app,c.relowner,'USAGE') OR pg_has_role(app,c.relowner,'SET'))
        )
        AND NOT EXISTS (
          SELECT FROM pg_roles elevated WHERE elevated.oid<>app
            AND (elevated.rolsuper OR elevated.rolcreatedb OR elevated.rolcreaterole OR elevated.rolreplication OR elevated.rolbypassrls)
            AND pg_has_role(app,elevated.oid,'SET')
        ), 'Ayrı ve yükseltilemeyen uygulama oturumu'
 FROM roles JOIN pg_roles r ON r.oid=app
 UNION ALL
 SELECT format('runtime %s %I%s',n.privilege,n.tbl,CASE WHEN a.attname IS NULL THEN '' ELSE format('(%I)',a.attname) END ),
        CASE WHEN n.col IS NULL THEN n.privilege='DELETE' AND has_table_privilege(app,n.rel,n.privilege)
             ELSE has_column_privilege(app,n.rel,a.attnum,n.privilege) END,
        CASE WHEN n.rel IS NULL OR (n.col IS NOT NULL AND a.attnum IS NULL) THEN 'Beklenen nesne bulunamadı'
             WHEN n.col IS NULL THEN format('GRANT %s ON TABLE public.%I TO %I;',n.privilege,n.tbl,:'app_role')
             ELSE format('GRANT %s (%I) ON TABLE public.%I TO %I;',n.privilege,n.col,n.tbl,:'app_role') END
 FROM needed n CROSS JOIN roles
 LEFT JOIN pg_attribute a ON a.attrelid=n.rel AND a.attname=n.col AND a.attnum>0 AND NOT a.attisdropped
 UNION ALL
 SELECT format('runtime new column %s Faturalar(%I)', nc.privilege,nc.col),
        CASE WHEN :invoice_role_post THEN has_column_privilege(app,a.attrelid,a.attnum,nc.privilege)
             ELSE has_table_privilege(app,to_regclass('public."Faturalar"'),nc.privilege) OR NULL END,
        format('GRANT %s (%I) ON TABLE public."Faturalar" TO %I;',nc.privilege,nc.col,:'app_role')
 FROM new_columns nc CROSS JOIN roles
 LEFT JOIN pg_attribute a ON a.attrelid=to_regclass('public."Faturalar"')
   AND a.attname=nc.col AND a.attnum>0 AND NOT a.attisdropped
 UNION ALL
 SELECT format('runtime sequence %s',s.oid::regclass),
        a.attidentity<>'' OR has_sequence_privilege(app,s.oid,'USAGE') OR has_sequence_privilege(app,s.oid,'UPDATE'),
        format('GRANT USAGE ON SEQUENCE %I.%I TO %I;', sn.nspname,s.relname,:'app_role')
 FROM needed n CROSS JOIN roles
 JOIN pg_attribute a ON a.attrelid=n.rel AND a.attname=n.col
 JOIN pg_attrdef ad ON ad.adrelid=a.attrelid AND ad.adnum=a.attnum
 JOIN pg_depend d ON d.classid='pg_attrdef'::regclass AND d.objid=ad.oid AND d.refclassid='pg_class'::regclass
 JOIN pg_class s ON s.oid=d.refobjid AND s.relkind='S'
 JOIN pg_namespace sn ON sn.oid=s.relnamespace
 WHERE n.privilege='INSERT'
 UNION ALL
 SELECT format('runtime generated Id %I',v.tbl),
        has_column_privilege(app,c.oid,a.attnum,'SELECT')
        AND (a.attidentity<>'' OR (s.oid IS NOT NULL AND
             (has_sequence_privilege(app,s.oid,'USAGE') OR has_sequence_privilege(app,s.oid,'UPDATE')))),
        CASE WHEN s.oid IS NOT NULL AND a.attidentity='' THEN
           format('Id SELECT ve sequence: GRANT USAGE ON SEQUENCE %I.%I TO %I;',sn.nspname,s.relname,:'app_role')
        ELSE 'Identity üretimi ve RETURNING Id için SELECT' END
 FROM roles
 CROSS JOIN (VALUES ('Faturalar'),('FaturaKalemleri'),('FaturaNumaraAyarlari'),
                   ('KasaHareketleri'),('IslemGecmisleri'),('EkDosyalar'),('CompanyStoredFileReferences')) AS v(tbl)
 LEFT JOIN pg_class c ON c.oid=to_regclass(format('public.%I',v.tbl))
 LEFT JOIN pg_attribute a ON a.attrelid=c.oid AND a.attname='Id' AND a.attnum>0 AND NOT a.attisdropped
 LEFT JOIN pg_class s ON s.oid=CASE WHEN a.attnum IS NOT NULL THEN to_regclass(pg_get_serial_sequence(format('public.%I',v.tbl),'Id')) END
 LEFT JOIN pg_namespace sn ON sn.oid=s.relnamespace
 UNION ALL
 SELECT 'migration phase / invoice columns',
        (SELECT count(*) FROM pg_attribute
         WHERE attrelid=to_regclass('public."Faturalar"') AND attnum>0 AND NOT attisdropped
           AND attname IN (SELECT col FROM new_columns))
        = CASE WHEN :invoice_role_post THEN 3 ELSE 0 END,
        'Beklenen üç sütunun varlığı migration aşamasıyla uyumlu olmalı'
 UNION ALL
 SELECT 'runtime Admin Portal row locks', bool_and(has_any_column_privilege(app,to_regclass(format('public.%I',t.tbl)),'UPDATE')),
        'FOR SHARE her iki tabloda en az bir UPDATE yetkisi gerektirir; mevcut düzenleme yetkilerini kontrol edin'
 FROM roles CROSS JOIN (VALUES ('Kullanicilar'),('Firmalar')) t(tbl)
 UNION ALL
 SELECT 'migration phase / history', count(*)=CASE WHEN :invoice_role_post THEN 39 ELSE 37 END
    AND count(*) FILTER (WHERE "MigrationId"='20261113153351_TrackCompanyFiles')=1
    AND count(*) FILTER (WHERE "MigrationId" IN ('20261207130000_ManuelFaturaNumaralari','20261208130000_OrtakFaturaNumarasi'))
        =CASE WHEN :invoice_role_post THEN 2 ELSE 0 END,
    'TrackCompanyFiles geçmişi korunmalı'
 FROM public."__EFMigrationsHistory"
 UNION ALL
 SELECT 'migration database/schema access',
        has_database_privilege(migrator,current_database(),'CONNECT')
        AND has_schema_privilege(migrator,'public','USAGE'),
        'Migration komutunu çalıştıracak etkin rol' FROM roles
 UNION ALL
 SELECT 'migration Faturalar / index ownership', pg_has_role(migrator,c.relowner,'USAGE'),
        'ALTER TABLE ve indeks DDL için etkin sahiplik gerekir' FROM roles
 LEFT JOIN pg_class c ON c.oid=to_regclass('public."Faturalar"')
 UNION ALL
 SELECT 'migration history SELECT / INSERT',
        bool_and(has_column_privilege(migrator,h.col::regclass,a.col,'SELECT')
             AND has_column_privilege(migrator,h.col::regclass,a.col,'INSERT')),
        'Yalnızca MigrationId ve ProductVersion'
 FROM roles CROSS JOIN (VALUES ('public."__EFMigrationsHistory"')) h(col)
 CROSS JOIN (VALUES ('MigrationId'),('ProductVersion')) a(col)
 UNION ALL
 SELECT format('runtime function %s',f.signature),
        has_function_privilege(app,to_regprocedure(f.signature),'EXECUTE'),
        format('GRANT EXECUTE ON FUNCTION %s TO %I;',f.signature,:'app_role')
 FROM roles CROSS JOIN (VALUES ('pg_catalog.hashtextextended(text,bigint)'),
   ('pg_catalog.pg_advisory_xact_lock(bigint)'),('pg_catalog.pg_try_advisory_xact_lock(bigint)')) f(signature)
 UNION ALL
 SELECT format('guard no runtime EXECUTE %s',f.signature),
        NOT has_function_privilege(app,f.oid,'EXECUTE'),
        'Tetikleyici iç yordamı; PUBLIC, üyelik ve doğrudan ACL incelenmeli'
 FROM doc_functions f CROSS JOIN roles
 UNION ALL
 -- Reference rows are deleted by the parent FK action. Direct DELETE would let
 -- the runtime detach a live document without removing its parent.
 SELECT 'guard no runtime reference DELETE',
        NOT has_table_privilege(app,to_regclass('public."CompanyStoredFileReferences"'),'DELETE'),
        'Doğrudan DELETE verilmemeli; etkin ACL ve üyelikleri inceleyin' FROM roles
 UNION ALL
 SELECT format('guard reference cascade %I', parent.tbl), EXISTS (
     SELECT FROM pg_constraint fk
     JOIN pg_class child ON child.oid=fk.conrelid
     WHERE fk.conrelid=to_regclass('public."CompanyStoredFileReferences"')
       AND fk.confrelid=to_regclass(format('public.%I',parent.tbl))
       AND fk.contype='f' AND fk.confdeltype='c' AND fk.convalidated AND fk.conenforced
       AND fk.conkey=ARRAY[
           (SELECT attnum FROM pg_attribute WHERE attrelid=child.oid AND attname=parent.source_col AND NOT attisdropped),
           (SELECT attnum FROM pg_attribute WHERE attrelid=child.oid AND attname='CompanyId' AND NOT attisdropped)]
       AND fk.confkey=ARRAY[
           (SELECT attnum FROM pg_attribute WHERE attrelid=fk.confrelid AND attname='Id' AND NOT attisdropped),
           (SELECT attnum FROM pg_attribute WHERE attrelid=fk.confrelid AND attname='FirmaId' AND NOT attisdropped)]
       AND EXISTS (SELECT FROM pg_trigger tr WHERE tr.tgconstraint=fk.oid
           AND tr.tgrelid=fk.confrelid AND tr.tgfoid=to_regprocedure('pg_catalog."RI_FKey_cascade_del"()')
           AND tr.tgenabled IN ('O','A'))
 ), 'Firma kapsamlı ON DELETE CASCADE ve etkin FK tetikleyicisi'
 FROM (VALUES ('Cekler','CheckId'),('EkDosyalar','AttachmentId')) parent(tbl,source_col)
 UNION ALL
 SELECT 'guard no runtime gate access',
        NOT has_table_privilege(app,g.rel,'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
        AND NOT has_any_column_privilege(app,g.rel,'SELECT,INSERT,UPDATE,REFERENCES'),
        'Gate tablosu yalnızca güvenlik tetikleyicisi için' FROM gate g CROSS JOIN roles
 UNION ALL
 SELECT 'guard SECURITY DEFINER / owner access',
        p.prosecdef AND p.proconfig=ARRAY['search_path=pg_catalog, pg_temp']
        AND NOT pg_has_role(app,p.proowner,'USAGE') AND NOT pg_has_role(app,p.proowner,'SET')
        AND has_schema_privilege(p.proowner,'public','USAGE')
        AND has_function_privilege(p.proowner,to_regprocedure('public.firmova_document_file_id(text)'),'EXECUTE')
        AND has_function_privilege(p.proowner,'pg_catalog.hashtextextended(text,bigint)','EXECUTE')
        AND has_function_privilege(p.proowner,'pg_catalog.pg_advisory_xact_lock(bigint)','EXECUTE')
        AND has_column_privilege(p.proowner,g.rel,'file_id','SELECT')
        AND has_column_privilege(p.proowner,g.rel,'file_id','INSERT')
        AND has_column_privilege(p.proowner,g.rel,'file_id','UPDATE')
        AND has_column_privilege(p.proowner,to_regclass('public."CompanyStoredFiles"'),'Id','SELECT')
        AND has_column_privilege(p.proowner,to_regclass('public."CompanyStoredFiles"'),'RetiredAtUtc','SELECT'),
        'Gate upsert ve emekliye ayrılmış belge kontrolü'
 FROM roles CROSS JOIN gate g LEFT JOIN pg_proc p ON p.oid=g.fn
 UNION ALL
 SELECT format('guard trigger %I',t.tbl), EXISTS (
     SELECT FROM pg_trigger tr WHERE tr.tgrelid=to_regclass(format('public.%I',t.tbl))
       AND tr.tgname='firmova_document_file_gate' AND tr.tgfoid=g.fn
       AND tr.tgenabled IN ('O','A') AND NOT tr.tgisinternal AND tr.tgtype=31),
        'BEFORE INSERT/UPDATE/DELETE FOR EACH ROW'
 FROM gate g CROSS JOIN (VALUES ('Cekler'),('EkDosyalar'),('Firmalar'),('CompanyStoredFiles'),
      ('CompanyStoredFileReferences'),('CompanyFileCleanupJobs')) t(tbl)
),
report AS (
 SELECT label, CASE WHEN ok IS TRUE THEN 'PASS'
      WHEN ok IS NULL AND NOT :invoice_role_post AND label LIKE 'runtime new column %' THEN 'BEKLIYOR'
      ELSE 'FAIL' END AS status, CASE WHEN ok IS DISTINCT FROM TRUE THEN detail END AS detail
 FROM checks
)
SELECT jsonb_agg(to_jsonb(report))::text AS privilege_report,
       NOT bool_or(status='FAIL') AS privilege_checks_ok
FROM report \gset

SELECT status,label,detail
FROM jsonb_to_recordset(:'privilege_report'::jsonb) AS r(status text,label text,detail text)
WHERE status<>'PASS' ORDER BY status,label;
SELECT count(*) FILTER (WHERE status='PASS') AS pass,
       count(*) FILTER (WHERE status='FAIL') AS fail,
       count(*) FILTER (WHERE status='BEKLIYOR') AS bekliyor
FROM jsonb_to_recordset(:'privilege_report'::jsonb) AS r(status text);
\if :privilege_checks_ok
ROLLBACK;
\else
DO $$ BEGIN RAISE EXCEPTION 'FAIL: effective privilege checks'; END $$;
\endif
