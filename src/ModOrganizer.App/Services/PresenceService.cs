using System.Windows.Threading;
using Dapper;
using Microsoft.Extensions.Logging;
using ModOrganizer.Core.Auth;
using ModOrganizer.Core.Storage;

namespace ModOrganizer.App.Services;

/// <summary>
/// Who is online and which mod they are looking at. Each client keeps a row in
/// user_presence fresh with a heartbeat; a row older than <see cref="StaleAfter"/> counts
/// as offline, so a client that crashed or lost its network drops out by itself.
/// Changes that matter right away (joining, leaving, opening a mod) also send NOTIFY on
/// <see cref="RealtimeHub.PresenceChannel"/>, so the other side does not wait for the poll.
/// </summary>
public sealed class PresenceService : IAsyncDisposable
{
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(45);

    private readonly DatabaseStore _db;
    private readonly IUserContext _user;
    private readonly RealtimeHub _hub;
    private readonly ILogger<PresenceService> _log;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();

    private Dictionary<Guid, PresenceState> _users = new();
    private long? _viewingModId;
    private Task? _loop;
    private bool _started;

    public event EventHandler? StateChanged;

    public PresenceService(DatabaseStore db, IUserContext user, RealtimeHub hub, ILogger<PresenceService> log)
    {
        _db = db;
        _user = user;
        _hub = hub;
        _log = log;
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public IReadOnlyDictionary<Guid, PresenceState> OnlineUsers
    {
        get { lock (_gate) return _users; }
    }

    /// <summary>The current user's id, so the UI can mark "you" among the online users.</summary>
    public Guid? SelfId => _user.UserId;

    public async Task StartAsync()
    {
        if (_started || _user.UserId is null) return;
        _started = true;

        _hub.NotificationReceived += OnNotification;
        await TrackSelfAsync(notify: true).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);

        // A plain background loop rather than a DispatcherTimer: StartAsync runs on the
        // thread pool, and a DispatcherTimer created there never ticks.
        _loop = Task.Run(() => HeartbeatLoopAsync(_cts.Token));
        _log.LogInformation("Presence started for user {Uid}", _user.UserId);
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Heartbeat);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await TrackSelfAsync(notify: false).ConfigureAwait(false);
                await RefreshAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task SetViewingModAsync(long? modId)
    {
        if (_viewingModId == modId) return;
        _viewingModId = modId;
        if (_started) await TrackSelfAsync(notify: true).ConfigureAwait(false);
    }

    private void OnNotification(string channel, string payload)
    {
        if (channel == RealtimeHub.PresenceChannel) _ = RefreshAsync();
    }

    private async Task TrackSelfAsync(bool notify)
    {
        if (_user.UserId is not Guid uid) return;
        try
        {
            await using var conn = await _db.OpenAsync().ConfigureAwait(false);
            await conn.ExecuteAsync("""
                INSERT INTO user_presence (user_id, display_name, email, viewing_mod_id, last_seen)
                VALUES (@uid, @name, @email, @mod, NOW())
                ON CONFLICT (user_id) DO UPDATE
                SET display_name   = EXCLUDED.display_name,
                    email          = EXCLUDED.email,
                    viewing_mod_id = EXCLUDED.viewing_mod_id,
                    last_seen      = NOW()
                """, new
            {
                uid,
                name = _user.DisplayName ?? _user.Email ?? "?",
                email = _user.Email ?? "",
                mod = _viewingModId
            }).ConfigureAwait(false);

            if (notify)
                await conn.ExecuteAsync("SELECT pg_notify(@ch, @uid)",
                    new { ch = RealtimeHub.PresenceChannel, uid = uid.ToString() }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Presence heartbeat failed");
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            await using var conn = await _db.OpenAsync().ConfigureAwait(false);
            var rows = await conn.QueryAsync<PresenceRow>("""
                SELECT user_id AS UserId, display_name AS DisplayName, email AS Email,
                       viewing_mod_id AS ViewingModId
                FROM user_presence
                WHERE last_seen > NOW() - make_interval(secs => @stale)
                """, new { stale = StaleAfter.TotalSeconds }).ConfigureAwait(false);

            var fresh = rows.ToDictionary(
                r => r.UserId,
                r => new PresenceState(r.UserId, r.DisplayName, r.Email, r.ViewingModId));

            lock (_gate) _users = fresh;
            _ = _dispatcher.BeginInvoke(() => StateChanged?.Invoke(this, EventArgs.Empty));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Presence refresh failed");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _hub.NotificationReceived -= OnNotification;
        if (!_started || _user.UserId is not Guid uid) return;

        // Leave right away instead of lingering for StaleAfter on the other screen.
        try
        {
            await using var conn = await _db.OpenAsync().ConfigureAwait(false);
            await conn.ExecuteAsync("DELETE FROM user_presence WHERE user_id = @uid", new { uid })
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await conn.ExecuteAsync("SELECT pg_notify(@ch, @uid)",
                    new { ch = RealtimeHub.PresenceChannel, uid = uid.ToString() })
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch { /* the row goes stale on its own */ }
    }

    private sealed class PresenceRow
    {
        public Guid UserId { get; set; }
        public string DisplayName { get; set; } = "";
        public string Email { get; set; } = "";
        public long? ViewingModId { get; set; }
    }
}

public sealed record PresenceState(Guid UserId, string DisplayName, string Email, long? ViewingModId);
