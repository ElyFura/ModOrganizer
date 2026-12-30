using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using ModOrganizer.Core.Auth;
using ModOrganizer.Core.Comments;
using ModOrganizer.Core.Storage;

namespace ModOrganizer.App.Services;

/// <summary>
/// Sends and receives @mentions over NOTIFY on <see cref="RealtimeHub.MentionChannel"/>.
/// Everyone listens on the same channel; the payload names its target and each client
/// keeps only what is addressed to it. Fine for a handful of users, and it needs no
/// per-user channel names.
/// </summary>
public sealed class MentionBroadcaster : IAsyncDisposable
{
    // NOTIFY payloads must stay under 8000 bytes; a snippet is a preview, not the comment.
    private const int MaxSnippetChars = 400;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly DatabaseStore _db;
    private readonly IUserContext _user;
    private readonly RealtimeHub _hub;
    private readonly ILogger<MentionBroadcaster> _log;
    private bool _started;

    public event EventHandler<MentionPayload>? MentionReceived;

    public MentionBroadcaster(DatabaseStore db, IUserContext user, RealtimeHub hub, ILogger<MentionBroadcaster> log)
    {
        _db = db;
        _user = user;
        _hub = hub;
        _log = log;
    }

    public Task StartAsync()
    {
        if (_started || _user.UserId is null) return Task.CompletedTask;
        _started = true;
        _hub.NotificationReceived += OnNotification;
        _log.LogInformation("Listening for mentions for {Uid}", _user.UserId);
        return Task.CompletedTask;
    }

    private void OnNotification(string channel, string payload)
    {
        if (channel != RealtimeHub.MentionChannel || _user.UserId is not Guid self) return;
        try
        {
            var env = JsonSerializer.Deserialize<Envelope>(payload, Json);
            if (env is null || env.TargetUserId != self) return;

            MentionReceived?.Invoke(this, new MentionPayload
            {
                FromUserId = env.FromUserId,
                FromName = env.FromName,
                ModId = env.ModId,
                ModName = env.ModName,
                Snippet = env.Snippet,
                At = env.At
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to handle mention payload");
        }
    }

    public async Task SendAsync(IEnumerable<MentionedUser> targets, MentionPayload payload)
    {
        var snippet = payload.Snippet.Length > MaxSnippetChars
            ? payload.Snippet[..MaxSnippetChars] + "…"
            : payload.Snippet;

        foreach (var t in targets)
        {
            if (t.UserId == _user.UserId) continue; // don't notify yourself
            try
            {
                var body = JsonSerializer.Serialize(new Envelope
                {
                    TargetUserId = t.UserId,
                    FromUserId = payload.FromUserId,
                    FromName = payload.FromName,
                    ModId = payload.ModId,
                    ModName = payload.ModName,
                    Snippet = snippet,
                    At = payload.At
                }, Json);

                await using var conn = await _db.OpenAsync().ConfigureAwait(false);
                await conn.ExecuteAsync("SELECT pg_notify(@ch, @body)",
                    new { ch = RealtimeHub.MentionChannel, body }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Mention send failed for {User}", t.DisplayName);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _hub.NotificationReceived -= OnNotification;
        return ValueTask.CompletedTask;
    }

    private sealed class Envelope
    {
        public Guid TargetUserId { get; set; }
        public string FromUserId { get; set; } = "";
        public string FromName { get; set; } = "";
        public long ModId { get; set; }
        public string ModName { get; set; } = "";
        public string Snippet { get; set; } = "";
        public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    }
}

public sealed class MentionPayload
{
    public string FromUserId { get; set; } = "";
    public string FromName { get; set; } = "";
    public long ModId { get; set; }
    public string ModName { get; set; } = "";
    public string Snippet { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}
