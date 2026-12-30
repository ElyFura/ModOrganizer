using System.Net.Sockets;
using Dapper;
using ModOrganizer.Core.Auth;
using ModOrganizer.Core.Storage;
using Npgsql;
using Serilog;

namespace ModOrganizer.App.Services;

/// <summary>
/// Login against the app's own Postgres server. Every person has their own Postgres role;
/// the configured connection string names only server and database, and the login dialog
/// supplies user and password. A successful connection is the login.
///
/// The identity behind the role comes from users.db_role, which is how user ids from the
/// Supabase era stay with the same person.
///
/// A connection string that already carries a password (admin, CLI, single user) skips
/// the dialog. The identity is then whatever role that string logs in as.
/// </summary>
public sealed class PostgresAuth : IUserContext
{
    private readonly AppConfig _config;
    private readonly TokenStore _tokens;

    public PostgresAuth(AppConfig config, TokenStore tokens)
    {
        _config = config;
        _tokens = tokens;
        ConnectionString = config.Postgres.ConnectionString;
    }

    /// <summary>The connection string to use for everything, credentials included once known.</summary>
    public string ConnectionString { get; private set; }

    /// <summary>True when the configured string has no password, so the user must log in.</summary>
    public bool NeedsCredentials =>
        string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(_config.Postgres.ConnectionString).Password);

    /// <summary>"host / database", for the login dialog.</summary>
    public string ServerLabel
    {
        get
        {
            var b = new NpgsqlConnectionStringBuilder(_config.Postgres.ConnectionString);
            return string.IsNullOrEmpty(b.Database) ? b.Host ?? "" : $"{b.Host} / {b.Database}";
        }
    }

    public Guid? UserId { get; private set; }
    public string? Email { get; private set; }
    public string? DisplayName { get; private set; }
    public string? DbRole { get; private set; }
    public bool IsAuthenticated => UserId is not null;

    public event EventHandler? UserChanged;

    /// <summary>User name to prefill the login with, so only the password has to be typed.</summary>
    public string SavedUser => _config.Auth.LastUser;

    /// <summary>
    /// Whether the password may be kept across restarts. While false the login is shown on
    /// every start, which is the point of the "Angemeldet bleiben" checkbox.
    /// </summary>
    public bool StaySignedIn
    {
        get => _config.Auth.StaySignedIn;
        private set => _config.Auth.StaySignedIn = value;
    }

    /// <summary>Logs in with the remembered password, if the user allowed keeping it.</summary>
    public async Task<bool> TryRestoreAsync()
    {
        if (!StaySignedIn)
        {
            _tokens.Clear();
            return false;
        }

        var (user, password) = _tokens.TryLoad();
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password)) return false;

        var error = await TryConnectAsync(user, password).ConfigureAwait(false);
        if (error is null)
        {
            Log.Information("Restored login for {User}", user);
            return true;
        }

        Log.Warning("Saved login no longer works: {Error}", error);
        _tokens.Clear();
        return false;
    }

    /// <summary>Returns null on success, otherwise a message for the user.</summary>
    public async Task<string?> SignInAsync(string user, string password, bool staySignedIn)
    {
        user = user.Trim();
        var error = await TryConnectAsync(user, password).ConfigureAwait(false);
        if (error is not null) return error;

        _config.Auth.LastUser = user;
        StaySignedIn = staySignedIn;
        if (staySignedIn) _tokens.Save(user, password);
        else _tokens.Clear();
        TrySaveConfig();
        return null;
    }

    private async Task<string?> TryConnectAsync(string user, string password)
    {
        var b = new NpgsqlConnectionStringBuilder(_config.Postgres.ConnectionString)
        {
            Username = user,
            Password = password
        };

        // Probe without the pool, so a wrong password never lands in a pooled connection.
        var probe = new NpgsqlConnectionStringBuilder(b.ConnectionString) { Pooling = false, Timeout = 10 };

        try
        {
            await using var conn = new NpgsqlConnection(probe.ConnectionString);
            await conn.OpenAsync().ConfigureAwait(false);
            await conn.ExecuteScalarAsync<int>("SELECT 1").ConfigureAwait(false);
            ConnectionString = b.ConnectionString;
            return null;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidPassword)
        {
            return "Falscher Benutzername oder falsches Passwort.";
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidCatalogName)
        {
            return $"Die Datenbank \"{b.Database}\" gibt es auf dem Server nicht.";
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidAuthorizationSpecification)
        {
            return "Der Server lässt diese Anmeldung nicht zu (pg_hba.conf). " + ex.MessageText;
        }
        catch (Exception ex) when (ex is NpgsqlException or SocketException or TimeoutException)
        {
            Log.Warning(ex, "Login connection failed");
            return $"Server {b.Host} nicht erreichbar: {ex.GetBaseException().Message}";
        }
    }

    /// <summary>
    /// Finds the users row for the role we are logged in as, creating one on first login.
    /// Must run after migrations, which add users.db_role.
    /// </summary>
    public async Task ResolveIdentityAsync(DatabaseStore store)
    {
        await using var conn = await store.OpenAsync().ConfigureAwait(false);

        // The colour follows the same palette and hash as the old Supabase signup trigger.
        await conn.ExecuteAsync("""
            INSERT INTO users (id, email, display_name, color_hex, db_role)
            SELECT gen_random_uuid(), NULL, current_user,
                   (ARRAY['#7A5CFA','#FF8A65','#26A69A','#FFB300','#5C6BC0',
                          '#EC407A','#26C6DA','#9CCC65','#AB47BC','#42A5F5'])[
                       1 + (abs(hashtext(current_user::text)) % 10)],
                   current_user
            WHERE NOT EXISTS (SELECT 1 FROM users WHERE db_role = current_user)
            ON CONFLICT (db_role) WHERE db_role IS NOT NULL DO NOTHING
            """).ConfigureAwait(false);

        var row = await conn.QuerySingleAsync<UserRow>("""
            SELECT id AS Id, email AS Email, display_name AS DisplayName, db_role AS DbRole
            FROM users WHERE db_role = current_user
            """).ConfigureAwait(false);

        UserId = row.Id;
        Email = row.Email;
        DbRole = row.DbRole;
        DisplayName = !string.IsNullOrWhiteSpace(row.DisplayName) ? row.DisplayName
                    : !string.IsNullOrWhiteSpace(row.Email) ? row.Email
                    : row.DbRole;

        Log.Information("Signed in as {Name} (role {Role}, id {Id})", DisplayName, DbRole, UserId);
        UserChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Forgets the password but keeps the user name, so the next login only needs the
    /// password. The connection pool is bound to the old credentials, so the caller
    /// restarts the app afterwards.
    /// </summary>
    public void SignOut()
    {
        StaySignedIn = false;
        _tokens.Clear();
        TrySaveConfig();
    }

    /// <summary>Forgets the remembered user name entirely.</summary>
    public void ForgetSavedUser()
    {
        _config.Auth.LastUser = "";
        TrySaveConfig();
    }

    private void TrySaveConfig()
    {
        try { _config.Save(); }
        catch (Exception ex) { Log.Warning(ex, "Could not persist auth preferences"); }
    }

    private sealed class UserRow
    {
        public Guid Id { get; set; }
        public string? Email { get; set; }
        public string? DisplayName { get; set; }
        public string? DbRole { get; set; }
    }
}
