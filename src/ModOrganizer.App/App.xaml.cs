using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModOrganizer.App.Services;
using ModOrganizer.App.ViewModels;
using ModOrganizer.Core.Archive;
using ModOrganizer.Core.Auth;
using ModOrganizer.Core.Categories;
using ModOrganizer.Core.Collections;
using ModOrganizer.Core.Comments;
using ModOrganizer.Core.Duplicates;
using ModOrganizer.Core.Health;
using ModOrganizer.Core.Import;
using ModOrganizer.Core.Links;
using ModOrganizer.Core.Management;
using ModOrganizer.Core.Penumbra;
using ModOrganizer.Core.Pmp;
using ModOrganizer.Core.Queries;
using ModOrganizer.Core.Scanning;
using ModOrganizer.Core.Storage;
using ModOrganizer.Core.Tagging;
using Serilog;

namespace ModOrganizer.App;

public partial class App : Application
{
    private IHost? _host;

    private static string LogFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "FFXIVModOrganizer", "logs");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Before anything else: this instance may only exist to replace the old build.
        // No config, no database, no window - just copy and restart.
        if (e.Args.Length >= 3 && e.Args[0] == Services.UpdateService.FinishSwitch)
        {
            var error = Services.UpdateService.FinishUpdate(
                e.Args[1], int.TryParse(e.Args[2], out var pid) ? pid : -1);

            if (error is not null)
                MessageBox.Show("Das Update konnte nicht abgeschlossen werden:\n\n" + error,
                    "Update fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);

            Shutdown();
            return;
        }

        // Leftovers from a previous update are of no use once we are running.
        Services.UpdateService.CleanUp();

        // CRITICAL: stay alive between LoginWindow.Close and MainWindow.Show —
        // otherwise WPF sees "zero windows" for a tick and shuts the app down.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        Directory.CreateDirectory(LogFolder);

        // Configured before the host: the login runs before it exists and its failures
        // are exactly what the log is needed for.
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Debug()
            .WriteTo.File(Path.Combine(LogFolder, "app-.log"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        DispatcherUnhandledException += (s, args) =>
        {
            Log.Error(args.Exception, "Unhandled dispatcher exception");
            MessageBox.Show(args.Exception.ToString(), "Unerwarteter Fehler",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            Log.Error(args.ExceptionObject as Exception, "Unhandled AppDomain exception");
            if (args.ExceptionObject is Exception ex)
                MessageBox.Show(ex.ToString(), "Fataler Fehler",
                    MessageBoxButton.OK, MessageBoxImage.Error);
        };
        TaskScheduler.UnobservedTaskException += (s, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        var config = AppConfig.Load();
        if (!config.IsValid)
        {
            var dlg = new Views.ConfigSetupWindow(config);
            if (dlg.ShowDialog() != true)
            {
                Shutdown();
                return;
            }
            config.Save();
        }

        // Phase A: log in. Each person has their own Postgres role, so the credentials
        // have to be known before the connection pool can be built. Shown whenever there
        // is no remembered password; with "Angemeldet bleiben" off (the default) that is
        // every start, with the user name prefilled.
        var tokens = new TokenStore();
        var auth = new PostgresAuth(config, tokens);
        if (auth.NeedsCredentials && !await auth.TryRestoreAsync())
        {
            var login = new Views.LoginWindow(auth);
            if (login.ShowDialog() != true)
            {
                Shutdown();
                return;
            }
        }

        _host = Host.CreateDefaultBuilder()
            .UseSerilog()
            .ConfigureServices(services =>
            {
                services.AddSingleton(config);
                services.AddSingleton<IDatabaseConnectionFactory>(_ =>
                    new PostgresConnectionFactory(auth.ConnectionString));
                services.AddSingleton<DatabaseStore>();

                services.AddSingleton(tokens);
                services.AddSingleton(auth);
                services.AddSingleton<IUserContext>(auth);
                services.AddSingleton<RealtimeHub>();

                services.AddSingleton<ModLibraryService>();
                services.AddSingleton<ModDetailQuery>();
                services.AddSingleton<RootService>();

                // Shared by every service that writes into a mod root, so the filesystem
                // watcher can ignore changes the app made itself.
                services.AddSingleton<FileSystemActivityGate>();
                services.AddSingleton<StatsService>();
                services.AddSingleton<ActivityFeedService>();
                services.AddSingleton<PmpInspector>(_ => new PmpInspector());
                services.AddSingleton<ModScanner>();
                services.AddSingleton<ImportService>();

                services.AddSingleton<CategoryService>();
                services.AddSingleton<RenameService>();
                services.AddSingleton<UndoService>();
                services.AddTransient<Views.HistoryWindow>();
                services.AddSingleton<Services.HtmlCatalogExporter>();
                services.AddSingleton<SmartCollectionService>();
                services.AddSingleton<PenumbraService>();
                services.AddSingleton<PenumbraSyncService>();
                services.AddSingleton<PenumbraWatcher>();
                services.AddSingleton<UpdateService>();
                services.AddSingleton<MoveService>();
                services.AddSingleton<ArchiveService>(_ => new ArchiveService());
                services.AddSingleton<DeleteService>();
                services.AddSingleton<TagService>();
                services.AddSingleton<LinkService>();
                services.AddSingleton<CommentService>();
                services.AddSingleton<ModCommentService>();
                services.AddSingleton<ModOrganizer.Core.Comments.MentionResolver>();
                services.AddSingleton<MentionBroadcaster>();
                services.AddSingleton<ToastHost>();
                services.AddSingleton<PresenceService>();
                services.AddSingleton<HealthChecker>();
                services.AddSingleton<DuplicateFinder>();
                services.AddSingleton<RootWatcher>();

                services.AddSingleton<ThumbnailCache>();
                services.AddSingleton<ModDetailViewModelFactory>();
                services.AddTransient<CategoryManagerViewModel>();
                services.AddSingleton<UserProfileService>();
                services.AddTransient<RootSettingsViewModel>();

                services.AddSingleton<MainViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.StartAsync();

        try
        {
            var store = _host.Services.GetRequiredService<DatabaseStore>();
            store.Initialize();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to initialize DB");
            MessageBox.Show(
                $"Konnte keine Verbindung zu Postgres herstellen.\n\n{ex.Message}\n\nPrüfe appsettings.json:\n{AppConfig.DefaultPath()}",
                "DB-Verbindung fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        // Phase B: which person is this role? Needs the users.db_role column, so after
        // the migrations. Without it the app still works, just without attribution,
        // presence and mentions.
        try
        {
            await auth.ResolveIdentityAsync(_host.Services.GetRequiredService<DatabaseStore>());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not resolve the user behind role");
        }
        // Inject current user into all action_log writes
        Core.Management.ActionLog.CurrentUser = auth;

        // ShutdownMode stays OnExplicitShutdown until MainWindow is shown, so anything
        // throwing before that point leaves a live process with no window and no way to
        // close it but Task Manager.
        MainViewModel mainVm;
        try
        {
            var library = _host.Services.GetRequiredService<ModLibraryService>();
            var roots = await library.GetRootsAsync();
            if (roots.Count == 0)
            {
                const string defaultPath = @"E:\FFXIV\FFXIV\FF14 Mods\Mods\Dawntrail";
                if (Directory.Exists(defaultPath))
                    library.EnsureRoot(defaultPath, "Dawntrail");
            }

            // Carry this user over to per-user root paths: any root whose original path
            // exists on this machine is almost certainly theirs. Roots belonging to the
            // other user simply stay unmapped instead of being handed over as broken
            // absolute paths.
            try
            {
                var adopted = _host.Services.GetRequiredService<RootService>().AdoptLocalRoots();
                if (adopted > 0) Log.Information("Adopted {Count} root path(s) for this user", adopted);
            }
            catch (Exception ex) { Log.Warning(ex, "Root adoption failed"); }

            mainVm = _host.Services.GetRequiredService<MainViewModel>();
            mainVm.Toasts = _host.Services.GetRequiredService<ToastHost>();
            mainVm.AttachConfig(config);
            await mainVm.LoadAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Startup failed before MainWindow could be shown");
            MessageBox.Show($"Start fehlgeschlagen.\n\n{ex.Message}",
                "Start fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        var watcher = _host.Services.GetRequiredService<RootWatcher>();
        watcher.RescanCompleted += (_, _) => Dispatcher.Invoke(mainVm.RefreshAfterScan);
        watcher.Start();

        // Keep the shared Penumbra snapshot current. Pushing only at startup meant the
        // other user saw a state that was as old as the last time this app was launched.
        var penumbraWatcher = _host.Services.GetRequiredService<PenumbraWatcher>();
        penumbraWatcher.SnapshotPushed += (_, _) => Dispatcher.Invoke(() => _ = mainVm.ReloadPenumbraAsync());
        penumbraWatcher.Start();

        // Look for a new release in the background. A failed check is a log line, never a
        // dialog - the app works fine without ever updating.
        var updates = _host.Services.GetRequiredService<UpdateService>();
        mainVm.Updates = updates;
        _ = Task.Run(async () =>
        {
            var found = await updates.CheckAsync().ConfigureAwait(false);
            if (found is not null)
                Dispatcher.Invoke(() => mainVm.SetAvailableUpdate(found));
        });

        // Housekeeping, off the UI thread and deliberately after everything else is up:
        // the cache only needs trimming once per session and nothing waits on it.
        var thumbs = _host.Services.GetRequiredService<ThumbnailCache>();
        _ = Task.Run(() =>
        {
            try { thumbs.PruneDiskCache(); }
            catch (Exception ex) { Log.Warning(ex, "Thumbnail cache pruning failed"); }
        });

        // Phase C: realtime sync — partner's DB changes pushed to our UI
        if (auth.IsAuthenticated)
        {
            var hub = _host.Services.GetRequiredService<RealtimeHub>();
            hub.OnAnyChange(() => Dispatcher.Invoke(mainVm.RefreshAfterScan));

            // Surface the link state, so a socket that died on standby is visible instead
            // of just looking like nobody changed anything.
            mainVm.RealtimeEnabled = true;
            mainVm.RealtimeConnected = hub.IsConnected;
            hub.ConnectionChanged += (_, connected) =>
                Dispatcher.Invoke(() => mainVm.RealtimeConnected = connected);

            // Phase 4A: @mention broadcast listener
            var mentions = _host.Services.GetRequiredService<MentionBroadcaster>();
            var toasts = _host.Services.GetRequiredService<ToastHost>();
            mentions.MentionReceived += (_, payload) =>
            {
                toasts.Show(
                    title: $"@{payload.FromName} hat dich erwähnt",
                    body: $"{payload.ModName}: {payload.Snippet}",
                    onClick: () => Dispatcher.Invoke(() => mainVm.OpenDetailByIdCommand.Execute(payload.ModId)),
                    colorHex: "#7A5CFA");
            };

            // Phase 4A: Presence
            var presence = _host.Services.GetRequiredService<PresenceService>();
            mainVm.Presence = presence;
            presence.StateChanged += (_, _) => Dispatcher.Invoke(mainVm.RefreshPresence);

            // Mentions and presence only subscribe to the hub's notifications and write
            // through the normal pool, so they do not depend on the listen connection
            // being up yet - the hub keeps reconnecting on its own.
            _ = Task.Run(async () =>
            {
                try
                {
                    if (!await hub.StartAsync())
                        Log.Warning("Realtime not connected yet, retrying in the background");
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Realtime hub start failed");
                }

                try { await mentions.StartAsync(); }
                catch (Exception ex) { Log.Warning(ex, "Mention broadcaster start failed"); }

                try { await presence.StartAsync(); }
                catch (Exception ex) { Log.Warning(ex, "Presence start failed"); }
            });
        }

        mainVm.RefreshAccountLabel();
        auth.UserChanged += (_, _) => Dispatcher.Invoke(mainVm.RefreshAccountLabel);

        var main = _host.Services.GetRequiredService<MainWindow>();
        main.DataContext = mainVm;
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        main.Activate();
        Log.Information("MainWindow shown");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Deliberately not async void. WPF does not await OnExit, so an awaited shutdown
        // continues after the process has already begun tearing down - the log never gets
        // flushed, which is exactly what you need after a crash. Blocking with a bounded
        // wait costs a moment on exit and always finishes the job.
        if (_host is not null)
        {
            try
            {
                if (!ShutdownHostAsync().Wait(TimeSpan.FromSeconds(5)))
                    Log.Warning("Host shutdown timed out after 5s");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Host shutdown failed");
            }
        }
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private async Task ShutdownHostAsync()
    {
        await _host!.StopAsync().ConfigureAwait(false);

        // DisposeAsync, not Dispose: several singletons (RealtimeHub, PresenceService,
        // MentionBroadcaster) implement only IAsyncDisposable, and the synchronous
        // ServiceProvider.Dispose() throws on those. IHost itself only declares
        // IDisposable, so go through the interface explicitly.
        if (_host is IAsyncDisposable asyncHost) await asyncHost.DisposeAsync().ConfigureAwait(false);
        else _host.Dispose();
    }
}
