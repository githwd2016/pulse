using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Pulse.App;

/// <summary>一条系统通知里用于验证的字段。</summary>
public sealed class NotificationItem
{
    public uint Id { get; init; }
    public string AppId { get; init; } = "";
    public string AppName { get; init; } = "";
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string TimeText { get; init; } = "";
    public string Meta => $"应用：{AppName}（{AppId}） · 时间：{TimeText} · 编号：{Id}";
}

/// <summary>用 Windows 的 UserNotificationListener 读取系统通知。只读，不修改或清除任何通知。</summary>
public static class NotificationReader
{
    public static UserNotificationListenerAccessStatus GetAccessStatus()
    {
        return UserNotificationListener.Current.GetAccessStatus();
    }

    public static async Task<UserNotificationListenerAccessStatus> RequestAccessAsync()
    {
        return await UserNotificationListener.Current.RequestAccessAsync();
    }

    public static async Task<List<NotificationItem>> GetNotificationsAsync()
    {
        var listener = UserNotificationListener.Current;
        var notifications = await listener.GetNotificationsAsync(NotificationKinds.Toast);
        var items = new List<NotificationItem>();
        foreach (UserNotification n in notifications)
        {
            string appId = "";
            string appName = "";
            try
            {
                appId = n.AppInfo.AppUserModelId;
                appName = n.AppInfo.DisplayInfo.DisplayName;
            }
            catch
            {
                appId = "(读不到应用标识)";
                appName = "(读不到应用名称)";
            }

            var texts = new List<string>();
            try
            {
                var binding = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                if (binding != null)
                {
                    foreach (var text in binding.GetTextElements())
                    {
                        if (!string.IsNullOrWhiteSpace(text.Text)) texts.Add(text.Text);
                    }
                }
            }
            catch
            {
                // 读不到文字时保留空文本，不影响其他通知。
            }

            items.Add(new NotificationItem
            {
                Id = n.Id,
                AppId = appId,
                AppName = appName,
                Title = texts.Count > 0 ? texts[0] : "",
                Body = texts.Count > 1 ? string.Join("\n", texts.Skip(1)) : "",
                TimeText = n.CreationTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            });
        }
        return items.OrderByDescending(i => i.TimeText).ToList();
    }

    /// <summary>发送一条来自 pulse 自己的测试通知，用来验证读取是否成功。</summary>
    public static void ShowTestToast()
    {
        const string xml =
            "<toast>" +
            "<visual><binding template='ToastGeneric'>" +
            "<text>pulse 测试通知</text>" +
            "<text>这是 T0.2 验证用的一条测试通知正文。</text>" +
            "</binding></visual>" +
            "</toast>";
        var doc = new XmlDocument();
        doc.LoadXml(xml);
        var toast = new ToastNotification(doc);
        ToastNotificationManager.CreateToastNotifier().Show(toast);
    }
}
