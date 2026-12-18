using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Atoll.Platform.Windows.Interop;

public sealed record NotificationInfo(uint Id, string App, string? AppId, string Title, string Body, BitmapSource? Logo);

/// <summary>
/// Watches Windows notifications so the notch can show new ones. Windows
/// doesn't send change events to unpackaged apps, so this checks every 1.5 s
/// for ids it hasn't seen. Nothing is stored or sent anywhere.
/// </summary>
public sealed class NotificationWatcher : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly HashSet<uint> _seen = new();
    private readonly UserNotificationListener _listener = UserNotificationListener.Current;
    private bool _seeded;
    private bool _busy;

    /// <summary>A new notification, on the UI thread.</summary>
    public event Action<NotificationInfo>? Arrived;

    /// <summary>Why it isn't running ("" when it is).</summary>
    public string Status { get; private set; } = "";

    public NotificationWatcher()
    {
        _timer.Tick += async (_, _) => await Poll();
    }

    public async Task<bool> StartAsync()
    {
        try
        {
            var access = await _listener.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                Status = "Windows didn't allow reading notifications (Settings → Privacy → Notifications).";
                return false;
            }
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            return false;
        }
        _timer.Start();
        await Poll();
        return true;
    }

    public void Stop() => _timer.Stop();

    /// <summary>Who each notification in the notification centre is from,
    /// or null when Windows hasn't allowed reading them. Never asks.</summary>
    public static async Task<IReadOnlyList<(string App, string? AppId)>?> SendersAsync()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return null;
            var list = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            var senders = new List<(string, string?)>(list.Count);
            foreach (var n in list)
            {
                try { senders.Add((n.AppInfo.DisplayInfo.DisplayName, n.AppInfo.AppUserModelId)); }
                catch { /* sender gone */ }
            }
            return senders;
        }
        catch { return null; }
    }

    private async Task Poll()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            var fresh = list.Where(n => _seen.Add(n.Id)).OrderBy(n => n.CreationTime).ToList();
            // Ids that left the notification centre can be forgotten.
            _seen.IntersectWith(list.Select(n => n.Id));
            if (!_seeded) { _seeded = true; return; } // don't replay what was already there
            foreach (var n in fresh)
                if (await Read(n) is { } info) Arrived?.Invoke(info);
        }
        catch { /* listener busy; try next tick */ }
        finally { _busy = false; }
    }

    private static async Task<NotificationInfo?> Read(UserNotification n)
    {
        var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
        var texts = binding?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (texts is null || texts.Count == 0) return null;

        string app = "Notification";
        string? appId = null;
        BitmapSource? logo = null;
        try
        {
            app = n.AppInfo.DisplayInfo.DisplayName;
            appId = n.AppInfo.AppUserModelId;
            var stream = await n.AppInfo.DisplayInfo.GetLogo(new global::Windows.Foundation.Size(64, 64)).OpenReadAsync();
            using var s = stream.AsStreamForRead();
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = s;
            img.EndInit();
            img.Freeze();
            logo = img;
        }
        catch { /* some apps have no logo */ }

        return new NotificationInfo(n.Id, app, appId, texts[0], string.Join("\n", texts.Skip(1)), logo);
    }

    public void Dispose() => _timer.Stop();
}
