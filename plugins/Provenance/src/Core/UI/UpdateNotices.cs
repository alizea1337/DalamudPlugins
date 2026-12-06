using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Provenance.Core.Game;
using Provenance.Core.Logic.Updates;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI;

/// <summary>
/// Tells the player about versions, in Dalamud's notifications: once after an update ("Provenance updated to …", with the
/// bundled changelog's entry), and once for each newer release in Provenance's own feed ("Provenance … is available",
/// with its notes and the plugin installer). Dalamud itself already says a plain "update available" for plugins from a
/// custom repository; what this adds is what changed. The rules (once per version, not on a first install or a dev build)
/// are <see cref="UpdateRules"/>; this class does the download, the timing and the notifications.
/// </summary>
/// <remarks>
/// The feed is the repo.json Dalamud reads too: a plain GET with a timeout, nothing about the player sent. It is read at
/// login and then every 6 hours while logged in, on a worker thread; a failure writes one debug-log line and waits for
/// the next turn. Settings, General, "Tell me about new versions" switches the feed check off.
/// </remarks>
internal sealed class UpdateNotices : IDisposable
{
    private const string InternalName = "Provenance";
    private const string FeedUrl = "https://raw.githubusercontent.com/alizea1337/DalamudPlugins/main/repo.json";
    /// <summary>For a feed entry without notes: the changelog as published.</summary>
    private const string ChangelogUrl = "https://raw.githubusercontent.com/alizea1337/DalamudPlugins/main/plugins/Provenance/CHANGELOG.md";
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);
    /// <summary>Logging in again soon after a check doesn't read the feed again.</summary>
    private static readonly TimeSpan LoginGap = TimeSpan.FromMinutes(15);
    /// <summary>How often the worker looks whether a check is due (it only reads the feed when one is).</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(20);

    private static readonly HttpClient Http = CreateClient();

    private readonly Configuration config;
    private readonly WhatsNewWindow window;
    private readonly bool devBuild;
    private readonly CancellationTokenSource stop = new();
    /// <summary>Notifications still up, dismissed on unload so none draws for a plugin that's gone.</summary>
    private readonly List<IActiveNotification> shown = new();
    private volatile bool loggedIn;
    // UTC ticks, shared by the framework thread (login) and the worker.
    private long checkAt = long.MaxValue;
    private long lastCheck;

    public UpdateNotices(Configuration config, WhatsNewWindow window)
    {
        this.config = config;
        this.window = window;
        devBuild = Services.PluginInterface.IsDev;
    }

    private static string Current => CoreContext.Version;

    /// <summary>At load: the after-update notice when it's due, then the feed checks.</summary>
    public void Start()
    {
        var notice = UpdateRules.AfterLoad(Current, config.LastSeenVersion, config.FirstInstall, devBuild);
        if (notice.Remember != config.LastSeenVersion)
        {
            config.LastSeenVersion = notice.Remember;
            config.Save();
        }
        // On the framework thread like every other notification (the plugin may be loading on another one).
        if (notice.Announce) _ = Services.Framework.RunOnFrameworkThread(ShowUpdated);

        // Dev builds come from this repository's own checkout: the feed's version means nothing for them.
        if (devBuild) return;
        Services.ClientState.Login += OnLogin;
        Services.ClientState.Logout += OnLogout;
        // Loaded or updated while already logged in: no login comes, so check shortly.
        loggedIn = Services.ClientState.IsLoggedIn;
        if (loggedIn) Interlocked.Exchange(ref checkAt, DateTime.UtcNow.AddSeconds(10).Ticks);
        _ = Task.Run(() => Loop(stop.Token));
    }

    /// <summary>The plugin installer at Provenance's entry, where its Update button is.</summary>
    public static void OpenInstaller() => Services.PluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.InstalledPlugins, InternalName);

    /// <summary>"/prov whatsnew": the installed version's notes.</summary>
    public void ShowInstalledNotes() => window.Show(Current, InstalledEntry() ?? "", installable: false);

    /// <summary>"/prov whatsnew test": both notices now, whatever was announced before and on a dev build too; nothing is remembered.</summary>
    public void Preview()
    {
        ShowUpdated();
        _ = Task.Run(() => Check(preview: true, stop.Token));
    }

    private void OnLogin()
    {
        loggedIn = true;
        if (DateTime.UtcNow.Ticks - Interlocked.Read(ref lastCheck) >= LoginGap.Ticks)
            Interlocked.Exchange(ref checkAt, DateTime.UtcNow.Ticks);
    }

    private void OnLogout(int type, int code) => loggedIn = false;

    private async Task Loop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var now = DateTime.UtcNow.Ticks;
                if (loggedIn && config.NewVersionNotices && now >= Interlocked.Read(ref checkAt))
                {
                    Interlocked.Exchange(ref lastCheck, now);
                    Interlocked.Exchange(ref checkAt, now + Every.Ticks);
                    await Check(preview: false, ct).ConfigureAwait(false);
                }
                await Task.Delay(Tick, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Unloaded.
        }
    }

    /// <summary>Reads the feed and announces a newer version (once; a preview always, without remembering it).</summary>
    private async Task Check(bool preview, CancellationToken ct)
    {
        try
        {
            var entry = FeedEntry.Read(await Http.GetStringAsync(FeedUrl, ct).ConfigureAwait(false), InternalName);
            if (entry == null)
            {
                DebugLog.Write("update", "Update check: the feed has no Provenance entry");
                return;
            }
            if (!preview && !UpdateRules.AnnounceAvailable(Current, entry.Version, config.LastAnnouncedVersion)) return;
            var notes = entry.Changelog.Length > 0 ? entry.Changelog : await PublishedEntry(entry.Version, ct).ConfigureAwait(false);
            var version = Releases.Display(entry.Version);
            await Services.Framework.RunOnFrameworkThread(() =>
            {
                // Unloaded while the download finished: no settings saved, no notice into a window that is gone.
                if (stop.IsCancellationRequested) return;
                if (!preview)
                {
                    // Looked at again here: the setting may have been switched off during the download.
                    if (!config.NewVersionNotices || !UpdateRules.AnnounceAvailable(Current, entry.Version, config.LastAnnouncedVersion)) return;
                    config.LastAnnouncedVersion = version;
                    config.Save();
                }
                ShowAvailable(version, notes);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Unloaded.
        }
        catch (Exception e)
        {
            DebugLog.Write("update", $"Update check failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The version's entry from the published changelog; empty when that can't be read (the notice comes without notes).</summary>
    private static async Task<string> PublishedEntry(string version, CancellationToken ct)
    {
        try { return ChangelogText.Entry(await Http.GetStringAsync(ChangelogUrl, ct).ConfigureAwait(false), version) ?? ""; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            DebugLog.Write("update", $"Reading the published changelog failed: {e.GetType().Name}: {e.Message}");
            return "";
        }
    }

    /// <summary>The installed version's entry from the changelog bundled with the plugin.</summary>
    private static string? InstalledEntry()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Provenance.CHANGELOG.md");
            if (stream == null) return null;
            using var reader = new StreamReader(stream);
            return ChangelogText.Entry(reader.ReadToEnd(), Current);
        }
        catch (IOException e)
        {
            Services.Log.Warning(e, "Reading the bundled changelog failed");
            return null;
        }
    }

    private void ShowUpdated()
    {
        if (stop.IsCancellationRequested) return;
        var notes = InstalledEntry();
        Show(L($"Provenance updated to {Current}."), Current, notes, installable: false);
    }

    private void ShowAvailable(string version, string notes)
        => Show(L($"Provenance {version} is available."), version, notes.Length > 0 ? notes : null, installable: true);

    /// <summary>
    /// One notification with its buttons under the text, drawn in Dalamud's own style like its "Updates available!"
    /// notice: "What's new" when there are notes, "Open installer" for a version that isn't installed yet.
    /// </summary>
    private void Show(string text, string version, string? notes, bool installable)
    {
        if (stop.IsCancellationRequested) return;
        var n = Services.Notifications.AddNotification(new Notification
        {
            Title = "Provenance",
            Content = text,
            Type = NotificationType.Info,
            Minimized = false,
            InitialDuration = NoticeTime,
        });
        n.DrawActions += _ =>
        {
            var first = true;
            if (notes != null)
            {
                if (ImGui.Button(L("What's new") + "##provwhatsnew"))
                {
                    window.Show(version, notes, installable);
                    n.DismissNow();
                }
                first = false;
            }
            if (!installable) return;
            if (!first) ImGui.SameLine();
            if (ImGui.Button(L("Open installer") + "##provinstaller"))
            {
                OpenInstaller();
                n.DismissNow();
            }
        };
        shown.Add(n);
    }

    private static HttpClient CreateClient()
    {
        // The feed and the changelog are small: anything over a megabyte is not ours and fails into the quiet catch.
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
        // A plain name: nothing about the player or the PC.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Provenance-UpdateCheck/1.0");
        return http;
    }

    public void Dispose()
    {
        stop.Cancel();
        Services.ClientState.Login -= OnLogin;
        Services.ClientState.Logout -= OnLogout;
        foreach (var n in shown)
        {
            try { n.DismissNow(); }
            catch (Exception e) { Services.Log.Debug(e, "Dismissing a version notice on unload failed"); }
        }
        shown.Clear();
    }
}
