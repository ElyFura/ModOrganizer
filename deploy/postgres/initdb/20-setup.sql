-- Owner role and permissions for the FFXIV Mod Organizer.
--
-- Runs automatically on a fresh server (docker-entrypoint-initdb.d) and once more after
-- importing the Supabase data (migrate-from-supabase.ps1). Safe to run any number of
-- times, as the admin, connected to the modorganizer database.
--
-- Model: mo_app owns the schema and every table but cannot log in. Every person gets a
-- login role that is a member of mo_app (add-user.sql). The app switches to mo_app for
-- migrations, so tables created by one person stay changeable by the other.

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'mo_app') THEN
        CREATE ROLE mo_app NOLOGIN;
    END IF;
END $$;

-- Created by the admin so the app never needs the privilege for it.
CREATE EXTENSION IF NOT EXISTS pg_trgm;

ALTER SCHEMA public OWNER TO mo_app;

DO $$
DECLARE
    r record;
BEGIN
    EXECUTE format('GRANT CONNECT, TEMPORARY ON DATABASE %I TO mo_app', current_database());

    -- Tables, views and stand-alone sequences. Sequences that belong to an identity or
    -- serial column follow their table and cannot be reassigned on their own; objects
    -- that belong to an extension stay with it.
    FOR r IN
        SELECT c.oid::regclass AS obj, c.relkind
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public'
          AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f')
          AND NOT EXISTS (SELECT 1 FROM pg_depend d
                          WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid
                            AND d.deptype IN ('e', 'a', 'i'))
    LOOP
        EXECUTE format(
            CASE r.relkind
                WHEN 'v' THEN 'ALTER VIEW %s OWNER TO mo_app'
                WHEN 'm' THEN 'ALTER MATERIALIZED VIEW %s OWNER TO mo_app'
                WHEN 'S' THEN 'ALTER SEQUENCE %s OWNER TO mo_app'
                WHEN 'f' THEN 'ALTER FOREIGN TABLE %s OWNER TO mo_app'
                ELSE 'ALTER TABLE %s OWNER TO mo_app'
            END, r.obj);

        -- Supabase enables row level security from its dashboard. The app does not use
        -- it, and policies naming Supabase roles do not survive the import anyway.
        IF r.relkind IN ('r', 'p') THEN
            EXECUTE format('ALTER TABLE %s DISABLE ROW LEVEL SECURITY', r.obj);
        END IF;
    END LOOP;

    FOR r IN
        SELECT p.oid::regprocedure AS obj
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public'
          AND NOT EXISTS (SELECT 1 FROM pg_depend d
                          WHERE d.classid = 'pg_proc'::regclass AND d.objid = p.oid
                            AND d.deptype = 'e')
    LOOP
        EXECUTE format('ALTER ROUTINE %s OWNER TO mo_app', r.obj);
    END LOOP;
END $$;
