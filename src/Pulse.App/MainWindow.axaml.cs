using Avalonia.Controls;
using Avalonia.Threading;
using Windows.ApplicationModel;
using Windows.UI.Notifications.Management;

namespace Pulse.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _initialized;

    public MainWindow()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await RefreshNotificationsAsync(showErrors: false);
        Opened += async (_, _) => await OnOpenedAsync();
        RequestAccessButton.Click += async (_, _) => await RequestAccessAsync();
        RefreshButton.Click += async (_, _) => await RefreshNotificationsAsync(showErrors: true);
        TestToastButton.Click += async (_, _) => await SendTestToastAsync();
    }

    private async Task OnOpenedAsync()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            IdentityText.Text = GetPackageIdentityText();
            var status = NotificationReader.GetAccessStatus();
            UpdateStatus(status);

            if (status == UserNotificationListenerAccessStatus.Unspecified)
            {
                // 第一次运行：出现系统的授权窗口。
                await RequestAccessAsync();
            }
            else if (status == UserNotificationListenerAccessStatus.Allowed)
            {
                await RefreshNotificationsAsync(showErrors: true);
                _timer.Start();
            }
            else
            {
                MessageText.Text = "当前没有读取通知的权限（已被拒绝）。可以在“设置 > 系统 > 通知”里重新允许本应用。";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "（无法查询）";
            MessageText.Text = "查询读取通知的权限时出错：" + ex.Message + "。请确认本程序是以安装后的 MSIX 应用身份运行。";
        }
    }

    private async Task RequestAccessAsync()
    {
        try
        {
            var status = await NotificationReader.RequestAccessAsync();
            UpdateStatus(status);
            if (status == UserNotificationListenerAccessStatus.Allowed)
            {
                MessageText.Text = "已获得读取通知的权限。";
                await RefreshNotificationsAsync(showErrors: true);
                _timer.Start();
            }
            else if (status == UserNotificationListenerAccessStatus.Denied)
            {
                _timer.Stop();
                MessageText.Text = "读取通知的权限已被拒绝。可以在“设置 > 系统 > 通知”里重新允许本应用。";
                NotificationsList.ItemsSource = Array.Empty<NotificationItem>();
            }
        }
        catch (Exception ex)
        {
            MessageText.Text = "请求权限时出错：" + ex.Message;
        }
    }

    private async Task RefreshNotificationsAsync(bool showErrors)
    {
        try
        {
            var status = NotificationReader.GetAccessStatus();
            UpdateStatus(status);
            if (status != UserNotificationListenerAccessStatus.Allowed)
            {
                NotificationsList.ItemsSource = Array.Empty<NotificationItem>();
                if (showErrors)
                {
                    MessageText.Text = "当前没有读取通知的权限，状态：" + ToStatusText(status) + "。";
                }
                return;
            }

            var items = await NotificationReader.GetNotificationsAsync();
            NotificationsList.ItemsSource = items;
            MessageText.Text = $"共读取到 {items.Count} 条系统通知。";
        }
        catch (Exception ex)
        {
            if (showErrors) MessageText.Text = "读取通知时出错：" + ex.Message;
        }
    }

    private async Task SendTestToastAsync()
    {
        try
        {
            NotificationReader.ShowTestToast();
            MessageText.Text = "已发送一条测试通知（标题：pulse 测试通知）。1–2 秒后会自动刷新列表。";
            await Task.Delay(1500);
            await RefreshNotificationsAsync(showErrors: true);
        }
        catch (Exception ex)
        {
            MessageText.Text = "发送测试通知失败：" + ex.Message;
        }
    }

    private void UpdateStatus(UserNotificationListenerAccessStatus status)
    {
        StatusText.Text = ToStatusText(status);
    }

    private static string ToStatusText(UserNotificationListenerAccessStatus status) => status switch
    {
        UserNotificationListenerAccessStatus.Allowed => "已允许",
        UserNotificationListenerAccessStatus.Denied => "已被拒绝",
        UserNotificationListenerAccessStatus.Unspecified => "还没有选择",
        _ => status.ToString(),
    };

    private static string GetPackageIdentityText()
    {
        try
        {
            return "应用包身份：" + Package.Current.Id.FullName;
        }
        catch
        {
            return "应用包身份：无（当前不是以 MSIX 安装包身份运行，请安装后从开始菜单启动）";
        }
    }
}
