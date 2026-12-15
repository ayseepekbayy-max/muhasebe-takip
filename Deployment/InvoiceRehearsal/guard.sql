-- Shared guard. Execute via psql inside the isolated rehearsal container.
\set ON_ERROR_STOP on
DO $$
BEGIN
    IF current_database() <> 'firmova_invoice_rehearsal'
       OR inet_client_addr() IS NOT NULL THEN
        RAISE EXCEPTION 'FAIL: use the isolated rehearsal database over its Unix socket';
    END IF;
END $$;
