\ir guard.sql
BEGIN ISOLATION LEVEL REPEATABLE READ;
SET LOCAL search_path=pg_catalog, public;
SET LOCAL TIME ZONE 'UTC';
CREATE SCHEMA invoice_rehearsal_private;
REVOKE ALL ON SCHEMA invoice_rehearsal_private FROM PUBLIC;
\ir fingerprint.sql
CREATE TABLE invoice_rehearsal_private.baseline AS TABLE invoice_probe;
REVOKE ALL ON TABLE invoice_rehearsal_private.baseline FROM PUBLIC;
COMMIT;
SELECT 'PASS' AS result, 'baseline saved inside isolated database' AS check_name;
