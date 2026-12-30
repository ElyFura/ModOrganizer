-- Adds one person. Run as the admin, connected to the modorganizer database:
--
--   docker exec -i mo-postgres psql -U postgres -d modorganizer -v ON_ERROR_STOP=1 \
--       -v name=ely -v password='<passwort>' -v email='<email aus Supabase>' < add-user.sql
--
-- name      Login name for the app (lower case, no spaces)
-- password  Their password for the app
-- email     The email they used with Supabase. It links the new login to their existing
--           user row, so comments, root paths and Penumbra state stay theirs. For a new
--           person pass email=''; the app creates their row on first login.

CREATE ROLE :"name" LOGIN PASSWORD :'password' IN ROLE mo_app;

-- On a brand-new server the app has not created its tables yet; nothing to link then.
SELECT to_regclass('public.users') IS NOT NULL AS can_link \gset

\if :can_link
    -- Right after the Supabase import the app has not run migration v13 yet. Same
    -- statements as there, so it finds them already done.
    ALTER TABLE users ADD COLUMN IF NOT EXISTS db_role TEXT;
    CREATE UNIQUE INDEX IF NOT EXISTS idx_users_db_role
        ON users(db_role) WHERE db_role IS NOT NULL;

    UPDATE users
    SET db_role = :'name'
    WHERE :'email' <> ''
      AND lower(email) = lower(:'email')
      AND db_role IS NULL;

    -- One row: linked. No row: the app will create a fresh user on first login.
    SELECT id, email, display_name, db_role FROM users WHERE db_role = :'name';
\else
    \echo 'Noch keine App-Tabellen mit db_role: die App legt den Benutzer beim ersten Anmelden an.'
\endif
