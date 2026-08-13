using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace X1a0reN.Launcher.Views
{
    public sealed class LoginRequestedEventArgs : EventArgs
    {
        public LoginRequestedEventArgs(string licenseKey)
        {
            LicenseKey = licenseKey;
        }

        public string LicenseKey { get; private set; }
    }

    public sealed class AnnouncementViewData
    {
        public AnnouncementViewData(
            string category,
            string publishedAt,
            string title,
            string summary,
            string details)
        {
            Category = category;
            PublishedAt = publishedAt;
            Title = title;
            Summary = summary;
            Details = details;
        }

        public string Category { get; private set; }
        public string PublishedAt { get; private set; }
        public string Title { get; private set; }
        public string Summary { get; private set; }
        public string Details { get; private set; }
    }

    public partial class LoginView : UserControl
    {
        private const int LicenseKeyLength = 78;
        private readonly List<AnnouncementViewData> _announcements =
            new List<AnnouncementViewData>();
        private DoubleAnimation _loadingAnimation;
        private int _announcementIndex;
        private int _launchProgress;
        private bool _announcementTransitioning;
        private bool _successAcknowledgedRaised;
        private bool _trialCampaignActive;
        private bool _trialClaimBusy;
        private bool _trialClaimCompleted;
        private DateTime _trialEntitlementExpiresAtUtc;

        public LoginView()
        {
            InitializeComponent();
            ShowAnnouncementPending();
            PreviewKeyDown += LoginView_PreviewKeyDown;
        }

        public event EventHandler<LoginRequestedEventArgs> LoginRequested;
        public event EventHandler TrialClaimRequested;
        public event EventHandler SuccessAcknowledged;
        public event EventHandler UpdateRequested;

        public bool RememberAccessLicense
        {
            get { return RememberCheckBox.IsChecked == true; }
        }

        public void SetSavedAccessLicense(string licenseKey)
        {
            string normalized = (licenseKey ?? string.Empty).Trim();
            if (normalized.Length != LicenseKeyLength)
            {
                return;
            }
            LicenseTextBox.Text = normalized;
            RememberCheckBox.IsChecked = true;
            LicenseTextBox.CaretIndex = 0;
            ScrollLicenseToStart();
        }

        public void SetTrialCampaign(
            string name,
            string state,
            uint remainingClaims)
        {
            string normalizedState = (state ?? string.Empty).Trim().ToLowerInvariant();
            TrialCampaignTitleText.Text = string.IsNullOrWhiteSpace(name)
                ? "免费周限时开放"
                : name;
            _trialClaimBusy = false;

            // The server campaign state is authoritative over a cached claim receipt.
            if (string.Equals(normalizedState, "ended", StringComparison.Ordinal))
            {
                _trialCampaignActive = false;
                TrialClaimButton.IsEnabled = false;
                LoginButton.IsEnabled = true;
                TrialCampaignCard.Visibility = Visibility.Collapsed;
                return;
            }

            TrialCampaignCard.Visibility = Visibility.Visible;
            if (_trialClaimCompleted)
            {
                ApplyClaimedTrialCampaignState(false);
                LoginButton.IsEnabled = true;
                return;
            }
            _trialCampaignActive =
                string.Equals(normalizedState, "active", StringComparison.Ordinal);
            TrialClaimButton.IsEnabled = _trialCampaignActive;
            LoginButton.IsEnabled = true;
            TrialCampaignRemainingText.Text = string.Format(
                "剩余 {0:N0} 份",
                remainingClaims);

            switch (normalizedState)
            {
                case "active":
                    TrialCampaignStatusText.Text = "领取进行中";
                    TrialClaimButtonText.Text = "领取 7 天免费体验";
                    break;
                case "upcoming":
                    TrialCampaignStatusText.Text = "8 月 1 日 00:00 开放";
                    TrialClaimButtonText.Text = "活动尚未开始";
                    break;
                case "paused":
                    TrialCampaignStatusText.Text = "活动暂时关闭";
                    TrialClaimButtonText.Text = "暂不可领取";
                    break;
                case "exhausted":
                    TrialCampaignStatusText.Text = "免费名额已领完";
                    TrialClaimButtonText.Text = "名额已领完";
                    break;
                default:
                    TrialCampaignStatusText.Text = "活动正在准备";
                    TrialClaimButtonText.Text = "暂未开放";
                    break;
            }
        }

        public void ShowTrialCampaignLoadError()
        {
            if (_trialClaimCompleted)
            {
                ApplyClaimedTrialCampaignState(false);
                return;
            }
            _trialCampaignActive = false;
            _trialClaimBusy = false;
            TrialClaimButton.IsEnabled = false;
            TrialCampaignStatusText.Text = "活动信息暂时无法获取";
            TrialClaimButtonText.Text = "稍后重试";
            TrialCampaignRemainingText.Text = "SERVER UNAVAILABLE";
        }

        public void ShowTrialClaimError(string message)
        {
            _trialClaimBusy = false;
            TrialClaimButton.IsEnabled =
                _trialCampaignActive && !_trialClaimCompleted;
            LoginButton.IsEnabled = true;
            TrialClaimButtonText.Text = _trialCampaignActive
                ? "重新领取"
                : "暂不可领取";
            TrialCampaignStatusText.Text = string.IsNullOrWhiteSpace(message)
                ? "领取失败，请稍后重试"
                : message;
        }

        public void SetClaimedTrialCampaign(DateTime entitlementExpiresAt)
        {
            _trialClaimCompleted = true;
            _trialEntitlementExpiresAtUtc =
                entitlementExpiresAt.ToUniversalTime();
            ApplyClaimedTrialCampaignState(false);
        }

        public void CompleteTrialClaim(DateTime entitlementExpiresAt)
        {
            SetClaimedTrialCampaign(entitlementExpiresAt);
            ApplyClaimedTrialCampaignState(true);
        }

        public Task BeginAutomaticLoginAsync(string licenseKey)
        {
            SetSavedAccessLicense(licenseKey);
            return BeginLoginAsync();
        }

        private void ApplyClaimedTrialCampaignState(bool signingIn)
        {
            _trialClaimBusy = false;
            _trialCampaignActive = false;
            TrialClaimButton.IsEnabled = false;
            TrialClaimButtonText.Text = "已领取";
            TrialCampaignStatusText.Text = signingIn
                ? "访问许可已安全保存，正在登录"
                : "体验资格已领取";
            TrialCampaignRemainingText.Text = string.Format(
                CultureInfo.GetCultureInfo("zh-CN"),
                "到期时间 {0:M 月 d 日 HH:mm}",
                _trialEntitlementExpiresAtUtc.ToLocalTime());
        }

        public void PlayEntranceAnimation()
        {
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

            LeftPanel.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 430, 70, easing));
            LeftPanelOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateAnimation(-24, 0, 500, 70, easing));

            RightPanel.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 520, 150, easing));
            RightPanelOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateAnimation(26, 0, 580, 150, easing));

            BrandAccentScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0, 1, 520, 430, easing));

            GameLogo.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 440, 300, easing));
            GameLogoScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0.92, 1, 520, 300, easing));
            GameLogoScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(0.92, 1, 520, 300, easing));

            TrialCampaignCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 380, 470, easing));
            TrialCampaignCardOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(12, 0, 440, 470, easing));

            AnnouncementCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 380, 580, easing));
            AnnouncementCardOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(12, 0, 440, 580, easing));
        }

        public void Activate()
        {
            Dispatcher.BeginInvoke(
                new Action(() => LicenseTextBox.Focus()),
                DispatcherPriority.Input);
        }

        public void SetAnnouncement(
            string category,
            string publishedAt,
            string title,
            string body)
        {
            SetAnnouncements(
                new[]
                {
                    new AnnouncementViewData(
                        category,
                        publishedAt,
                        title,
                        body,
                        body)
                });
        }

        public void SetAnnouncements(IEnumerable<AnnouncementViewData> announcements)
        {
            _announcements.Clear();
            if (announcements != null)
            {
                foreach (AnnouncementViewData announcement in announcements)
                {
                    if (announcement != null)
                    {
                        _announcements.Add(announcement);
                    }
                }
            }

            if (_announcements.Count == 0)
            {
                _announcements.Add(
                    new AnnouncementViewData(
                        "服务公告",
                        "--",
                        "暂无新公告",
                        "当前没有需要特别留意的服务信息。",
                        "当前没有需要特别留意的服务信息。"));
            }

            _announcementIndex = 0;
            RenderAnnouncement();
        }

        private void ShowAnnouncementPending()
        {
            SetAnnouncements(
                new[]
                {
                    new AnnouncementViewData(
                        "服务公告",
                        "--",
                        "正在获取公告",
                        "正在从 VeriGate 获取当前软件的已发布公告。",
                        "公告不需要访问许可，启动器打开后会直接从 VeriGate 网络验证接口同步。")
                });
        }

        public void ShowAnnouncementLoadError()
        {
            SetAnnouncements(
                new[]
                {
                    new AnnouncementViewData(
                        "服务公告",
                        "--",
                        "公告暂时无法获取",
                        "网络公告接口暂时不可用，请稍后重试。",
                        "启动器未能连接 VeriGate 公告接口。此问题不代表访问许可无效，可以稍后重新打开启动器再试。")
                });
        }

        private void RenderAnnouncement()
        {
            AnnouncementViewData announcement = _announcements[_announcementIndex];
            AnnouncementCategoryText.Text = string.IsNullOrWhiteSpace(announcement.Category)
                ? "服务公告"
                : announcement.Category;
            AnnouncementDateText.Text = string.IsNullOrWhiteSpace(announcement.PublishedAt)
                ? "--"
                : announcement.PublishedAt;
            AnnouncementTitleText.Text = string.IsNullOrWhiteSpace(announcement.Title)
                ? "暂无新公告"
                : announcement.Title;
            AnnouncementBodyText.Text = string.IsNullOrWhiteSpace(announcement.Summary)
                ? "当前没有需要特别留意的服务信息。"
                : announcement.Summary;
            AnnouncementIndexText.Text = string.Format(
                "{0:00} / {1:00}",
                _announcementIndex + 1,
                _announcements.Count);

            bool hasHistory = _announcements.Count > 1;
            AnnouncementPreviousButton.IsEnabled = hasHistory;
            AnnouncementNextButton.IsEnabled = hasHistory;
            AnnouncementBackCardOne.Opacity = hasHistory ? 1 : 0;
            AnnouncementBackCardTwo.Opacity = _announcements.Count > 2 ? 1 : 0;
        }

        private void NavigateAnnouncement(int direction)
        {
            if (_announcementTransitioning || _announcements.Count < 2)
            {
                return;
            }

            _announcementTransitioning = true;
            double exitOffset = direction > 0 ? -18 : 18;
            var exitEasing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var exitOpacity = CreateAnimation(1, 0, 120, 0, exitEasing);
            exitOpacity.Completed += delegate
            {
                _announcementIndex =
                    (_announcementIndex + direction + _announcements.Count) %
                    _announcements.Count;
                RenderAnnouncement();

                AnnouncementContentHost.BeginAnimation(OpacityProperty, null);
                AnnouncementContentOffset.BeginAnimation(TranslateTransform.XProperty, null);
                AnnouncementContentHost.Opacity = 0;
                AnnouncementContentOffset.X = direction > 0 ? 18 : -18;

                var enterEasing = new CubicEase { EasingMode = EasingMode.EaseOut };
                var enterOpacity = CreateAnimation(0, 1, 190, 0, enterEasing);
                enterOpacity.Completed += delegate
                {
                    AnnouncementContentHost.BeginAnimation(OpacityProperty, null);
                    AnnouncementContentOffset.BeginAnimation(
                        TranslateTransform.XProperty,
                        null);
                    AnnouncementContentHost.Opacity = 1;
                    AnnouncementContentOffset.X = 0;
                    _announcementTransitioning = false;
                };

                AnnouncementContentHost.BeginAnimation(OpacityProperty, enterOpacity);
                AnnouncementContentOffset.BeginAnimation(
                    TranslateTransform.XProperty,
                    CreateAnimation(
                        AnnouncementContentOffset.X,
                        0,
                        210,
                        0,
                        enterEasing));
            };

            AnnouncementContentHost.BeginAnimation(OpacityProperty, exitOpacity);
            AnnouncementContentOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateAnimation(0, exitOffset, 130, 0, exitEasing));
        }

        public void ShowUpdateDialog(
            string currentVersion,
            string latestVersion,
            string title,
            string notes,
            string packageSize)
        {
            CurrentVersionText.Text = string.IsNullOrWhiteSpace(currentVersion)
                ? "--"
                : currentVersion;
            LatestVersionText.Text = string.IsNullOrWhiteSpace(latestVersion)
                ? "--"
                : latestVersion;
            UpdateTitleText.Text = string.IsNullOrWhiteSpace(title)
                ? "发现新的启动器版本"
                : title;
            UpdateNotesText.Text = string.IsNullOrWhiteSpace(notes)
                ? "此版本包含兼容性和稳定性改进。"
                : notes;
            UpdatePackageSizeText.Text = string.IsNullOrWhiteSpace(packageSize)
                ? "--"
                : packageSize;

            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            UpdateDialogBackdrop.BeginAnimation(OpacityProperty, null);
            UpdateDialogCard.BeginAnimation(OpacityProperty, null);
            UpdateDialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            UpdateDialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            UpdateDialogOffset.BeginAnimation(TranslateTransform.YProperty, null);

            UpdateDialogBackdrop.Visibility = Visibility.Visible;
            UpdateDialogBackdrop.IsHitTestVisible = true;
            UpdateDialogBackdrop.Opacity = 0;
            UpdateDialogCard.Opacity = 0;
            UpdateDialogScale.ScaleX = 0.94;
            UpdateDialogScale.ScaleY = 0.94;
            UpdateDialogOffset.Y = 20;

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            UpdateDialogBackdrop.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 220, 0, easing));
            UpdateDialogCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 260, 50, easing));
            UpdateDialogScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0.94, 1, 330, 50, easing));
            UpdateDialogScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(0.94, 1, 330, 50, easing));
            UpdateDialogOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(20, 0, 330, 50, easing));

            Dispatcher.BeginInvoke(
                new Action(() => UpdateNowButton.Focus()),
                DispatcherPriority.Input);
        }

        public void ShowSuccessDialog()
        {
            RestoreReadyState();
            ClearValidationError();
            _successAcknowledgedRaised = false;

            SuccessDialogBackdrop.BeginAnimation(OpacityProperty, null);
            SuccessDialogCard.BeginAnimation(OpacityProperty, null);
            SuccessDialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            SuccessDialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            SuccessDialogOffset.BeginAnimation(TranslateTransform.YProperty, null);

            SuccessDialogBackdrop.Visibility = Visibility.Visible;
            SuccessDialogBackdrop.IsHitTestVisible = true;
            SuccessDialogBackdrop.Opacity = 0;
            SuccessDialogCard.Opacity = 0;
            SuccessDialogScale.ScaleX = 0.92;
            SuccessDialogScale.ScaleY = 0.92;
            SuccessDialogOffset.Y = 18;

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            SuccessDialogBackdrop.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 220, 0, easing));
            SuccessDialogCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 260, 70, easing));
            SuccessDialogScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0.92, 1, 330, 70, easing));
            SuccessDialogScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(0.92, 1, 330, 70, easing));
            SuccessDialogOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(18, 0, 330, 70, easing));

            Dispatcher.BeginInvoke(
                new Action(() => SuccessCloseButton.Focus()),
                DispatcherPriority.Input);
        }

        private void LoginView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && UpdateDialogBackdrop.Visibility == Visibility.Visible)
            {
                HideUpdateDialog();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape &&
                AnnouncementDialogBackdrop.Visibility == Visibility.Visible)
            {
                HideAnnouncementDialog();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && SuccessDialogBackdrop.Visibility == Visibility.Visible)
            {
                HideSuccessDialog();
                e.Handled = true;
            }
        }

        private void LicenseTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string licenseText = LicenseTextBox.Text ?? string.Empty;
            UpdateLicensePlaceholder();
            LicenseLengthText.Text = string.Format(
                "{0} / {1}",
                licenseText.Length,
                LicenseKeyLength);

            if (!string.IsNullOrWhiteSpace(licenseText))
            {
                ClearValidationError();
            }
        }

        private void LicenseTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            LicensePlaceholder.Visibility = Visibility.Collapsed;
        }

        private void LicenseTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                LoginButton_Click(LoginButton, new RoutedEventArgs());
            }
        }

        private void LicenseTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            LicensePlaceholder.Visibility = string.IsNullOrEmpty(LicenseTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ScrollLicenseToStart();
        }

        private void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clipboardText = Clipboard.GetText().Trim();
                    bool wasTruncated = clipboardText.Length > LicenseKeyLength;
                    LicenseTextBox.Text = wasTruncated
                        ? clipboardText.Substring(0, LicenseKeyLength)
                        : clipboardText;
                    LicenseTextBox.Focus();
                    LicenseTextBox.CaretIndex = 0;
                    ScrollLicenseToStart();

                    if (wasTruncated)
                    {
                        ValidationText.Text = "剪贴板内容超过 78 位，已保留前 78 位。";
                        ValidationText.Foreground = (Brush)FindResource("Brush.Warning");
                        AnimateValidationText();
                    }
                }
            }
            catch
            {
                ValidationText.Text = "无法读取剪贴板，请手动输入访问许可。";
                ValidationText.Foreground = (Brush)FindResource("Brush.Warning");
                AnimateValidationText();
            }
        }

        private void HelpButton_Click(object sender, RoutedEventArgs e)
        {
            ValidationText.Text = "购卡请找代理 QQ：3103073690";
            ValidationText.Foreground = (Brush)FindResource("Brush.LoginText");
            AnimateValidationText();
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            await BeginLoginAsync();
        }

        private async Task BeginLoginAsync()
        {
            string rawLicenseKey = LicenseTextBox.Text ?? string.Empty;
            string licenseKey = rawLicenseKey.Trim();
            if (!string.Equals(rawLicenseKey, licenseKey, StringComparison.Ordinal))
            {
                LicenseTextBox.Text = licenseKey;
            }

            if (licenseKey.Length == 0)
            {
                LicenseTextBox.BorderBrush = (Brush)FindResource("Brush.Danger");
                ValidationText.Text = "请输入访问许可后再继续。";
                ValidationText.Foreground = (Brush)FindResource("Brush.Danger");
                ShakeLicenseInput();
                AnimateValidationText();
                LicenseTextBox.Focus();
                return;
            }

            if (licenseKey.Length != LicenseKeyLength)
            {
                LicenseTextBox.BorderBrush = (Brush)FindResource("Brush.Danger");
                ValidationText.Text = string.Format(
                    "访问许可固定为 78 位，当前已输入 {0} 位。",
                    licenseKey.Length);
                ValidationText.Foreground = (Brush)FindResource("Brush.Danger");
                ShakeLicenseInput();
                AnimateValidationText();
                LicenseTextBox.Focus();
                return;
            }

            LoginButton.IsEnabled = false;
            TrialClaimButton.IsEnabled = false;
            ShowLoginOverlay();
            StartLoadingAnimation();

            // Let WPF render the busy overlay before native verification starts.
            await Task.Delay(80);

            var handler = LoginRequested;
            if (handler != null)
            {
                handler(this, new LoginRequestedEventArgs(licenseKey));
            }
            else
            {
                RestoreReadyState();
            }
        }

        private void TrialClaimButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_trialCampaignActive || _trialClaimBusy || _trialClaimCompleted)
            {
                return;
            }
            _trialClaimBusy = true;
            TrialClaimButton.IsEnabled = false;
            LoginButton.IsEnabled = false;
            TrialClaimButtonText.Text = "正在领取...";
            TrialCampaignStatusText.Text = "正在为此设备创建独立体验资格";
            var handler = TrialClaimRequested;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
            else
            {
                ShowTrialClaimError("领取服务尚未就绪");
            }
        }

        private void SuccessCloseButton_Click(object sender, RoutedEventArgs e)
        {
            HideSuccessDialog();
        }

        private void AnnouncementPreviousButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            NavigateAnnouncement(-1);
        }

        private void AnnouncementNextButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            NavigateAnnouncement(1);
        }

        private void AnnouncementFrontCard_MouseLeftButtonUp(
            object sender,
            MouseButtonEventArgs e)
        {
            ShowAnnouncementDialog();
            e.Handled = true;
        }

        private void AnnouncementCard_MouseEnter(object sender, MouseEventArgs e)
        {
            AnimateAnnouncementHover(true);
        }

        private void AnnouncementCard_MouseLeave(object sender, MouseEventArgs e)
        {
            AnimateAnnouncementHover(false);
        }

        private void AnnouncementDialogCloseButton_Click(object sender, RoutedEventArgs e)
        {
            HideAnnouncementDialog();
        }

        private void AnnouncementDialogAcknowledgeButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            HideAnnouncementDialog();
        }

        private void UpdateCloseButton_Click(object sender, RoutedEventArgs e)
        {
            HideUpdateDialog();
        }

        private void UpdateLaterButton_Click(object sender, RoutedEventArgs e)
        {
            HideUpdateDialog();
        }

        private void UpdateNowButton_Click(object sender, RoutedEventArgs e)
        {
            var handler = UpdateRequested;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void AnimateAnnouncementHover(bool isHovered)
        {
            var easing = new CubicEase
            {
                EasingMode = isHovered
                    ? EasingMode.EaseOut
                    : EasingMode.EaseInOut
            };
            TimeSpan duration = TimeSpan.FromMilliseconds(isHovered ? 180 : 210);

            AnnouncementHoverScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                new DoubleAnimation(isHovered ? 1.012 : 1, duration)
                {
                    EasingFunction = easing
                },
                HandoffBehavior.SnapshotAndReplace);
            AnnouncementHoverScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                new DoubleAnimation(isHovered ? 1.012 : 1, duration)
                {
                    EasingFunction = easing
                },
                HandoffBehavior.SnapshotAndReplace);
            AnnouncementHoverOffset.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(isHovered ? -4 : 0, duration)
                {
                    EasingFunction = easing
                },
                HandoffBehavior.SnapshotAndReplace);
            AnnouncementBackCardOneOffset.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(isHovered ? 7 : 0, duration)
                {
                    EasingFunction = easing
                },
                HandoffBehavior.SnapshotAndReplace);
            AnnouncementBackCardTwoOffset.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(isHovered ? 13 : 0, duration)
                {
                    EasingFunction = easing
                },
                HandoffBehavior.SnapshotAndReplace);
        }

        public void RestoreReadyState()
        {
            StopLoadingAnimation();
            LoginButton.IsEnabled = true;
            TrialClaimButton.IsEnabled =
                _trialCampaignActive &&
                !_trialClaimBusy &&
                !_trialClaimCompleted;

            if (LoginOverlay.Visibility != Visibility.Visible)
            {
                return;
            }

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            fade.Completed += delegate
            {
                LoginOverlay.Visibility = Visibility.Collapsed;
                LoginOverlay.Opacity = 0;
            };
            LoginOverlay.BeginAnimation(OpacityProperty, fade);
        }

        public void ShowLaunchProgress()
        {
            LoginButton.IsEnabled = false;
            TrialClaimButton.IsEnabled = false;
            SetLaunchProgress(
                20,
                "正在准备核心组件",
                "登录验证已通过，正在确认游戏进程。",
                true);
            ShowProgressOverlay();
            StartLoadingAnimation();
        }

        public void UpdateLaunchProgress(int percent, string title, string detail)
        {
            SetLaunchProgress(percent, title, detail, false);
        }

        public void ShowVerificationError(string message)
        {
            RestoreReadyState();
            ValidationText.Text = string.IsNullOrWhiteSpace(message)
                ? "网络验证失败，请稍后重试。"
                : message;
            ValidationText.Foreground = (Brush)FindResource("Brush.Danger");
            AnimateValidationText();
            LicenseTextBox.Focus();
            LicenseTextBox.SelectAll();
        }

        private void ShowLoginOverlay()
        {
            SetLaunchProgress(
                6,
                "正在验证访问许可",
                "正在建立安全会话。",
                true);
            ShowProgressOverlay();
        }

        private void ShowProgressOverlay()
        {
            LoginOverlay.BeginAnimation(OpacityProperty, null);
            LoginOverlay.Visibility = Visibility.Visible;
            LoginOverlay.Opacity = 0;
            LoginOverlay.BeginAnimation(
                OpacityProperty,
                CreateAnimation(
                    0,
                    1,
                    190,
                    0,
                    new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        }

        private void SetLaunchProgress(
            int percent,
            string title,
            string detail,
            bool reset)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            if (!reset && clamped < _launchProgress)
            {
                clamped = _launchProgress;
            }

            double previous = reset
                ? clamped / 100.0
                : LaunchProgressFillScale.ScaleX;
            _launchProgress = clamped;
            LaunchProgressTitleText.Text = string.IsNullOrWhiteSpace(title)
                ? "正在准备游戏"
                : title;
            LaunchProgressDetailText.Text = string.IsNullOrWhiteSpace(detail)
                ? "请稍候，不要关闭窗口。"
                : detail;
            LaunchProgressPercentText.Text = clamped.ToString("00") + "%";

            LaunchProgressFillScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                null);
            LaunchProgressFillScale.ScaleX = previous;
            if (reset)
            {
                LaunchProgressFillScale.ScaleX = clamped / 100.0;
            }
            else
            {
                LaunchProgressFillScale.BeginAnimation(
                    ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(
                        previous,
                        clamped / 100.0,
                        TimeSpan.FromMilliseconds(240))
                    {
                        EasingFunction = new CubicEase
                        {
                            EasingMode = EasingMode.EaseOut
                        }
                    },
                    HandoffBehavior.SnapshotAndReplace);
            }

            UpdateLaunchStages(clamped);
            if (clamped >= 100)
            {
                StopLoadingAnimation();
            }
        }

        private void UpdateLaunchStages(int percent)
        {
            SetLaunchStage(
                LaunchStageAuthorizationDot,
                LaunchStageAuthorizationText,
                "权限复核",
                percent < 34,
                percent >= 34);
            SetLaunchStage(
                LaunchStageDownloadDot,
                LaunchStageDownloadText,
                "核心下载",
                percent >= 34 && percent < 68,
                percent >= 68);
            SetLaunchStage(
                LaunchStageValidationDot,
                LaunchStageValidationText,
                "完整性验证",
                percent >= 68 && percent < 76,
                percent >= 76);
            SetLaunchStage(
                LaunchStageInjectionDot,
                LaunchStageInjectionText,
                "游戏注入",
                percent >= 76 && percent < 100,
                percent >= 100);
        }

        private void SetLaunchStage(
            Ellipse dot,
            TextBlock label,
            string name,
            bool active,
            bool completed)
        {
            if (completed)
            {
                dot.Fill = (Brush)FindResource("Brush.Success");
                label.Foreground = (Brush)FindResource("Brush.LoginText");
                label.FontWeight = FontWeights.SemiBold;
                label.Text = name + " · 完成";
                return;
            }

            if (active)
            {
                dot.Fill = (Brush)FindResource("Brush.LoginAccent");
                label.Foreground = (Brush)FindResource("Brush.LoginText");
                label.FontWeight = FontWeights.SemiBold;
                label.Text = name + " · 进行中";
                return;
            }

            dot.Fill = new SolidColorBrush(Color.FromRgb(200, 198, 192));
            label.Foreground = (Brush)FindResource("Brush.LoginSubtle");
            label.FontWeight = FontWeights.Normal;
            label.Text = name + " · 等待";
        }

        private void ShowAnnouncementDialog()
        {
            AnnouncementViewData announcement = _announcements[_announcementIndex];
            AnnouncementDetailCategoryText.Text =
                string.IsNullOrWhiteSpace(announcement.Category)
                    ? "服务公告"
                    : announcement.Category;
            AnnouncementDetailDateText.Text =
                string.IsNullOrWhiteSpace(announcement.PublishedAt)
                    ? "--"
                    : announcement.PublishedAt;
            AnnouncementDetailTitleText.Text =
                string.IsNullOrWhiteSpace(announcement.Title)
                    ? "暂无新公告"
                    : announcement.Title;
            AnnouncementDetailBodyText.Text =
                string.IsNullOrWhiteSpace(announcement.Details)
                    ? announcement.Summary
                    : announcement.Details;
            AnnouncementDetailIndexText.Text = string.Format(
                "NOTICE {0:00} / {1:00}",
                _announcementIndex + 1,
                _announcements.Count);

            AnnouncementDialogBackdrop.BeginAnimation(OpacityProperty, null);
            AnnouncementDialogCard.BeginAnimation(OpacityProperty, null);
            AnnouncementDialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            AnnouncementDialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            AnnouncementDialogOffset.BeginAnimation(TranslateTransform.YProperty, null);

            AnnouncementDialogBackdrop.Visibility = Visibility.Visible;
            AnnouncementDialogBackdrop.IsHitTestVisible = true;
            AnnouncementDialogBackdrop.Opacity = 0;
            AnnouncementDialogCard.Opacity = 0;
            AnnouncementDialogScale.ScaleX = 0.94;
            AnnouncementDialogScale.ScaleY = 0.94;
            AnnouncementDialogOffset.Y = 18;

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            AnnouncementDialogBackdrop.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 210, 0, easing));
            AnnouncementDialogCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 250, 45, easing));
            AnnouncementDialogScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0.94, 1, 320, 45, easing));
            AnnouncementDialogScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(0.94, 1, 320, 45, easing));
            AnnouncementDialogOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(18, 0, 320, 45, easing));

            Dispatcher.BeginInvoke(
                new Action(() => AnnouncementDialogAcknowledgeButton.Focus()),
                DispatcherPriority.Input);
        }

        private void HideAnnouncementDialog()
        {
            if (AnnouncementDialogBackdrop.Visibility != Visibility.Visible)
            {
                return;
            }

            AnnouncementDialogBackdrop.IsHitTestVisible = false;
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var fadeBackdrop = CreateAnimation(1, 0, 180, 0, easing);
            fadeBackdrop.Completed += delegate
            {
                AnnouncementDialogBackdrop.Visibility = Visibility.Collapsed;
                AnnouncementDialogBackdrop.Opacity = 0;
                Activate();
            };

            AnnouncementDialogBackdrop.BeginAnimation(OpacityProperty, fadeBackdrop);
            AnnouncementDialogCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(1, 0, 145, 0, easing));
            AnnouncementDialogScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(1, 0.97, 170, 0, easing));
            AnnouncementDialogScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(1, 0.97, 170, 0, easing));
            AnnouncementDialogOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(0, 10, 170, 0, easing));
        }

        private void HideSuccessDialog()
        {
            if (SuccessDialogBackdrop.Visibility != Visibility.Visible)
            {
                return;
            }

            SuccessDialogBackdrop.IsHitTestVisible = false;
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseIn };

            var fadeBackdrop = CreateAnimation(1, 0, 190, 0, easing);
            fadeBackdrop.Completed += delegate
            {
                SuccessDialogBackdrop.Visibility = Visibility.Collapsed;
                SuccessDialogBackdrop.Opacity = 0;
                if (_successAcknowledgedRaised)
                {
                    return;
                }

                _successAcknowledgedRaised = true;
                var handler = SuccessAcknowledged;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };

            SuccessDialogBackdrop.BeginAnimation(OpacityProperty, fadeBackdrop);
            SuccessDialogCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(1, 0, 150, 0, easing));
            SuccessDialogScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(1, 0.96, 180, 0, easing));
            SuccessDialogScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(1, 0.96, 180, 0, easing));
            SuccessDialogOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(0, 10, 180, 0, easing));
        }

        private void HideUpdateDialog()
        {
            if (UpdateDialogBackdrop.Visibility != Visibility.Visible)
            {
                return;
            }

            UpdateDialogBackdrop.IsHitTestVisible = false;
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var fadeBackdrop = CreateAnimation(1, 0, 190, 0, easing);
            fadeBackdrop.Completed += delegate
            {
                UpdateDialogBackdrop.Visibility = Visibility.Collapsed;
                UpdateDialogBackdrop.Opacity = 0;
                Activate();
            };

            UpdateDialogBackdrop.BeginAnimation(OpacityProperty, fadeBackdrop);
            UpdateDialogCard.BeginAnimation(
                OpacityProperty,
                CreateAnimation(1, 0, 150, 0, easing));
            UpdateDialogScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(1, 0.97, 180, 0, easing));
            UpdateDialogScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(1, 0.97, 180, 0, easing));
            UpdateDialogOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(0, 12, 180, 0, easing));
        }

        private void StartLoadingAnimation()
        {
            _loadingAnimation = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(820))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            };
            LoadingRotation.BeginAnimation(
                RotateTransform.AngleProperty,
                _loadingAnimation,
                HandoffBehavior.SnapshotAndReplace);
        }

        private void StopLoadingAnimation()
        {
            LoadingRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        private void ShakeLicenseInput()
        {
            var shake = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(320)
            };
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(-7, KeyTime.FromPercent(0.16)));
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(6, KeyTime.FromPercent(0.32)));
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(-4, KeyTime.FromPercent(0.5)));
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(3, KeyTime.FromPercent(0.68)));
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(-1, KeyTime.FromPercent(0.84)));
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1)));

            LicenseInputOffset.BeginAnimation(
                TranslateTransform.XProperty,
                shake,
                HandoffBehavior.SnapshotAndReplace);
        }

        private void AnimateValidationText()
        {
            ValidationText.BeginAnimation(
                OpacityProperty,
                CreateAnimation(
                    0.25,
                    1,
                    180,
                    0,
                    new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        }

        private void ClearValidationError()
        {
            LicenseTextBox.BorderBrush = (Brush)FindResource("Brush.LoginBorder");
            ValidationText.Text = LicenseTextBox.Text.Length == LicenseKeyLength
                ? "长度正确，许可仅保存在本机。"
                : "许可固定为 78 位，仅保存在本机。";
            ValidationText.Foreground = (Brush)FindResource("Brush.LoginMuted");
        }

        private void UpdateLicensePlaceholder()
        {
            LicensePlaceholder.Visibility =
                string.IsNullOrEmpty(LicenseTextBox.Text) &&
                !LicenseTextBox.IsKeyboardFocused
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private void ScrollLicenseToStart()
        {
            Dispatcher.BeginInvoke(
                new Action(() => LicenseTextBox.ScrollToHorizontalOffset(0)),
                DispatcherPriority.Background);
        }

        private static DoubleAnimation CreateAnimation(
            double from,
            double to,
            int durationMilliseconds,
            int delayMilliseconds,
            IEasingFunction easing)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMilliseconds))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
                EasingFunction = easing,
                FillBehavior = FillBehavior.HoldEnd
            };
        }
    }
}
