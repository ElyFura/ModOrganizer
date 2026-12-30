using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using ModOrganizer.Core.Storage;
using Npgsql;

namespace ModOrganizer.App.Services;

/// <summary>
/// Live sync over Postgres LISTEN/NOTIFY. One dedicated connection listens on the app's
/// channels; triggers (migration v13) send 'mo_changes' whenever a synced table changes,
/// and mentions and presence ride on their own channels.
///
/// A change triggers a debounced refresh on the UI thread. Coarse-grained but simple, and
/// it covers the multi-user "see partner's changes immediately" need.
/// </summary>
public sealed class RealtimeHub : IAsyncDisposable
{
    public const string ChangesChannel = "mo_changes";
    public const string MentionChannel = "mo_mention";
    public const string PresenceChannel = "mo_presence";

    private readonly IDatabaseConnectionFactory _factory;
    private readonly ILogger<RealtimeHub> _log;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debouncer;
    private readonly List<Action> _handlers = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<bool> _firstAttempt =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task? _loop;
    private bool _everConnected;

    /// <summary>
    /// False while the listen connection is down. Without this the app looked identical
    /// whether it was receiving the other user's changes or had silently stopped hours
    /// ago - the one thing a two-person setup must not leave ambiguous.
    /// </summary>
    public bool IsConnected { get; private set; }

    /// <summary>Raised on the UI thread whenever <see cref="IsConnected"/> changes.</summary>
    public event EventHandler<bool>? ConnectionChanged;

    /// <summary>Every notification (channel, payload). Raised on a background thread.</summary>
    public event Action<string, string>? NotificationReceived;

    public RealtimeHub(IDatabaseConnectionFactory factory, ILogger<RealtimeHub> log)
    {
        _factory = factory;
        _log = log;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _debouncer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _debouncer.Tick += (_, _) =>
        {
            _debouncer.Stop();
            foreach (var h in _handlers)
            {
                try { h(); } catch (Exception ex) { _log.LogWarning(ex, "Realtime handler failed"); }
            }
        };
    }

    /// <summary>Register a callback fired (debounced) when any synced table changes.</summary>
    public void OnAnyChange(Action handler) => _handlers.Add(handler);

    /// <summary>
    /// Starts the listen loop and waits for the first connection attempt. The loop keeps
    /// reconnecting on its own, so false only means "not connected yet".
    /// </summary>
    public async Task<bool> StartAsync()
    {
        _loop ??= Task.Run(() => RunAsync(_cts.Token));
        var first = await Task.WhenAny(_firstAttempt.Task, Task.Delay(TimeSpan.FromSeconds(20)))
            .ConfigureAwait(false);
        return first == _firstAttempt.Task && _firstAttempt.Task.Result;
    }

    private string ListenConnectionString()
    {
        // Outside the pool: this connection lives for the whole session and must not be
        // handed to a query. Keepalive is what makes WaitAsync notice a dead link (standby,
        // WLAN hiccup, server restart) instead of waiting on it forever.
        var b = new NpgsqlConnectionStringBuilder(_factory.ConnectionString)
        {
            Pooling = false,
            KeepAlive = 30,
            TcpKeepAlive = true
        };
        return b.ConnectionString;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var conn = new NpgsqlConnection(ListenConnectionString());
                await conn.OpenAsync(ct).ConfigureAwait(false);
                conn.Notification += (_, e) => OnNotification(e.Channel, e.Payload);

                await using (var cmd = new NpgsqlCommand(
                    $"LISTEN {ChangesChannel}; LISTEN {MentionChannel}; LISTEN {PresenceChannel};", conn))
                {
                    await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                var isReconnect = _everConnected;
                _everConnected = true;
                attempt = 0;
                SetConnected(true);
                _firstAttempt.TrySetResult(true);
                _log.LogInformation(isReconnect ? "Realtime reconnected" : "Realtime listening");

                // Whatever changed while we were away is not replayed, so pull once.
                if (isReconnect) Schedule();

                while (!ct.IsCancellationRequested)
                    await conn.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SetConnected(false);
                _firstAttempt.TrySetResult(false);

                attempt++;
                var delay = TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Min(6, attempt))));
                _log.LogWarning(ex, "Realtime connection lost, retry {N} in {Sec}s", attempt, delay.TotalSeconds);

                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        SetConnected(false);
    }

    private void OnNotification(string channel, string payload)
    {
        if (channel == ChangesChannel) Schedule();

        try { NotificationReceived?.Invoke(channel, payload); }
        catch (Exception ex) { _log.LogWarning(ex, "Notification handler failed for {Channel}", channel); }
    }

    private void SetConnected(bool value)
    {
        if (IsConnected == value) return;
        IsConnected = value;
        _dispatcher.BeginInvoke(() => ConnectionChanged?.Invoke(this, value));
    }

    private void Schedule()
    {
        _dispatcher.BeginInvoke(() =>
        {
            _debouncer.Stop();
            _debouncer.Start();
        });
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _dispatcher.BeginInvoke(() => _debouncer.Stop());
        if (_loop is not null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* shutting down either way */ }
        }
        // _cts deliberately not disposed: a loop that missed the 2s window may still
        // read its token, and the process is about to end anyway.
    }
}
