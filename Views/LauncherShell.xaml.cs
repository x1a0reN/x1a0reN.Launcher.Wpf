using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace X1a0reN.Launcher.Views
{
    public partial class LauncherShell : UserControl
    {
        private string _licenseKey = string.Empty;
        private int _toastVersion;

        public LauncherShell()
        {
            InitializeComponent();
        }

        public event EventHandler LogoutRequested;

        public void SetLicenseKey(string licenseKey)
        {
            _licenseKey = licenseKey ?? string.Empty;
            SidebarLicenseText.Text = MaskLicense(_licenseKey);
            ShowPage("Home");
        }

        private static string MaskLicense(string value)
        {
            string normalized = (value ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
            if (normalized.Length == 0)
            {
                return "•••• •••• 0000";
            }

            string suffix = normalized.Length <= 4 ? normalized : normalized.Substring(normalized.Length - 4);
            return "•••• •••• " + suffix.ToUpperInvariant();
        }

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as ToggleButton;
            if (button == null)
            {
                return;
            }

            ShowPage(button.Tag as string);
        }

        private void ShowPage(string page)
        {
            HomeNav.IsChecked = page == "Home";
            ComponentsNav.IsChecked = page == "Components";
            LogsNav.IsChecked = page == "Logs";
            SettingsNav.IsChecked = page == "Settings";

            HomePage.Visibility = page == "Home" ? Visibility.Visible : Visibility.Collapsed;
            ComponentsPage.Visibility = page == "Components" ? Visibility.Visible : Visibility.Collapsed;
            LogsPage.Visibility = page == "Logs" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

            FrameworkElement activePage;
            switch (page)
            {
                case "Components":
                    PageTitleText.Text = "运行组件";
                    PageSubtitleText.Text = "查看部署载荷与完整性状态";
                    activePage = ComponentsPage;
                    break;
                case "Logs":
                    PageTitleText.Text = "运行日志";
                    PageSubtitleText.Text = "跟踪认证、部署与进程状态";
                    activePage = LogsPage;
                    break;
                case "Settings":
                    PageTitleText.Text = "设置";
                    PageSubtitleText.Text = "调整启动行为与本地偏好";
                    activePage = SettingsPage;
                    break;
                default:
                    PageTitleText.Text = "启动中心";
                    PageSubtitleText.Text = "检查环境状态并启动游戏";
                    activePage = HomePage;
                    break;
            }

            AnimatePage(activePage);
        }

        private static void AnimatePage(FrameworkElement page)
        {
            page.Opacity = 0;
            page.RenderTransform = new TranslateTransform(0, 8);
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = easing
            });
            ((TranslateTransform)page.RenderTransform).BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = easing });
        }

        private void LaunchButton_Click(object sender, RoutedEventArgs e)
        {
            ShowToast("启动逻辑尚未接入", "当前版本仅用于确认界面、状态与交互体验。", "Info");
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button != null)
            {
                button.IsEnabled = false;
            }

            await Task.Delay(420);

            if (button != null)
            {
                button.IsEnabled = true;
            }
            ShowToast("环境检查完成", "6 个运行组件状态正常，目标架构为 x86。", "Success");
        }

        private void AnnouncementButton_Click(object sender, RoutedEventArgs e)
        {
            ShowToast("公告预览", "后续将直接展示服务端返回的公告内容。", "Info");
        }

        private void NotificationButton_Click(object sender, RoutedEventArgs e)
        {
            ShowToast("暂无新通知", "版本、许可和游戏状态通知会显示在这里。", "Info");
        }

        private void PrototypeAction_Click(object sender, RoutedEventArgs e)
        {
            ShowToast("界面交互已响应", "该操作将在接入现有启动器逻辑后生效。", "Info");
        }

        private void CopyLicenseButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_licenseKey ?? string.Empty);
                ShowToast("已复制", "访问许可已复制到剪贴板。", "Success");
            }
            catch
            {
                ShowToast("复制失败", "当前系统无法访问剪贴板。", "Warning");
            }
        }

        private void LogoutButton_Click(object sender, RoutedEventArgs e)
        {
            var handler = LogoutRequested;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void CloseToastButton_Click(object sender, RoutedEventArgs e)
        {
            _toastVersion++;
            HideToast();
        }

        private async void ShowToast(string title, string message, string kind)
        {
            int version = ++_toastVersion;
            ToastTitle.Text = title;
            ToastMessage.Text = message;

            var iconBorder = Toast.Child as Grid;
            if (iconBorder != null)
            {
                var badge = iconBorder.Children[0] as Border;
                if (badge != null)
                {
                    badge.Background = (Brush)FindResource(kind == "Success" ? "Brush.SuccessSoft" : kind == "Warning" ? "Brush.WarningSoft" : "Brush.InfoSoft");
                }
            }

            Toast.Visibility = Visibility.Visible;
            Toast.RenderTransform = new TranslateTransform(0, 10);
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = easing });
            ((TranslateTransform)Toast.RenderTransform).BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = easing });

            await Task.Delay(3200);
            if (version == _toastVersion)
            {
                HideToast();
            }
        }

        private void HideToast()
        {
            var fade = new DoubleAnimation(Toast.Opacity, 0, TimeSpan.FromMilliseconds(120));
            fade.Completed += delegate { Toast.Visibility = Visibility.Collapsed; };
            Toast.BeginAnimation(OpacityProperty, fade);
        }
    }
}
