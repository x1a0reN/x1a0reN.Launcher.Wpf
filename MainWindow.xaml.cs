using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using X1a0reN.Launcher.Injection;
using X1a0reN.Launcher.Verification;
using X1a0reN.Launcher.Views;

namespace X1a0reN.Launcher
{
    public partial class MainWindow : Window
    {
        private const double NormalCornerRadius = 15;
        private const int RunnerFrameCount = 8;
        private static readonly string[] RunnerClassNames = { "Purple", "Cyan", "Heavy" };
        private readonly object _authorizationSync = new object();
        private readonly LoginView _loginView;
        private readonly DispatcherTimer _runnerFrameTimer;
        private readonly ImageSource[] _activeRunnerFrames;
        private IntPtr _windowHandle;
        private int _runnerFrameIndex;
        private bool _startupPlayed;
        private bool _windowTransitionRunning;
        private bool _allowClose;
        private bool _authorized;
        private bool _verificationRunning;
        private DateTime _authorizationExpiresAtUtc;
        private GameInjectionService _injectionService;
        private VeriGateClient _veriGateClient;
        private string _activeLicenseKey;
#if SURVIVAL_EDITION
        private string _survivalEdition;
        private List<ulong> _survivalProtectedIds;
#endif

        public MainWindow()
        {
            InitializeComponent();
            Assembly launcherAssembly = Assembly.GetExecutingAssembly();
            InjectionLog.Write(
                "launcher started path=" + launcherAssembly.Location +
                " version=" + launcherAssembly.GetName().Version +
                " " + LauncherDiagnostics.FileSummary(launcherAssembly.Location));
            InjectionLog.Write(
                "launcher environment " + LauncherDiagnostics.EnvironmentSummary());
            try
            {
                CompilerReferencePack.EnsureReleased();
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "compiler reference pack startup release failed",
                    error);
            }

            _activeRunnerFrames = LoadRunnerFrames(SelectRunnerClassName());
            ActiveRunnerImage.Source = _activeRunnerFrames[0];
            _runnerFrameTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(80)
            };
            _runnerFrameTimer.Tick += RunnerFrameTimer_Tick;

            _loginView = new LoginView();
            _loginView.LoginRequested += LoginView_LoginRequested;
            _loginView.TrialClaimRequested += LoginView_TrialClaimRequested;
            string savedAccessLicense = VeriGateCredentialStore.Load();
            _loginView.SetSavedAccessLicense(savedAccessLicense);
            if (!string.IsNullOrEmpty(savedAccessLicense))
            {
                PublicTrialReceipt receipt =
                    VeriGateCredentialStore.LoadPublicTrialReceipt();
                if (receipt != null)
                {
                    _loginView.SetClaimedTrialCampaign(
                        receipt.EntitlementExpiresAtUtc);
                }
            }
            ViewHost.Content = _loginView;

            SourceInitialized += MainWindow_SourceInitialized;
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_startupPlayed)
            {
                return;
            }

            _startupPlayed = true;
            Task announcementTask = LoadPublicAnnouncementsAsync();
            Task trialCampaignTask = LoadPublicTrialCampaignAsync();
            await PlayStartupSequenceAsync();
            await Task.WhenAll(announcementTask, trialCampaignTask);
        }

        private async Task LoadPublicAnnouncementsAsync()
        {
            try
            {
                SoftwareAnnouncementDescriptor[] announcements =
                    await PublicAnnouncementClient.GetAsync();
                _loginView.SetAnnouncements(
                    BuildAnnouncementViewData(announcements));
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "public announcement load failed",
                    error);
                _loginView.ShowAnnouncementLoadError();
            }
        }

        private async Task LoadPublicTrialCampaignAsync()
        {
            try
            {
                PublicTrialCampaignDescriptor campaign = await Task.Run(
                    () => VeriGateClient.GetPublicTrialCampaign());
                _loginView.SetTrialCampaign(
                    campaign.Name,
                    campaign.State,
                    campaign.RemainingClaims);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "public trial campaign load failed",
                    error);
                _loginView.ShowTrialCampaignLoadError();
            }
        }

        private async Task PlayStartupSequenceAsync()
        {
            var revealEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var progressEase = new QuadraticEase { EasingMode = EasingMode.EaseInOut };

            SplashMark.BeginAnimation(OpacityProperty, CreateAnimation(0, 1, 360, 80, revealEase));
            SplashMarkScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0.82, 1, 430, 80, revealEase));
            SplashMarkScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(0.82, 1, 430, 80, revealEase));
            SplashMarkOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(12, 0, 430, 80, revealEase));

            SplashIdentity.BeginAnimation(OpacityProperty, CreateAnimation(0, 1, 380, 220, revealEase));
            SplashIdentityOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(10, 0, 420, 220, revealEase));

            SplashDiagonal.BeginAnimation(OpacityProperty, CreateAnimation(0, 0.72, 700, 180, revealEase));
            SplashProgressScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0, 1, 1180, 300, progressEase));
            SplashProgressHead.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 180, 300, revealEase));
            SplashProgressHeadOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateAnimation(0, 287, 1180, 300, progressEase));

            RunnerSpriteHost.BeginAnimation(OpacityProperty, CreateAnimation(0, 1, 220, 280, revealEase));
            RunnerSpriteHostScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(0.96, 1, 300, 280, revealEase));
            RunnerSpriteHostScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(0.96, 1, 300, 280, revealEase));
            RunnerSpriteHostOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateAnimation(-94, 204, 1180, 300, progressEase));
            BeginRunnerLoopAnimations();

            await Task.Delay(520);
            SplashStatusText.Text = "正在加载界面资源";
            AnimateStatusText();

            await Task.Delay(480);
            SplashStatusText.Text = "正在建立安全会话";
            AnimateStatusText();

            await Task.Delay(390);
            SplashStatusText.Text = "准备完成";
            AnimateStatusText();

            await Task.Delay(220);

            ViewHost.IsHitTestVisible = true;
            ViewHost.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0, 1, 460, 0, revealEase));
            _loginView.PlayEntranceAnimation();

            StartupOverlay.BeginAnimation(
                OpacityProperty,
                CreateAnimation(1, 0, 380, 0, new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            StartupScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(1, 1.018, 380, 0, revealEase));
            StartupScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(1, 1.018, 380, 0, revealEase));

            await Task.Delay(400);
            StartupOverlay.Visibility = Visibility.Collapsed;
            StartupOverlay.IsHitTestVisible = false;
            StopRunnerLoopAnimations();
            _loginView.Activate();
        }

        private void BeginRunnerLoopAnimations()
        {
            _runnerFrameIndex = 0;
            ActiveRunnerImage.Source = _activeRunnerFrames[_runnerFrameIndex];
            _runnerFrameTimer.Start();

            RunnerDustOne.BeginAnimation(
                OpacityProperty,
                CreateLoopAnimation(0.52, 0.04, 260, 320, false));
            RunnerDustOneOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateLoopAnimation(0, -18, 260, 320, false));
            RunnerDustTwo.BeginAnimation(
                OpacityProperty,
                CreateLoopAnimation(0.38, 0.02, 310, 430, false));
            RunnerDustTwoOffset.BeginAnimation(
                TranslateTransform.XProperty,
                CreateLoopAnimation(0, -14, 310, 430, false));
        }

        private void StopRunnerLoopAnimations()
        {
            _runnerFrameTimer.Stop();
            RunnerDustOne.BeginAnimation(OpacityProperty, null);
            RunnerDustOneOffset.BeginAnimation(TranslateTransform.XProperty, null);
            RunnerDustTwo.BeginAnimation(OpacityProperty, null);
            RunnerDustTwoOffset.BeginAnimation(TranslateTransform.XProperty, null);
        }

        private void RunnerFrameTimer_Tick(object sender, EventArgs e)
        {
            _runnerFrameIndex = (_runnerFrameIndex + 1) % _activeRunnerFrames.Length;
            ActiveRunnerImage.Source = _activeRunnerFrames[_runnerFrameIndex];
        }

        private static string SelectRunnerClassName()
        {
            var randomBytes = Guid.NewGuid().ToByteArray();
            var randomIndex = BitConverter.ToUInt16(randomBytes, 0) % RunnerClassNames.Length;
            return RunnerClassNames[randomIndex];
        }

        private static ImageSource[] LoadRunnerFrames(string className)
        {
            var frames = new ImageSource[RunnerFrameCount];
            for (var index = 0; index < frames.Length; index++)
            {
                var resourceUri = string.Format(
                    "pack://application:,,,/x1a0reN.Launcher;component/Assets/Game/Runners/Animated/{0}/Runner.{0}.Cycle.{1:D2}.png",
                    className,
                    index + 1);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(resourceUri, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                frames[index] = bitmap;
            }

            return frames;
        }

        private void AnimateStatusText()
        {
            SplashStatusText.BeginAnimation(
                OpacityProperty,
                CreateAnimation(0.25, 1, 180, 0, new QuadraticEase { EasingMode = EasingMode.EaseOut }));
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

        private static DoubleAnimation CreateLoopAnimation(
            double from,
            double to,
            int durationMilliseconds,
            int delayMilliseconds,
            bool autoReverse)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMilliseconds))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMilliseconds),
                AutoReverse = autoReverse,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
        }

        private async void LoginView_LoginRequested(object sender, LoginRequestedEventArgs e)
        {
            if (_verificationRunning)
            {
                return;
            }

            if (!GameInjectionService.IsGameRunning())
            {
                _loginView.ShowVerificationError(
                    "请先启动游戏，确认游戏主窗口出现后再进行登录验证。");
                return;
            }

            _verificationRunning = true;
            _authorized = false;
            VeriGateClient nextClient = null;
            try
            {
                _loginView.UpdateLaunchProgress(
                    10,
                    "正在初始化安全客户端",
                    "正在加载设备凭据与网络配置。");
                _loginView.UpdateLaunchProgress(
                    14,
                    "正在验证访问许可",
                    "正在向服务器提交设备绑定与准入验证。");
                AuthorizedClientResult authorization =
                    await VeriGateClient.OpenAuthorizedAsync(e.LicenseKey);
                nextClient = authorization.Client;
                VerifyDecision decision = authorization.Decision;
                _loginView.SetAnnouncements(
                    BuildAnnouncementViewData(decision.Announcements));
                if (!decision.Allowed)
                {
                    _loginView.ShowVerificationError(
                        "访问未获授权（" + decision.ReasonCode + "）。");
                    return;
                }

                try
                {
                    if (_loginView.RememberAccessLicense)
                    {
                        VeriGateCredentialStore.Save(e.LicenseKey);
                    }
                    else
                    {
                        VeriGateCredentialStore.Forget();
                    }
                }
                catch (Exception error)
                {
                    InjectionLog.WriteException(
                        "unable to update remembered access license",
                        error);
                }
                ReleaseAuthorizationClient("before replacing authorization");
                lock (_authorizationSync)
                {
                    _veriGateClient = nextClient;
                    _authorizationExpiresAtUtc = decision.ExpiresAt.ToUniversalTime();
                    _activeLicenseKey = e.LicenseKey.Trim();
                }
                nextClient = null;
                _authorized = true;
                _loginView.UpdateLaunchProgress(
                    20,
                    "登录验证已通过",
                    "访问许可有效，可以继续准备核心组件。");
                StartAuthorizedInjection();
            }
            catch (VeriGateException error)
            {
                InjectionLog.WriteException(
                    "login authorization failed code=" + error.ErrorCode,
                    error);
                _loginView.ShowVerificationError(error.Message);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "login authorization failed",
                    error);
                _loginView.ShowVerificationError("网络验证初始化失败，请稍后重试。");
            }
            finally
            {
                if (nextClient != null)
                {
                    nextClient.Dispose();
                }
                _verificationRunning = false;
            }
        }

        private async void LoginView_TrialClaimRequested(
            object sender,
            EventArgs e)
        {
            try
            {
                PublicTrialClaimDescriptor claim = await Task.Run(
                    () => VeriGateClient.ClaimPublicTrialCampaign());
                VeriGateCredentialStore.Save(claim.CardSecret);
                try
                {
                    VeriGateCredentialStore.SavePublicTrialReceipt(
                        claim.EntitlementExpiresAt);
                }
                catch (Exception error)
                {
                    InjectionLog.WriteException(
                        "public trial receipt save failed",
                        error);
                }
                _loginView.SetSavedAccessLicense(claim.CardSecret);
                _loginView.CompleteTrialClaim(claim.EntitlementExpiresAt);
                InjectionLog.Write(
                    "public trial claim saved entitlement_expires_at=" +
                    claim.EntitlementExpiresAt.ToUniversalTime().ToString("o"));
                await _loginView.BeginAutomaticLoginAsync(claim.CardSecret);
            }
            catch (VeriGateException error)
            {
                InjectionLog.WriteException(
                    "public trial claim failed code=" + error.ErrorCode,
                    error);
                _loginView.ShowTrialClaimError(
                    TrialClaimErrorMessage(error.ErrorCode));
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "public trial claim failed",
                    error);
                _loginView.ShowTrialClaimError(
                    "领取失败，请稍后重试");
            }
        }

        private static string TrialClaimErrorMessage(uint errorCode)
        {
            switch (errorCode)
            {
                case 3:
                    return "当前不在领取时间或活动已关闭";
                case 4:
                    return "该设备已领取，请使用本机已保存的访问许可";
                case 7:
                    return "领取服务暂时不可用，请稍后重试";
                case 8:
                    return "Windows 安全存储不可用";
                default:
                    return "领取失败，请稍后重试";
            }
        }

        private static IEnumerable<AnnouncementViewData>
            BuildAnnouncementViewData(
                IEnumerable<SoftwareAnnouncementDescriptor> announcements)
        {
            var result = new List<AnnouncementViewData>();
            if (announcements == null)
            {
                return result;
            }

            foreach (SoftwareAnnouncementDescriptor announcement in announcements)
            {
                if (announcement == null)
                {
                    continue;
                }
                result.Add(new AnnouncementViewData(
                    AnnouncementCategory(announcement.Severity),
                    announcement.PublishedAt.ToLocalTime().ToString("yyyy.MM.dd"),
                    announcement.Title,
                    AnnouncementSummary(announcement.Content),
                    announcement.Content));
            }
            return result;
        }

        private static string AnnouncementCategory(string severity)
        {
            switch (severity)
            {
                case "critical":
                    return "重要公告";
                case "warning":
                    return "维护公告";
                default:
                    return "服务公告";
            }
        }

        private static string AnnouncementSummary(string content)
        {
            string normalized = (content ?? string.Empty)
                .Replace("\r\n", "\n")
                .Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            string summary = string.Empty;
            for (int index = 0; index < lines.Length; index++)
            {
                if (!string.IsNullOrWhiteSpace(lines[index]))
                {
                    summary = lines[index].Trim();
                    break;
                }
            }
            if (summary.Length <= 96)
            {
                return summary;
            }
            return summary.Substring(0, 95).TrimEnd() + "…";
        }

        private void StartAuthorizedInjection()
        {
            if (!_authorized || _injectionService != null)
            {
                return;
            }

            try
            {
                _loginView.ShowLaunchProgress();
                _injectionService = new GameInjectionService();
                _injectionService.Start(
                    AcquireCorePayloadForInjection,
                    CompleteAuthorizationHandoff,
                    GameInjectionProgressChanged,
                    GameInjectionCompleted,
                    GameInjectionFailed);
                _runnerFrameTimer.Stop();
                InjectionLog.Write(
                    "launcher remains visible while injecting already-running ASWII");
            }
            catch (GameNotRunningException error)
            {
                InjectionLog.Write(
                    "existing game disappeared before injection: " +
                    error.Message);
                if (_injectionService != null)
                {
                    _injectionService.Dispose();
                    _injectionService = null;
                }
                ReleaseAuthorizationClient("game disappeared before injection");
                ShowInTaskbar = true;
                Show();
                Activate();
                _loginView.ShowVerificationError(error.Message);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "unable to start game monitor",
                    error);
                if (_injectionService != null)
                {
                    _injectionService.Dispose();
                    _injectionService = null;
                }
                ReleaseAuthorizationClient("injection monitor start failure");
                ShowInTaskbar = true;
                Show();
                Activate();
                _loginView.ShowVerificationError("后台注入服务启动失败，请重新登录。");
            }
        }

        private byte[] AcquireCorePayloadForInjection()
        {
            VeriGateClient client;
            lock (_authorizationSync)
            {
                client = _veriGateClient;
                if (client == null)
                {
                    return null;
                }
            }

            ReportInjectionProgress(
                30,
                "正在复核访问许可",
                "正在刷新短期会话并获取最新核心版本。");
            InjectionLog.Write("core payload authorization started");
            VerifyDecision decision = client.AuthorizeAsync().GetAwaiter().GetResult();
            if (!decision.Allowed)
            {
                InjectionLog.Write(
                    "core payload authorization rejected reason=" +
                    decision.ReasonCode);
                return null;
            }
            lock (_authorizationSync)
            {
                if (!ReferenceEquals(client, _veriGateClient))
                {
                    return null;
                }
                _authorizationExpiresAtUtc = decision.ExpiresAt.ToUniversalTime();
            }
            ReportInjectionProgress(
                38,
                "访问许可已确认",
                "服务器授权有效，正在准备受保护下载。");
            InjectionLog.Write("core payload download started");
            ReportInjectionProgress(
                44,
                "正在下载核心组件",
                "正在获取最新密文并由安全 SDK 解密验证。");
#if SURVIVAL_EDITION
            _survivalEdition = DetermineSurvivalEdition(decision.Capability);
            _survivalProtectedIds =
                decision.ProtectedCharacterIds ?? new List<ulong>();
            CorePayloadDescriptor survivalPayload =
                _survivalEdition == "releasea"
                    ? decision.SurvivalPayloadCustom
                    : decision.SurvivalPayloadNormal;
            byte[] payload = client.DownloadCorePayloadAsync(survivalPayload)
                .GetAwaiter()
                .GetResult();
#else
            byte[] payload = client.DownloadCorePayloadAsync(decision.CorePayload)
                .GetAwaiter()
                .GetResult();
#endif
            InjectionLog.Write(
                "core payload download completed bytes=" + payload.Length);
            ReportInjectionProgress(
                76,
                "下载与完整性验证完成",
                "已验证 " + FormatPayloadBytes(payload.Length) +
                " 核心组件，正在进入注入阶段。");
            return payload;
        }

        private bool CompleteAuthorizationHandoff(int processId)
        {
            VeriGateClient client;
            string activeLicenseKey;
            lock (_authorizationSync)
            {
                client = _veriGateClient;
                activeLicenseKey = _activeLicenseKey;
                if (client == null || string.IsNullOrEmpty(activeLicenseKey))
                {
                    return false;
                }
            }

            Exception failure = null;
            try
            {
#if SURVIVAL_EDITION
                VeriGateCredentialStore.SaveSurvivalHandoff(
                    processId,
                    activeLicenseKey,
                    _survivalEdition,
                    _survivalProtectedIds);
#else
                VeriGateCredentialStore.SaveHandoff(
                    processId,
                    activeLicenseKey);
#endif
                InjectionLog.Write(
                    "one-time DLL credential prepared targetPid=" + processId);
                client.LogoutAsync().GetAwaiter().GetResult();
                InjectionLog.Write(
                    "launcher session logged out for DLL handoff targetPid=" +
                    processId);
            }
            catch (Exception error)
            {
                failure = error;
                InjectionLog.WriteException(
                    "launcher session logout failed during handoff targetPid=" +
                    processId,
                    error);
                VeriGateCredentialStore.ForgetHandoff(processId);
            }
            finally
            {
                lock (_authorizationSync)
                {
                    if (ReferenceEquals(client, _veriGateClient))
                    {
                        _veriGateClient = null;
                        _authorizationExpiresAtUtc = DateTime.MinValue;
                        _authorized = false;
                        _activeLicenseKey = null;
                    }
                }
                client.Dispose();
            }

            return failure == null;
        }

#if SURVIVAL_EDITION
        private static string DetermineSurvivalEdition(string capability)
        {
            if (string.Equals(
                capability,
                "survival.custom",
                StringComparison.OrdinalIgnoreCase))
            {
                return "releasea";
            }
            return "normal";
        }
#endif

        private void GameInjectionProgressChanged(
            int percent,
            string title,
            string detail)
        {
            ReportInjectionProgress(percent, title, detail);
        }

        private void ReportInjectionProgress(
            int percent,
            string title,
            string detail)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                _loginView.UpdateLaunchProgress(percent, title, detail);
            }));
        }

        private static string FormatPayloadBytes(int bytes)
        {
            if (bytes >= 1024 * 1024)
            {
                return (bytes / 1024d / 1024d).ToString("0.00") + " MB";
            }
            return Math.Max(1, bytes / 1024).ToString() + " KB";
        }

        private void ReleaseAuthorizationClient(string context)
        {
            VeriGateClient client;
            lock (_authorizationSync)
            {
                client = _veriGateClient;
                _veriGateClient = null;
                _authorizationExpiresAtUtc = DateTime.MinValue;
                _authorized = false;
                _activeLicenseKey = null;
            }

            if (client == null)
            {
                return;
            }

            try
            {
                client.LogoutAsync().GetAwaiter().GetResult();
                InjectionLog.Write("launcher session logged out " + context);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException(
                    "launcher session logout failed " + context,
                    error);
            }
            finally
            {
                client.Dispose();
            }
        }

        private void GameInjectionCompleted(int processId)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                CompleteSuccessfulInjection(processId);
            }));
        }

        private async void CompleteSuccessfulInjection(int processId)
        {
            _loginView.UpdateLaunchProgress(
                100,
                "注入成功",
                "核心组件已经运行，启动器即将自动关闭。");
            InjectionLog.Write(
                "launcher showing completed state after successful injection targetPid=" +
                processId);
            await Task.Delay(700);

            _windowTransitionRunning = true;
            IsHitTestVisible = false;
            PlayWindowExitAnimation(220, 0.98, 6, delegate
            {
                InjectionLog.Write(
                    "launcher exiting after successful injection targetPid=" +
                    processId);
                _allowClose = true;
                Close();
                Application.Current.Shutdown();
            });
        }

        private void GameInjectionFailed(string message)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                InjectionLog.Write("returning to login after injection failure");
                if (_injectionService != null)
                {
                    _injectionService.Dispose();
                    _injectionService = null;
                }
                ReleaseAuthorizationClient("after injection failure");
                ShowInTaskbar = true;
                Show();
                Activate();
                _loginView.ShowVerificationError(message);
            }));
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1 && e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_windowTransitionRunning)
            {
                return;
            }

            _windowTransitionRunning = true;
            IsHitTestVisible = false;
            PlayWindowExitAnimation(170, 0.975, 9, delegate
            {
                WindowState = WindowState.Minimized;
                ResetWindowTransition();
            });
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_allowClose)
            {
                if (_injectionService != null)
                {
                    _injectionService.Dispose();
                    _injectionService = null;
                }
                ReleaseAuthorizationClient("on close");
                return;
            }

            e.Cancel = true;
            if (_windowTransitionRunning)
            {
                return;
            }

            _windowTransitionRunning = true;
            IsHitTestVisible = false;
            PlayWindowExitAnimation(190, 0.96, 8, delegate
            {
                _allowClose = true;
                Close();
            });
        }

        private void PlayWindowExitAnimation(
            int durationMilliseconds,
            double targetScale,
            double targetOffsetY,
            Action completed)
        {
            var easing = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var fade = CreateAnimation(Opacity, 0, durationMilliseconds, 0, easing);
            fade.Completed += delegate { completed(); };

            BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
            WindowTransitionScale.BeginAnimation(
                ScaleTransform.ScaleXProperty,
                CreateAnimation(1, targetScale, durationMilliseconds, 0, easing),
                HandoffBehavior.SnapshotAndReplace);
            WindowTransitionScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                CreateAnimation(1, targetScale, durationMilliseconds, 0, easing),
                HandoffBehavior.SnapshotAndReplace);
            WindowTransitionOffset.BeginAnimation(
                TranslateTransform.YProperty,
                CreateAnimation(0, targetOffsetY, durationMilliseconds, 0, easing),
                HandoffBehavior.SnapshotAndReplace);
        }

        private void ResetWindowTransition()
        {
            BeginAnimation(OpacityProperty, null);
            WindowTransitionScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            WindowTransitionScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WindowTransitionOffset.BeginAnimation(TranslateTransform.YProperty, null);

            Opacity = 1;
            WindowTransitionScale.ScaleX = 1;
            WindowTransitionScale.ScaleY = 1;
            WindowTransitionOffset.Y = 0;
            IsHitTestVisible = true;
            _windowTransitionRunning = false;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (WindowFrame == null)
            {
                return;
            }

            bool maximized = WindowState == WindowState.Maximized;
            WindowFrame.CornerRadius = maximized
                ? new CornerRadius(0)
                : new CornerRadius(NormalCornerRadius);
            WindowFrame.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);

            Dispatcher.BeginInvoke(new Action(UpdateWindowRegion), DispatcherPriority.Render);
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(UpdateWindowRegion), DispatcherPriority.Render);
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            _windowHandle = new WindowInteropHelper(this).Handle;
            UpdateWindowRegion();
        }

        private void UpdateWindowRegion()
        {
            if (_windowHandle == IntPtr.Zero || !GetWindowRect(_windowHandle, out RECT bounds))
            {
                return;
            }

            int width = bounds.Right - bounds.Left;
            int height = bounds.Bottom - bounds.Top;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            IntPtr region;
            if (WindowState == WindowState.Maximized)
            {
                region = CreateRectRgn(0, 0, width + 1, height + 1);
            }
            else
            {
                double dpiScale = 1.0;
                PresentationSource source = PresentationSource.FromVisual(this);
                if (source != null && source.CompositionTarget != null)
                {
                    dpiScale = source.CompositionTarget.TransformToDevice.M11;
                }

                int cornerDiameter = Math.Max(20, (int)Math.Round(NormalCornerRadius * 2 * dpiScale));
                region = CreateRoundRectRgn(0, 0, width + 1, height + 1, cornerDiameter, cornerDiameter);
            }

            if (region == IntPtr.Zero)
            {
                return;
            }

            if (SetWindowRgn(_windowHandle, region, true) == 0)
            {
                DeleteObject(region);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(
            int left,
            int top,
            int right,
            int bottom,
            int widthEllipse,
            int heightEllipse);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr objectHandle);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr windowHandle, IntPtr regionHandle, bool redraw);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr windowHandle, out RECT rectangle);
    }
}
