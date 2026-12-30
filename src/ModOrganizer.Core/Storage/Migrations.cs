using Dapper;
using Npgsql;

namespace ModOrganizer.Core.Storage;

internal static class Migrations
{
    public static readonly (int Version, string Sql)[] All =
    {
        // v1: consolidated initial schema (covers SQLite v1-v3 equivalents)
        (1, """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version     INTEGER PRIMARY KEY,
            applied_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        CREATE EXTENSION IF NOT EXISTS pg_trgm;

        CREATE TABLE IF NOT EXISTS roots (
            id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            path          TEXT NOT NULL UNIQUE,
            display_name  TEXT NOT NULL,
            enabled       BOOLEAN NOT NULL DEFAULT TRUE,
            added_at      TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS categories (
            id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            root_id      BIGINT NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
            name         TEXT NOT NULL,
            sort_order   INTEGER NOT NULL DEFAULT 0,
            icon_name    TEXT,
            color_hex    TEXT,
            description  TEXT,
            is_missing   BOOLEAN NOT NULL DEFAULT FALSE,
            UNIQUE (root_id, name)
        );
        CREATE INDEX IF NOT EXISTS idx_categories_root ON categories(root_id);
        CREATE UNIQUE INDEX IF NOT EXISTS idx_categories_root_name_lower
            ON categories(root_id, LOWER(name));

        CREATE TABLE IF NOT EXISTS mods (
            id              BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            category_id     BIGINT NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
            folder_name     TEXT NOT NULL,
            display_name    TEXT,
            comment_md      TEXT,
            created_at      TEXT NOT NULL,
            updated_at      TEXT NOT NULL,
            deleted_at      TEXT,
            is_missing      BOOLEAN NOT NULL DEFAULT FALSE,
            rating          INTEGER NOT NULL DEFAULT 0,
            last_viewed_at  TEXT,
            folder_ctime    TEXT,
            folder_mtime    TEXT,
            created_by      UUID,
            updated_by      UUID,
            UNIQUE (category_id, folder_name)
        );
        CREATE INDEX IF NOT EXISTS idx_mods_category ON mods(category_id);
        CREATE INDEX IF NOT EXISTS idx_mods_deleted  ON mods(deleted_at);
        CREATE INDEX IF NOT EXISTS idx_mods_comment_trgm
            ON mods USING gin (comment_md gin_trgm_ops);

        CREATE TABLE IF NOT EXISTS mod_files (
            id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            mod_id        BIGINT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
            relative_path TEXT NOT NULL,
            kind          INTEGER NOT NULL,
            size_bytes    BIGINT NOT NULL,
            xxhash64      BIGINT,
            mtime         TEXT NOT NULL,
            UNIQUE (mod_id, relative_path)
        );
        CREATE INDEX IF NOT EXISTS idx_mod_files_mod  ON mod_files(mod_id);
        CREATE INDEX IF NOT EXISTS idx_mod_files_kind ON mod_files(kind);
        CREATE INDEX IF NOT EXISTS idx_mod_files_hash ON mod_files(xxhash64);

        CREATE TABLE IF NOT EXISTS thumbnails (
            mod_file_id   BIGINT PRIMARY KEY REFERENCES mod_files(id) ON DELETE CASCADE,
            cache_path    TEXT NOT NULL,
            width         INTEGER NOT NULL,
            height        INTEGER NOT NULL,
            generated_at  TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS tags (
            id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            name         TEXT NOT NULL,
            color_hex    TEXT,
            description  TEXT
        );
        CREATE UNIQUE INDEX IF NOT EXISTS idx_tags_name_lower ON tags(LOWER(name));

        CREATE TABLE IF NOT EXISTS mod_tags (
            mod_id     BIGINT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
            tag_id     BIGINT NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
            added_at   TEXT NOT NULL,
            added_by   UUID,
            PRIMARY KEY (mod_id, tag_id)
        );
        CREATE INDEX IF NOT EXISTS idx_mod_tags_tag ON mod_tags(tag_id);

        CREATE TABLE IF NOT EXISTS mod_links (
            id        BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            mod_id    BIGINT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
            url       TEXT NOT NULL,
            title     TEXT,
            domain    TEXT,
            kind      INTEGER NOT NULL DEFAULT 0,
            added_at  TEXT NOT NULL,
            added_by  UUID
        );
        CREATE INDEX IF NOT EXISTS idx_mod_links_mod ON mod_links(mod_id);

        CREATE TABLE IF NOT EXISTS health_issues (
            id          BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            mod_id      BIGINT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
            kind        INTEGER NOT NULL,
            severity    INTEGER NOT NULL,
            detail      TEXT,
            resolved_at TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_health_mod ON health_issues(mod_id);

        CREATE TABLE IF NOT EXISTS action_log (
            id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            ts           TEXT NOT NULL,
            action       INTEGER NOT NULL,
            mod_id       BIGINT,
            user_id      UUID,
            from_path    TEXT,
            to_path      TEXT,
            tx_id        TEXT NOT NULL,
            payload_json TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_action_log_tx ON action_log(tx_id);
        CREATE INDEX IF NOT EXISTS idx_action_log_ts ON action_log(ts);

        CREATE TABLE IF NOT EXISTS pmp_meta (
            mod_file_id  BIGINT PRIMARY KEY REFERENCES mod_files(id) ON DELETE CASCADE,
            name         TEXT,
            author       TEXT,
            version      TEXT,
            description  TEXT,
            website      TEXT,
            raw_json     TEXT,
            parsed_at    TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS pmp_groups (
            id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            mod_file_id  BIGINT NOT NULL REFERENCES mod_files(id) ON DELETE CASCADE,
            name         TEXT NOT NULL,
            type         TEXT,
            option_json  TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_pmp_groups_file ON pmp_groups(mod_file_id);

        CREATE TABLE IF NOT EXISTS pmp_game_paths (
            id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            mod_file_id  BIGINT NOT NULL REFERENCES mod_files(id) ON DELETE CASCADE,
            game_path    TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_pmp_paths_file ON pmp_game_paths(mod_file_id);
        CREATE INDEX IF NOT EXISTS idx_pmp_paths_path ON pmp_game_paths(game_path);

        CREATE TABLE IF NOT EXISTS pmp_previews (
            mod_file_id  BIGINT PRIMARY KEY REFERENCES mod_files(id) ON DELETE CASCADE,
            cache_path   TEXT NOT NULL,
            extracted_at TEXT NOT NULL
        );
        """),

        // v2: multi-user tables (users mirror, mod_comments thread, smart_collections)
        (2, """
        CREATE TABLE IF NOT EXISTS users (
            id            UUID PRIMARY KEY,
            email         TEXT,
            display_name  TEXT,
            color_hex     TEXT,
            created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS mod_comments (
            id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            mod_id     BIGINT NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
            user_id    UUID REFERENCES users(id) ON DELETE SET NULL,
            body_md    TEXT NOT NULL,
            created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        CREATE INDEX IF NOT EXISTS idx_mod_comments_mod ON mod_comments(mod_id);

        CREATE TABLE IF NOT EXISTS smart_collections (
            id           BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            owner_id     UUID REFERENCES users(id) ON DELETE SET NULL,
            name         TEXT NOT NULL,
            filter_json  TEXT NOT NULL,
            created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );
        """),

        // v3: Drop CITEXT from existing DBs — Npgsql 8 doesn't auto-map this extension type.
        //     Idempotent: only alters if the column is still CITEXT.
        (3, """
        DO $$
        BEGIN
            IF EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'categories' AND column_name = 'name'
                  AND udt_name = 'citext'
            ) THEN
                ALTER TABLE categories ALTER COLUMN name TYPE TEXT;
            END IF;

            IF EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_name = 'tags' AND column_name = 'name'
                  AND udt_name = 'citext'
            ) THEN
                ALTER TABLE tags DROP CONSTRAINT IF EXISTS tags_name_key;
                ALTER TABLE tags ALTER COLUMN name TYPE TEXT;
            END IF;
        END $$;

        CREATE UNIQUE INDEX IF NOT EXISTS idx_tags_name_lower
            ON tags(LOWER(name));
        CREATE UNIQUE INDEX IF NOT EXISTS idx_categories_root_name_lower
            ON categories(root_id, LOWER(name));
        """),

        // v4: enable Supabase realtime for tables we want to push-sync
        (4, """
        DO $$
        DECLARE
            t TEXT;
            tables TEXT[] := ARRAY['mods','categories','tags','mod_tags','mod_links','mod_comments','action_log'];
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_publication WHERE pubname = 'supabase_realtime') THEN
                FOREACH t IN ARRAY tables LOOP
                    BEGIN
                        EXECUTE format('ALTER PUBLICATION supabase_realtime ADD TABLE public.%I', t);
                    EXCEPTION
                        WHEN duplicate_object THEN NULL;
                        WHEN insufficient_privilege THEN NULL;
                    END;
                END LOOP;
            END IF;
        END $$;
        """),

        // v5: auto-mirror auth.users → public.users on signup so activity feed
        //     shows display names. Idempotent.
        (5, """
        CREATE OR REPLACE FUNCTION public.handle_new_user()
        RETURNS trigger
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = public
        AS $$
        DECLARE
            color_palette text[] := ARRAY['#7A5CFA','#FF8A65','#26A69A','#FFB300','#5C6BC0',
                                          '#EC407A','#26C6DA','#9CCC65','#AB47BC','#42A5F5'];
            picked text;
        BEGIN
            picked := color_palette[1 + (abs(hashtext(NEW.email::text)) % array_length(color_palette, 1))];
            INSERT INTO public.users (id, email, display_name, color_hex)
            VALUES (
                NEW.id,
                NEW.email,
                COALESCE(NEW.raw_user_meta_data->>'display_name', NEW.email),
                picked
            )
            ON CONFLICT (id) DO NOTHING;
            RETURN NEW;
        END;
        $$;

        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'auth') THEN
                BEGIN
                    DROP TRIGGER IF EXISTS on_auth_user_created ON auth.users;
                    CREATE TRIGGER on_auth_user_created
                        AFTER INSERT ON auth.users
                        FOR EACH ROW EXECUTE PROCEDURE public.handle_new_user();
                EXCEPTION
                    WHEN insufficient_privilege THEN NULL;
                END;

                -- Backfill any existing auth users
                INSERT INTO public.users (id, email, display_name, color_hex)
                SELECT u.id, u.email,
                       COALESCE(u.raw_user_meta_data->>'display_name', u.email),
                       (ARRAY['#7A5CFA','#FF8A65','#26A69A','#FFB300','#5C6BC0',
                              '#EC407A','#26C6DA','#9CCC65','#AB47BC','#42A5F5'])[
                           1 + (abs(hashtext(u.email::text)) % 10)]
                FROM auth.users u
                ON CONFLICT (id) DO NOTHING;
            END IF;
        END $$;
        """),

        // v6: per-user Penumbra snapshot — collections + per-mod active/imported state
        (6, """
        CREATE TABLE IF NOT EXISTS penumbra_user_state (
            user_id      UUID PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
            payload_json TEXT NOT NULL,
            updated_at   TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_publication WHERE pubname = 'supabase_realtime') THEN
                BEGIN
                    ALTER PUBLICATION supabase_realtime ADD TABLE public.penumbra_user_state;
                EXCEPTION
                    WHEN duplicate_object THEN NULL;
                    WHEN insufficient_privilege THEN NULL;
                END;
            END IF;
        END $$;
        """),

        // v7: indexes for the gallery query and the mod search.
        //
        // The gallery aggregates mod_files by (mod_id, kind) and picks a primary image by
        // (mod_id, kind, relative_path). Separate single-column indexes on mod_id and kind
        // meant Postgres had to filter after the index scan on every one of them.
        //
        // Search moved from LIKE (case-sensitive — "akari" never matched "Akari Catsuit")
        // to ILIKE '%…%', which only uses an index if it is a trigram index.
        (7, """
        CREATE INDEX IF NOT EXISTS idx_mod_files_mod_kind
            ON mod_files(mod_id, kind);
        CREATE INDEX IF NOT EXISTS idx_mod_files_mod_kind_path
            ON mod_files(mod_id, kind, relative_path);

        CREATE INDEX IF NOT EXISTS idx_mods_folder_name_trgm
            ON mods USING gin (folder_name gin_trgm_ops);
        CREATE INDEX IF NOT EXISTS idx_mods_display_name_trgm
            ON mods USING gin (display_name gin_trgm_ops);

        -- The gallery always filters live mods; a partial index keeps it small.
        CREATE INDEX IF NOT EXISTS idx_mods_live_category
            ON mods(category_id) WHERE deleted_at IS NULL;
        """),

        // v8: per-user root paths.
        //
        // A root used to be one absolute path shared by everyone, so a second user on a
        // different PC saw the first user's drive letters and every scan died with
        // "Root path 'E:\...' does not exist". The folder itself is the same (synced via
        // Nextcloud) — only where it is mounted differs.
        //
        // So a root is now the *logical* library ("Dawntrail"), and each user maps it to
        // their own local folder. Categories, mods, tags and comments keep hanging off the
        // logical root, which is what makes the library shared in the first place.
        //
        // roots.path stays as the creator's original path: it is the fallback for
        // single-user/offline use and the hint used to auto-adopt a mapping on the machine
        // it was created on.
        (8, """
        CREATE TABLE IF NOT EXISTS root_paths (
            root_id   BIGINT NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
            user_id   UUID   NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            path      TEXT   NOT NULL,
            enabled   BOOLEAN NOT NULL DEFAULT TRUE,
            added_at  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
            PRIMARY KEY (root_id, user_id)
        );
        CREATE INDEX IF NOT EXISTS idx_root_paths_user ON root_paths(user_id);

        -- Resolves a root to the folder THIS user has it mounted at.
        -- NULL means "this user has not mapped that root" — callers must then skip it
        -- rather than fall back to someone else's drive letter, which is the whole bug.
        -- A NULL user (offline / CLI) falls back to the root's original path.
        CREATE OR REPLACE FUNCTION mo_root_path(p_root BIGINT, p_user UUID)
        RETURNS TEXT
        LANGUAGE sql
        STABLE
        AS $$
            SELECT CASE
                WHEN p_user IS NULL THEN (SELECT path FROM roots WHERE id = p_root)
                ELSE (SELECT path FROM root_paths WHERE root_id = p_root AND user_id = p_user)
            END
        $$;

        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_publication WHERE pubname = 'supabase_realtime') THEN
                BEGIN
                    ALTER PUBLICATION supabase_realtime ADD TABLE public.root_paths;
                EXCEPTION
                    WHEN duplicate_object THEN NULL;
                    WHEN insufficient_privilege THEN NULL;
                END;
            END IF;
        END $$;
        """),

        // v9: remember *when* a mod went missing, and who noticed.
        //
        // is_missing alone is a bare flag: it cannot tell "deleted five minutes ago on the
        // other PC, Nextcloud has not caught up" from "gone for two weeks". With two people
        // syncing the same folder that difference decides whether a cleanup is safe, so the
        // timestamp is what the UI offers to filter on before anything gets removed.
        (9, """
        ALTER TABLE mods ADD COLUMN IF NOT EXISTS missing_since TIMESTAMPTZ;
        ALTER TABLE mods ADD COLUMN IF NOT EXISTS missing_by    UUID REFERENCES users(id) ON DELETE SET NULL;

        -- Backfill: mods already flagged missing get a timestamp so they are not treated
        -- as "just vanished" the moment this ships.
        UPDATE mods SET missing_since = NOW() WHERE is_missing = TRUE AND missing_since IS NULL;

        -- The missing list is a small slice of a large table.
        CREATE INDEX IF NOT EXISTS idx_mods_missing
            ON mods(category_id, missing_since) WHERE is_missing = TRUE AND deleted_at IS NULL;
        """),

        // v10: how deep a library nests its mods.
        //
        // The scanner assumed exactly root/category/mod. That fits the Dawntrail library,
        // but the pose library nests further - Solo/NSFW/Sitzend/<pose> - and the fixed
        // model turned "NSFW" into a single mod holding 574 images.
        //
        // Auto-detection cannot simply be turned on everywhere: Dawntrail has a stray
        // .ttmp2 lying directly in a category folder and modder folders that hold nothing
        // but sub-folders, so the same rule would tear a working library apart. Hence a
        // per-library switch instead of a global change.
        //
        // scan_mode_dirty marks a library whose structure was just reinterpreted. The next
        // scan then skips the "too much vanished at once" guard, which would otherwise
        // mistake the deliberate rebuild for a half-finished sync.
        (10, """
        ALTER TABLE roots ADD COLUMN IF NOT EXISTS scan_mode       TEXT    NOT NULL DEFAULT 'fixed';
        ALTER TABLE roots ADD COLUMN IF NOT EXISTS scan_mode_dirty BOOLEAN NOT NULL DEFAULT FALSE;
        """),

        // v11: .pose files get their own kind (5).
        //
        // They used to fall into "Other", so a pose pack showed no content at all on its
        // card. The classification lives in code, but a scan only rewrites files whose size
        // or timestamp changed - and these did not - so the existing rows have to be
        // relabelled here. One statement, and it fixes every client at once.
        (11, """
        UPDATE mod_files SET kind = 5
        WHERE kind <> 5 AND lower(relative_path) LIKE '%.pose';
        """),

        // v12: folders a library leaves alone.
        //
        // One synced tree can hold things that belong to different libraries. After the
        // Nextcloud reorganisation every category sits under one "Mods" folder, poses
        // included - but poses want their own library, with its own nesting and its own
        // sidebar, not 1500 extra entries in the gear library.
        //
        // The path is stored relative to the root and separator-normalised to '/', so the
        // same row means the same folder on a machine that mounts the tree elsewhere.
        // That is the whole point: the ignore list is shared, like every other decision
        // about a library, while the mount point stays per user.
        (12, """
        CREATE TABLE IF NOT EXISTS root_ignores (
            root_id       BIGINT NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
            relative_path TEXT   NOT NULL,
            added_at      TEXT   NOT NULL,
            PRIMARY KEY (root_id, relative_path)
        );
        """),

        // v13: plain Postgres instead of Supabase.
        //
        // Supabase paused the free project whenever it saw too little traffic, and with it
        // went login, realtime and the database itself. Everything the app needs from it
        // exists in Postgres already:
        //
        // - Identity: each person logs in with their own Postgres role. users.db_role links
        //   that role to the existing user row, so ids from the Supabase era (and with them
        //   comments, root paths, Penumbra state) stay attached to the same person.
        // - Realtime: statement-level triggers send NOTIFY 'mo_changes' with the table name;
        //   every client LISTENs on one dedicated connection. Statement-level on purpose: a
        //   scan touching 2000 rows is one notification, not 2000.
        // - Presence: a heartbeat table instead of a presence channel. A row older than the
        //   heartbeat window simply counts as offline, so a crashed client cleans itself up.
        (13, """
        ALTER TABLE users ADD COLUMN IF NOT EXISTS db_role TEXT;
        CREATE UNIQUE INDEX IF NOT EXISTS idx_users_db_role
            ON users(db_role) WHERE db_role IS NOT NULL;

        CREATE TABLE IF NOT EXISTS user_presence (
            user_id        UUID PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
            display_name   TEXT NOT NULL,
            email          TEXT NOT NULL DEFAULT '',
            viewing_mod_id BIGINT,
            last_seen      TIMESTAMPTZ NOT NULL DEFAULT NOW()
        );

        CREATE OR REPLACE FUNCTION mo_notify_change()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            PERFORM pg_notify('mo_changes', TG_TABLE_NAME);
            RETURN NULL;
        END;
        $$;

        DO $$
        DECLARE
            t TEXT;
        BEGIN
            FOREACH t IN ARRAY ARRAY['roots','root_paths','root_ignores','categories','mods',
                                     'tags','mod_tags','mod_links','mod_comments','action_log',
                                     'penumbra_user_state'] LOOP
                EXECUTE format('DROP TRIGGER IF EXISTS mo_notify_change ON public.%I', t);
                EXECUTE format(
                    'CREATE TRIGGER mo_notify_change '
                    'AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON public.%I '
                    'FOR EACH STATEMENT EXECUTE FUNCTION mo_notify_change()', t);
            END LOOP;
        END $$;
        """),

        // v14: .jfif (and the other JPEG aliases) are images.
        //
        // Chrome and Discord save downloads as .jfif, Explorer shows them as "JPG", and the
        // scanner filed them under Other - so those mods had no preview although a JPEG sat
        // right in the folder. Same story as .pose in v11: a scan only rewrites files whose
        // size or timestamp changed, so the existing rows are relabelled here.
        (14, """
        UPDATE mod_files SET kind = 3
        WHERE kind <> 3 AND lower(relative_path) ~ '\.(jfif|jpe|pjpeg|pjp)$';
        """),
    };

    public static int CurrentVersion(NpgsqlConnection conn)
    {
        try
        {
            return conn.ExecuteScalar<int?>(
                "SELECT COALESCE(MAX(version), 0) FROM schema_migrations") ?? 0;
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01") // undefined_table
        {
            return 0;
        }
    }

    /// <summary>
    /// Arbitrary but fixed: any two clients only need to agree on the same number to
    /// serialise against each other.
    /// </summary>
    private const long MigrationLockKey = 0x4D4F444F52473031; // "MODORG01"

    public static void Apply(NpgsqlConnection conn)
    {
        // Every client applies migrations on startup, so two people launching the app at
        // the same moment run the same DDL concurrently. Today's migrations are all
        // idempotent, but one that is not would corrupt the schema - and a session-level
        // advisory lock costs a single round trip to rule that out for good.
        Execute(conn, $"SELECT pg_advisory_lock({MigrationLockKey})");

        // On a self-hosted server every person logs in with their own role, and all of
        // them are members of mo_app, which owns the schema. Without switching to it, a
        // migration run by one person would create tables owned by that person, and the
        // other could no longer alter them.
        var switchedRole = false;
        try
        {
            if (ShouldUseOwnerRole(conn))
            {
                Execute(conn, $"SET ROLE {OwnerRole}");
                switchedRole = true;
            }
            ApplyPending(conn);
        }
        finally
        {
            if (switchedRole)
            {
                try { Execute(conn, "RESET ROLE"); }
                catch { /* the role dies with the session anyway */ }
            }
            try { Execute(conn, $"SELECT pg_advisory_unlock({MigrationLockKey})"); }
            catch { /* the lock dies with the session anyway */ }
        }
    }

    /// <summary>The group role that owns the app's schema on a self-hosted server.</summary>
    public const string OwnerRole = "mo_app";

    private static bool ShouldUseOwnerRole(NpgsqlConnection conn) =>
        // CASE, not AND: pg_has_role throws for a role that does not exist, and SQL does
        // not promise to evaluate AND left to right.
        conn.ExecuteScalar<bool>($"""
            SELECT CASE
                WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{OwnerRole}')
                THEN current_user <> '{OwnerRole}' AND pg_has_role(current_user, '{OwnerRole}', 'MEMBER')
                ELSE FALSE
            END
            """);

    private static void Execute(NpgsqlConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static void ApplyPending(NpgsqlConnection conn)
    {
        var current = CurrentVersion(conn);
        foreach (var (version, sql) in All)
        {
            if (version <= current) continue;

            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            using (var bump = conn.CreateCommand())
            {
                bump.Transaction = tx;
                bump.CommandText = "INSERT INTO schema_migrations(version) VALUES (@v) ON CONFLICT DO NOTHING";
                bump.Parameters.AddWithValue("v", version);
                bump.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
