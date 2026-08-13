using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using X1a0reN.Launcher.Verification;

namespace X1a0reN.Launcher.Injection
{
    internal sealed class GameNotRunningException : InvalidOperationException
    {
        internal GameNotRunningException()
            : base("请先启动游戏，确认游戏主窗口出现后再启动登录器。")
        {
        }
    }

    internal sealed class GameInjectionService : IDisposable
    {
        private const string GameProcessName = "ASWII";
        private const string AuthorizationHandoffPrefix =
            "Local\\x1a0reN.Launcher.VeriGate.Handoff.";
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private static readonly string ExpectedGamePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ASWII",
            "Data",
            "ASWII.exe");

        private readonly object _sync = new object();
        private CancellationTokenSource _cancellation;
        private Task _injectionTask;
        private bool _disposed;

        internal void Start(
            Func<byte[]> acquirePayload,
            Func<int, bool> completeAuthorizationHandoff,
            Action<int, string, string> progress,
            Action<int> injected,
            Action<string> failed)
        {
            if (acquirePayload == null)
            {
                throw new ArgumentNullException("acquirePayload");
            }
            if (completeAuthorizationHandoff == null)
            {
                throw new ArgumentNullException("completeAuthorizationHandoff");
            }

            lock (_sync)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException("GameInjectionService");
                }
                if (_injectionTask != null)
                {
                    return;
                }

                int targetProcessId;
                using (Process game = FindGameProcess())
                {
                    if (game == null)
                    {
                        throw new GameNotRunningException();
                    }
                    targetProcessId = game.Id;
                }

                _cancellation = new CancellationTokenSource();
                CancellationTokenSource cancellation = _cancellation;
                CancellationToken token = _cancellation.Token;
                InjectionLog.Write(
                    "existing game selected targetPid=" + targetProcessId);
                NotifyProgress(
                    progress,
                    24,
                    "已确认游戏进程",
                    "目标进程 PID " + targetProcessId + "，正在复核访问许可。");
                _injectionTask = Task.Run(
                    delegate
                    {
                        InjectExistingGame(
                            token,
                            targetProcessId,
                            acquirePayload,
                            completeAuthorizationHandoff,
                            progress,
                            injected,
                            failed);
                    },
                    token);
                _injectionTask.ContinueWith(
                    delegate
                    {
                        lock (_sync)
                        {
                            if (ReferenceEquals(_cancellation, cancellation))
                            {
                                _cancellation = null;
                            }
                        }
                        cancellation.Dispose();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        internal static bool IsGameRunning()
        {
            using (Process game = FindGameProcess())
            {
                return game != null;
            }
        }

        private static void InjectExistingGame(
            CancellationToken token,
            int targetProcessId,
            Func<byte[]> acquirePayload,
            Func<int, bool> completeAuthorizationHandoff,
            Action<int, string, string> progress,
            Action<int> injected,
            Action<string> failed)
        {
            InjectionLog.Write(
                "existing game injection started targetPid=" + targetProcessId);

            byte[] mainPayload = null;
            try
            {
                try
                {
                    NotifyProgress(
                        progress,
                        28,
                        "正在复核访问许可",
                        "正在刷新短期授权并获取最新核心版本。");
                    mainPayload = acquirePayload();
                    if (mainPayload == null || mainPayload.Length == 0)
                    {
                        InjectionLog.Write(
                            "authorization or payload acquisition rejected before injection");
                        NotifyFailure(
                            failed,
                            "登录授权已经失效，或核心组件尚未发布，请重新登录后再试。");
                        return;
                    }
                    InjectionLog.Write(
                        "authorization confirmed and core payload acquired targetPid=" +
                        targetProcessId + " bytes=" + mainPayload.Length);
                    NotifyProgress(
                        progress,
                        76,
                        "核心组件验证完成",
                        "已获得 " + FormatBytes(mainPayload.Length) +
                        " 受保护组件，正在核对游戏进程。");
                }
                catch (Exception error)
                {
                    var verificationError = error as VeriGateException;
                    InjectionLog.WriteException(
                        "core payload acquisition failed" +
                        (verificationError == null
                            ? string.Empty
                            : " code=" + verificationError.ErrorCode),
                        error);
                    NotifyFailure(
                        failed,
                        DescribePayloadAcquisitionFailure(error));
                    return;
                }

                try
                {
                    string referenceRoot =
                        CompilerReferencePack.EnsureReleased();
                    InjectionLog.Write(
                        "compiler reference pack confirmed before injection root=" +
                        referenceRoot);
                }
                catch (Exception error)
                {
                    InjectionLog.WriteException(
                        "compiler reference pack preparation failed",
                        error);
                    NotifyFailure(
                        failed,
                        "\u542f\u52a8\u5668\u7f16\u8bd1\u5f15\u7528\u7ec4\u4ef6\u51c6\u5907\u5931\u8d25\uff0c" +
                        "\u8bf7\u4f7f\u7528\u6700\u65b0\u7248 Launcher \u540e\u91cd\u8bd5\u3002");
                    return;
                }

                while (!token.IsCancellationRequested)
                {
                    Process game;
                    try
                    {
                        game = Process.GetProcessById(targetProcessId);
                    }
                    catch (ArgumentException)
                    {
                        InjectionLog.Write(
                            "target game exited before injection pid=" +
                            targetProcessId);
                        NotifyFailure(
                            failed,
                            "游戏进程已经退出，请先重新启动游戏，再重新登录。");
                        return;
                    }

                    using (game)
                    {
                        try
                        {
                            if (game.HasExited)
                            {
                                InjectionLog.Write(
                                    "target game exited before injection pid=" +
                                    targetProcessId);
                                NotifyFailure(
                                    failed,
                                    "游戏进程已经退出，请先重新启动游戏，再重新登录。");
                                return;
                            }

                            string path;
                            if (!TryGetProcessPath(game, out path) ||
                                !string.Equals(
                                    Path.GetFullPath(path),
                                    Path.GetFullPath(ExpectedGamePath),
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                InjectionLog.Write(
                                    "target identity changed pid=" +
                                    targetProcessId + " path=" + (path ?? "-"));
                                NotifyFailure(
                                    failed,
                                    "目标游戏进程已经变化，请重新启动游戏和登录器。");
                                return;
                            }

                            NotifyProgress(
                                progress,
                                80,
                                "游戏环境已确认",
                                "目标路径与进程身份一致，正在准备安全交接。");

                            bool createdNew;
                            using (var handoff = new EventWaitHandle(
                                false,
                                EventResetMode.ManualReset,
                                AuthorizationHandoffPrefix + targetProcessId,
                                out createdNew))
                            {
                                handoff.Reset();
                                InjectionLog.Write(
                                    "authorization handoff event ready pid=" +
                                    targetProcessId + " created=" + createdNew);
                                NotifyProgress(
                                    progress,
                                    84,
                                    "正在准备授权交接",
                                    "一次性进程凭据通道已建立。");
                                Inject(game, mainPayload, progress);
                                InjectionLog.Write(
                                    "injection succeeded; completing authorization handoff pid=" +
                                    targetProcessId);
                                NotifyProgress(
                                    progress,
                                    97,
                                    "核心组件已载入",
                                    "正在把一次性授权交给游戏内组件。");
                                if (!completeAuthorizationHandoff(targetProcessId))
                                {
                                    InjectionLog.Write(
                                        "authorization handoff rejected pid=" +
                                        targetProcessId);
                                    NotifyFailure(
                                        failed,
                                        "登录会话交接失败，DLL 已停止启动。请重启游戏后重新登录。");
                                    return;
                                }
                                handoff.Set();
                                InjectionLog.Write(
                                    "authorization handoff completed pid=" +
                                    targetProcessId);
                                NotifyProgress(
                                    progress,
                                    99,
                                    "授权交接已完成",
                                    "正在确认最终注入结果。");
                                NotifySuccess(injected, targetProcessId);
                                return;
                            }
                        }
                        catch (MonoRuntimeNotReadyException)
                        {
                            NotifyProgress(
                                progress,
                                86,
                                "正在等待游戏运行环境",
                                "Mono 运行环境尚未就绪，启动器会自动继续检测。");
                            Wait(token, 350);
                        }
                        catch (Exception error)
                        {
                            InjectionLog.WriteException(
                                "injection failed permanently pid=" +
                                targetProcessId,
                                error);
                            NotifyFailure(
                                failed,
                                "游戏注入失败，诊断日志将在下次登录时自动上报，请重启游戏后重试。");
                            return;
                        }
                    }
                }
            }
            finally
            {
                Clear(mainPayload);
                InjectionLog.Write(
                    "existing game injection stopped targetPid=" +
                    targetProcessId);
            }
        }

        private static string DescribePayloadAcquisitionFailure(Exception error)
        {
            var verificationError = error as VeriGateException;
            if (verificationError != null)
            {
                return verificationError.Message +
                    "\uff08\u9519\u8bef\u4ee3\u7801 " +
                    verificationError.ErrorCode + "\uff09";
            }

            return "核心组件获取失败，诊断日志将在下次登录时自动上报。";
        }

#if false
        private static void Monitor(
            CancellationToken token,
            Func<bool> authorizeInjection,
            Action<int> injected,
            Action<string> failed)
        {
            int observedPid = 0;
            InjectionLog.Write("background game monitor started");

            try
            {
                while (!token.IsCancellationRequested)
                {
                    Process game = FindGameProcess();
                    if (game == null)
                    {
                        observedPid = 0;
                        Wait(token, 500);
                        continue;
                    }

                    using (game)
                    {
                        if (observedPid != game.Id)
                        {
                            observedPid = game.Id;
                            InjectionLog.Write("game process detected pid=" + game.Id);
                            try
                            {
                                if (!authorizeInjection())
                                {
                                    const string message =
                                        "登录授权已经失效，请重新登录后再启动游戏。";
                                    InjectionLog.Write(
                                        "authorization rejected before injection");
                                    NotifyFailure(failed, message);
                                    return;
                                }
                                InjectionLog.Write(
                                    "authorization confirmed for targetPid=" + game.Id);
                            }
                            catch (Exception error)
                            {
                                InjectionLog.WriteException(
                                    "authorization refresh failed",
                                    error);
                                NotifyFailure(
                                    failed,
                                    "登录授权复核失败，请检查网络后重新登录。");
                                return;
                            }
                        }

                        try
                        {
                            Inject(game);
                            InjectionLog.Write("injection succeeded pid=" + game.Id);
                            NotifySuccess(injected, game.Id);
                            return;
                        }
                        catch (MonoRuntimeNotReadyException)
                        {
                            Wait(token, 350);
                        }
                        catch (Exception error)
                        {
                            InjectionLog.WriteException(
                                "injection failed permanently pid=" + game.Id,
                                error);
                            NotifyFailure(
                                failed,
                                "游戏注入失败，请查看 injection.log 后重新登录。");
                            return;
                        }
                    }
                }
            }
            finally
            {
                InjectionLog.Write("background game monitor stopped");
            }
        }

#endif

        private static void Inject(
            Process game,
            byte[] main,
            Action<int, string, string> progress)
        {
            NotifyProgress(
                progress,
                86,
                "正在连接游戏运行环境",
                "正在定位目标进程中的 Mono 运行时。");
            using (MonoRemoteInjector injector = MonoRemoteInjector.Open(game))
            {
                NotifyProgress(
                    progress,
                    90,
                    "游戏运行环境已就绪",
                    "正在准备注入依赖与核心组件。");
                using (StagedPayload payload = EmbeddedPayload.Extract())
                {
                    byte[] harmony = null;
                    byte[] cecil = null;
                    byte[] bouncyCastle = null;
                    try
                    {
                        harmony = payload.Read(EmbeddedPayload.HarmonyFileName);
                        cecil = payload.Read(EmbeddedPayload.CecilFileName);
                        bouncyCastle = payload.Read(
                            EmbeddedPayload.BouncyCastleFileName);
                        NotifyProgress(
                            progress,
                            94,
                            "正在载入核心组件",
                            "依赖准备完成，正在写入游戏进程。");
                        injector.Inject(harmony, cecil, bouncyCastle, main);
                    }
                    finally
                    {
                        Clear(harmony);
                        Clear(cecil);
                        Clear(bouncyCastle);
                    }
                }
            }
        }

        private static string FormatBytes(int bytes)
        {
            if (bytes >= 1024 * 1024)
            {
                return (bytes / 1024d / 1024d).ToString("0.00") + " MB";
            }
            return Math.Max(1, bytes / 1024).ToString() + " KB";
        }

        private static void Clear(byte[] value)
        {
            if (value != null)
            {
                Array.Clear(value, 0, value.Length);
            }
        }

        private static void NotifySuccess(Action<int> callback, int processId)
        {
            if (callback == null)
            {
                return;
            }
            try
            {
                callback(processId);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException("success callback failed", error);
            }
        }

        private static void NotifyProgress(
            Action<int, string, string> callback,
            int percent,
            string title,
            string detail)
        {
            if (callback == null)
            {
                return;
            }
            try
            {
                callback(percent, title, detail);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException("progress callback failed", error);
            }
        }

        private static void NotifyFailure(Action<string> callback, string message)
        {
            if (callback == null)
            {
                return;
            }
            try
            {
                callback(message);
            }
            catch (Exception error)
            {
                InjectionLog.WriteException("failure callback failed", error);
            }
        }

        private static Process FindGameProcess()
        {
            Process[] candidates = Process.GetProcessesByName(GameProcessName);
            try
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    Process process = candidates[i];
                    try
                    {
                        if (process.HasExited)
                        {
                            continue;
                        }
                        string path;
                        if (!TryGetProcessPath(process, out path))
                        {
                            continue;
                        }
                        if (string.Equals(
                            Path.GetFullPath(path),
                            Path.GetFullPath(ExpectedGamePath),
                            StringComparison.OrdinalIgnoreCase))
                        {
                            candidates[i] = null;
                            return process;
                        }
                    }
                    catch
                    {
                    }
                }
                return null;
            }
            finally
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (candidates[i] != null)
                    {
                        candidates[i].Dispose();
                    }
                }
            }
        }

        private static bool TryGetProcessPath(Process process, out string path)
        {
            path = null;
            if (process == null) return false;

            IntPtr handle = OpenProcess(
                ProcessQueryLimitedInformation,
                false,
                process.Id);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    int capacity = 1024;
                    var buffer = new StringBuilder(capacity);
                    if (QueryFullProcessImageName(
                        handle,
                        0,
                        buffer,
                        ref capacity))
                    {
                        path = buffer.ToString();
                        if (!string.IsNullOrEmpty(path)) return true;
                    }
                }
                finally
                {
                    CloseHandle(handle);
                }
            }

            try
            {
                ProcessModule module = process.MainModule;
                path = module != null ? module.FileName : null;
                return !string.IsNullOrEmpty(path);
            }
            catch
            {
                return false;
            }
        }

        private static void Wait(CancellationToken token, int milliseconds)
        {
            token.WaitHandle.WaitOne(milliseconds);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                if (_cancellation != null)
                {
                    _cancellation.Cancel();
                    _cancellation = null;
                }
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(
            uint desiredAccess,
            bool inheritHandle,
            int processId);

        [DllImport(
            "kernel32.dll",
            CharSet = CharSet.Unicode,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(
            IntPtr process,
            int flags,
            StringBuilder path,
            ref int size);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
