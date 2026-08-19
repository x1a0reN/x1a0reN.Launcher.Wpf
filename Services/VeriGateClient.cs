using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using X1a0reN.Launcher.Injection;

namespace X1a0reN.Launcher.Verification
{
    internal sealed class VerifyDecision
    {
        internal bool Allowed { get; set; }
        internal string ReasonCode { get; set; }
        internal string Capability { get; set; }
        internal DateTime ExpiresAt { get; set; }
        internal CorePayloadDescriptor CorePayload { get; set; }
        internal CorePayloadDescriptor SurvivalPayloadCustom { get; set; }
        internal CorePayloadDescriptor SurvivalPayloadNormal { get; set; }
        internal List<ulong> ProtectedCharacterIds { get; set; }
        internal SoftwareAnnouncementDescriptor[] Announcements { get; set; }
    }

    internal sealed class SoftwareAnnouncementDescriptor
    {
        internal string AnnouncementId { get; set; }
        internal string Title { get; set; }
        internal string Content { get; set; }
        internal string Severity { get; set; }
        internal DateTime PublishedAt { get; set; }
        internal DateTime? EndsAt { get; set; }
    }

    internal sealed class CorePayloadDescriptor
    {
        internal string ArtifactId { get; set; }
        internal string ArtifactVersionId { get; set; }
        internal string ArtifactVersion { get; set; }
        internal ulong MaximumBytes { get; set; }
    }

    internal sealed class PublicTrialCampaignDescriptor
    {
        internal string Name { get; set; }
        internal string State { get; set; }
        internal DateTime ClaimStartsAt { get; set; }
        internal DateTime ClaimEndsAt { get; set; }
        internal DateTime EntitlementExpiresAt { get; set; }
        internal uint RemainingClaims { get; set; }
    }

    internal sealed class PublicTrialClaimDescriptor
    {
        internal string CardSecret { get; set; }
        internal DateTime EntitlementExpiresAt { get; set; }
    }

    internal sealed class AuthorizedClientResult
    {
        internal VeriGateClient Client { get; set; }
        internal VerifyDecision Decision { get; set; }
    }

    internal sealed class VeriGateClient : IDisposable
    {
        private const int TransientAttemptCount = 3;
        private const int InitializationAttemptCount = 2;
        private static readonly Mutex ProcessMutex =
            new Mutex(false, VeriGateOptions.ProcessMutexName);
        private static readonly Mutex PublicTrialProcessMutex =
            new Mutex(false, VeriGateOptions.ProcessMutexName + ".PublicTrial");
        private static readonly string SessionScope =
            "launcher-" + System.Diagnostics.Process.GetCurrentProcess().Id +
            "-" + Guid.NewGuid().ToString("N");
        private static readonly string InstanceId = Guid.NewGuid().ToString("D");
        private static readonly DateTime StartedAtUtc = ProcessStartedAtUtc();
        private static readonly string LauncherVersion =
            Assembly.GetExecutingAssembly().GetName().Version.ToString();
        private readonly object _sync = new object();
        private IntPtr _context;

        private VeriGateClient(IntPtr context)
        {
            _context = context;
        }

        internal static VeriGateClient Open(string directCard)
        {
            if (string.IsNullOrWhiteSpace(directCard) || directCard.Trim().Length != 78)
            {
                throw new VeriGateException(1);
            }

            using (EnterProcessLock())
            {
                var stopwatch = Stopwatch.StartNew();
                InjectionLog.Write("SDK client_new started");
                NativeSdkLoader.EnsureLoaded();
                var serializer = new JavaScriptSerializer();
                string config = serializer.Serialize(new Dictionary<string, object>
                {
                    { "origin", VeriGateOptions.Origin },
                    {
                        "transport_fallback_origin",
                        VeriGateOptions.TransportFallbackOrigin
                    },
                    { "tenant_id", VeriGateOptions.TenantId },
                    { "application_id", VeriGateOptions.ApplicationId },
                    { "environment_id", VeriGateOptions.EnvironmentId },
                    { "storage_root", VeriGateCredentialStore.StorageRoot },
                    { "session_scope", SessionScope },
                    { "client_name", VeriGateOptions.ClientName },
                    { "timeout_seconds", 20 },
                    { "download_timeout_seconds", 120 },
                    { "manifest_kid", VeriGateOptions.ManifestKeyId },
                    { "manifest_public_key", VeriGateOptions.ManifestPublicKey },
                    { "artifact_audience", VeriGateOptions.ArtifactAudience }
                });

                using (var configSlice = new Utf8Slice(config))
                using (var cardSlice = new Utf8Slice(directCard.Trim(), true))
                {
                    IntPtr context;
                    uint result = NativeMethods.vg_sdk_windows_client_new(
                        configSlice.Value,
                        cardSlice.Value,
                        out context);
                    if (result != 0)
                    {
                        LogSdkFailure(
                            "client_new",
                            1,
                            result,
                            false,
                            stopwatch.ElapsedMilliseconds);
                    }
                    ThrowIfFailed(result);
                    if (context == IntPtr.Zero)
                    {
                        throw new VeriGateException(7);
                    }
                    InjectionLog.Write(
                        "SDK client_new succeeded elapsed_ms=" +
                        stopwatch.ElapsedMilliseconds);
                    return new VeriGateClient(context);
                }
            }
        }

        internal static async Task<AuthorizedClientResult> OpenAuthorizedAsync(
            string directCard)
        {
            for (int attempt = 1; attempt <= InitializationAttemptCount; attempt++)
            {
                VeriGateClient client = null;
                try
                {
                    InjectionLog.Write(
                        "SDK authorization bootstrap started attempt=" + attempt +
                        "/" + InitializationAttemptCount);
                    client = Open(directCard);
                    VerifyDecision decision = await client.AuthorizeAsync()
                        .ConfigureAwait(false);
                    InjectionLog.Write(
                        "SDK authorization bootstrap succeeded attempt=" + attempt +
                        "/" + InitializationAttemptCount);
                    return new AuthorizedClientResult
                    {
                        Client = client,
                        Decision = decision
                    };
                }
                catch (Exception error)
                {
                    if (client != null)
                    {
                        client.Dispose();
                    }
                    bool retry =
                        attempt < InitializationAttemptCount &&
                        IsRecoverableInitializationFailure(error);
                    InjectionLog.WriteException(
                        "SDK authorization bootstrap failed attempt=" + attempt +
                        "/" + InitializationAttemptCount +
                        " retrying=" + retry,
                        error);
                    if (!retry)
                    {
                        throw;
                    }
                    await Task.Delay(750).ConfigureAwait(false);
                }
            }
            throw new VeriGateException(7);
        }

        internal static string ListPublicSoftwareAnnouncements(string origin)
        {
            var stopwatch = Stopwatch.StartNew();
            InjectionLog.Write(
                "SDK public_announcements started " +
                LauncherDiagnostics.EndpointSummary(origin));
            NativeSdkLoader.EnsureLoaded();
            var serializer = new JavaScriptSerializer();
            string config = serializer.Serialize(new Dictionary<string, object>
            {
                { "origin", origin },
                { "tenant_id", VeriGateOptions.TenantId },
                { "application_id", VeriGateOptions.ApplicationId },
                { "environment_id", VeriGateOptions.EnvironmentId },
                { "timeout_seconds", 10 }
            });
            using (var configSlice = new Utf8Slice(config))
            {
                NativeBuffer output;
                uint result = NativeMethods.vg_sdk_list_public_software_announcements(
                    configSlice.Value,
                    out output);
                if (result != 0)
                {
                    LogSdkFailure(
                        "public_announcements",
                        1,
                        result,
                        false,
                        stopwatch.ElapsedMilliseconds);
                }
                ThrowIfFailed(result);
                string value = ReadAndFree(output);
                InjectionLog.Write(
                    "SDK public_announcements succeeded elapsed_ms=" +
                    stopwatch.ElapsedMilliseconds +
                    " response_bytes=" + output.Length);
                return value;
            }
        }

        internal static PublicTrialCampaignDescriptor GetPublicTrialCampaign()
        {
            string payload = CallPublicTrial(
                "public_trial_status",
                NativeMethods.vg_sdk_get_public_trial_campaign);
            var serializer = new JavaScriptSerializer
            {
                MaxJsonLength = 128 * 1024,
                RecursionLimit = 16
            };
            PublicTrialCampaignWire wire =
                serializer.Deserialize<PublicTrialCampaignWire>(payload);
            if (wire == null ||
                string.IsNullOrWhiteSpace(wire.name) ||
                string.IsNullOrWhiteSpace(wire.state) ||
                wire.remaining_claims < 0)
            {
                throw new VeriGateException(9);
            }
            return new PublicTrialCampaignDescriptor
            {
                Name = wire.name,
                State = wire.state,
                ClaimStartsAt = ParseServerTimestamp(wire.claim_starts_at),
                ClaimEndsAt = ParseServerTimestamp(wire.claim_ends_at),
                EntitlementExpiresAt =
                    ParseServerTimestamp(wire.entitlement_expires_at),
                RemainingClaims = checked((uint)wire.remaining_claims)
            };
        }

        internal static PublicTrialClaimDescriptor ClaimPublicTrialCampaign()
        {
            string payload = CallPublicTrial(
                "public_trial_claim",
                NativeMethods.vg_sdk_claim_public_trial_campaign);
            var serializer = new JavaScriptSerializer
            {
                MaxJsonLength = 128 * 1024,
                RecursionLimit = 16
            };
            PublicTrialClaimWire wire =
                serializer.Deserialize<PublicTrialClaimWire>(payload);
            if (wire == null ||
                string.IsNullOrWhiteSpace(wire.card_secret) ||
                wire.card_secret.Length != 78 ||
                !wire.card_secret.StartsWith(
                    "vg_lic_c_",
                    StringComparison.Ordinal))
            {
                throw new VeriGateException(9);
            }
            return new PublicTrialClaimDescriptor
            {
                CardSecret = wire.card_secret,
                EntitlementExpiresAt =
                    ParseServerTimestamp(wire.entitlement_expires_at)
            };
        }

        internal static string SdkRuntimeSummary()
        {
            NativeSdkLoader.EnsureLoaded();
            return "sdk_sha256=" + NativeSdkLoader.LoadedDigest +
                " sdk_bytes=" + NativeSdkLoader.LoadedBytes +
                " sdk_path=" + NativeSdkLoader.LoadedPath +
                " sdk_protocol=" + NativeMethods.vg_sdk_protocol_version() +
                " sdk_transport=rustls-webpki";
        }

        internal static string LastSdkDiagnostic()
        {
            return ReadSdkDiagnostic();
        }

        internal Task<VerifyDecision> AuthorizeAsync()
        {
            return Task.Run(delegate
            {
                lock (_sync)
                using (EnterProcessLock())
                {
                    EnsureNotDisposed();
                    InjectionLog.Write("SDK authorize pipeline started");
                    CallJson("activate", NativeMethods.vg_sdk_client_activate);

                    try
                    {
                        VerifyDecision decision = VerifyCore();
                        InjectionLog.Write(
                            "SDK authorize pipeline completed path=activate_verify");
                        return decision;
                    }
                    catch (VeriGateException error)
                    {
                        if (!error.IsAuthenticationFailure)
                        {
                            throw;
                        }
                        InjectionLog.Write(
                            "SDK initial verify authentication rejected; trying refresh");
                    }

                    try
                    {
                        CallJson("refresh", NativeMethods.vg_sdk_client_refresh);
                    }
                    catch (VeriGateException error)
                    {
                        if (!error.IsAuthenticationFailure)
                        {
                            throw;
                        }
                        InjectionLog.Write(
                            "SDK refresh authentication rejected; creating session");
                        CallJson(
                            "create_session",
                            NativeMethods.vg_sdk_client_create_session);
                    }

                    VerifyDecision recovered = VerifyCore();
                    InjectionLog.Write(
                        "SDK authorize pipeline completed path=session_recovery_verify");
                    return recovered;
                }
            });
        }

        internal Task RefreshAsync()
        {
            return Task.Run(delegate
            {
                lock (_sync)
                using (EnterProcessLock())
                {
                    EnsureNotDisposed();
                    CallJson("refresh", NativeMethods.vg_sdk_client_refresh);
                }
            });
        }

        internal Task<VerifyDecision> VerifyAsync()
        {
            return Task.Run(delegate
            {
                lock (_sync)
                using (EnterProcessLock())
                {
                    EnsureNotDisposed();
                    return VerifyCore();
                }
            });
        }

        internal Task LogoutAsync()
        {
            return Task.Run(delegate
            {
                lock (_sync)
                using (EnterProcessLock())
                {
                    EnsureNotDisposed();
                    var stopwatch = Stopwatch.StartNew();
                    uint result = NativeMethods.vg_sdk_client_logout(_context);
                    if (result != 0)
                    {
                        LogSdkFailure(
                            "logout",
                            1,
                            result,
                            false,
                            stopwatch.ElapsedMilliseconds);
                    }
                    else
                    {
                        InjectionLog.Write(
                            "SDK logout succeeded elapsed_ms=" +
                            stopwatch.ElapsedMilliseconds);
                    }
                    ThrowIfFailed(result);
                }
            });
        }

        internal Task<byte[]> DownloadCorePayloadAsync(
            CorePayloadDescriptor descriptor)
        {
            if (descriptor == null)
            {
                throw new InvalidOperationException(
                    "后台尚未发布核心组件，请先在软件管理中上传 ASWDEBUG.dll。");
            }
            return Task.Run(delegate
            {
                lock (_sync)
                using (EnterProcessLock())
                {
                    EnsureNotDisposed();
                    var serializer = new JavaScriptSerializer();
                    string request = serializer.Serialize(new
                    {
                        artifact_id = descriptor.ArtifactId,
                        artifact_version_id = descriptor.ArtifactVersionId,
                        artifact_version = descriptor.ArtifactVersion,
                        client_version = VeriGateOptions.ClientVersion,
                        maximum_bytes = descriptor.MaximumBytes
                    });
                    using (var requestSlice = new Utf8Slice(request))
                    {
                        for (int attempt = 1;
                            attempt <= TransientAttemptCount;
                            attempt++)
                        {
                            var stopwatch = Stopwatch.StartNew();
                            NativeBuffer output;
                            uint result =
                                NativeMethods.vg_sdk_client_download_artifact(
                                    _context,
                                    requestSlice.Value,
                                    out output);
                            if (result == 0)
                            {
                                byte[] value = ReadBytesAndFree(
                                    output,
                                    descriptor.MaximumBytes);
                                InjectionLog.Write(
                                    "SDK download_artifact succeeded attempt=" +
                                    attempt +
                                    " elapsed_ms=" +
                                    stopwatch.ElapsedMilliseconds +
                                    " response_bytes=" + value.Length);
                                return value;
                            }
                            bool retrying =
                                result == 7 &&
                                attempt < TransientAttemptCount;
                            LogSdkFailure(
                                "download_artifact",
                                attempt,
                                result,
                                retrying,
                                stopwatch.ElapsedMilliseconds);
                            if (!retrying)
                            {
                                ThrowIfFailed(result);
                            }
                            Thread.Sleep(400 * attempt);
                        }
                        throw new VeriGateException(7);
                    }
                }
            });
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_context == IntPtr.Zero)
                {
                    return;
                }
                NativeMethods.vg_sdk_client_free(_context);
                _context = IntPtr.Zero;
            }
        }

        private VerifyDecision VerifyCore()
        {
            try
            {
                return VerifyCore(true);
            }
            catch (VeriGateException error)
            {
                if (error.ErrorCode != 1)
                {
                    throw;
                }

                // A malformed diagnostic must never prevent an otherwise valid login.
                InjectionLog.Write(
                    "diagnostic heartbeat rejected; retrying without diagnostics code=" +
                    error.ErrorCode);
                return VerifyCore(false);
            }
        }

        private VerifyDecision VerifyCore(bool includeDiagnostics)
        {
            var serializer = new JavaScriptSerializer();
            string request = serializer.Serialize(new
            {
                client_version = VeriGateOptions.ClientVersion,
                client_instance = BuildClientInstance(includeDiagnostics),
                checks = new[]
                {
#if SURVIVAL_EDITION
                    new { capability = "survival.custom", resource = VeriGateOptions.Resource },
                    new { capability = "survival.normal", resource = VeriGateOptions.Resource }
#else
                    new { capability = VeriGateOptions.Capability, resource = VeriGateOptions.Resource }
#endif
                }
            });

            string response = VerifyWithRetry(request);

            VerifyEnvelope envelope = serializer.Deserialize<VerifyEnvelope>(response);
#if SURVIVAL_EDITION
            if (envelope == null || envelope.decisions == null || envelope.decisions.Length != 2)
#else
            if (envelope == null || envelope.decisions == null || envelope.decisions.Length != 1)
#endif
            {
                throw new VeriGateException(9);
            }

#if SURVIVAL_EDITION
            VerifyDecisionData value = PickSurvivalDecision(envelope.decisions);
#else
            VerifyDecisionData value = envelope.decisions[0];
#endif
            DateTime expiresAt;
            if (!DateTime.TryParse(
                value.expires_at,
                null,
                System.Globalization.DateTimeStyles.AdjustToUniversal,
                out expiresAt))
            {
                throw new VeriGateException(9);
            }

            return new VerifyDecision
            {
                Allowed = value.allowed,
                ReasonCode = value.reason_code ?? "UNKNOWN",
                Capability = value.capability ?? string.Empty,
                ExpiresAt = expiresAt.ToUniversalTime(),
                CorePayload = ParseCorePayload(envelope.software_data),
                SurvivalPayloadCustom =
                    ParseSurvivalPayloadCustom(envelope.software_data),
                SurvivalPayloadNormal =
                    ParseSurvivalPayloadNormal(envelope.software_data),
                ProtectedCharacterIds =
                    ParseProtectedCharacterIds(envelope.software_data),
                Announcements = SoftwareAnnouncementParser.Parse(
                    envelope.announcements)
            };
        }

#if SURVIVAL_EDITION
        private static VerifyDecisionData PickSurvivalDecision(
            VerifyDecisionData[] decisions)
        {
            foreach (VerifyDecisionData decision in decisions)
            {
                if (decision != null && decision.allowed)
                {
                    return decision;
                }
            }
            return decisions[0];
        }
#endif

        private static object BuildClientInstance(bool includeDiagnostics)
        {
            var metadata = new Dictionary<string, object>();
            if (includeDiagnostics)
            {
                metadata["diagnostic_schema_version"] = 2;
                metadata["launcher_log_session"] = InjectionLog.CurrentSessionId;
                metadata["diagnostic_environment"] =
                    LauncherDiagnostics.EnvironmentSummary();
                metadata["diagnostic_endpoint"] =
                    LauncherDiagnostics.EndpointSummary(VeriGateOptions.Origin);
                string diagnosticTail = InjectionLog.ReadDiagnosticTail(28 * 1024);
                if (!string.IsNullOrWhiteSpace(diagnosticTail))
                {
                    metadata["diagnostic_captured_at"] =
                        DateTime.UtcNow.ToString("o");
                    metadata["diagnostic_log_tail"] = diagnosticTail;
                }
            }
            return new
            {
                instance_id = InstanceId,
                client_kind = "launcher",
                process_id = Process.GetCurrentProcess().Id,
                client_version = VeriGateOptions.ClientVersion,
                runtime_version = Environment.Version.ToString(),
                module_version = LauncherVersion,
                os_version = Environment.OSVersion.VersionString,
                machine_name = Environment.MachineName,
                started_at = StartedAtUtc.ToString("o"),
                metadata = metadata
            };
        }

        private static DateTime ProcessStartedAtUtc()
        {
            using (Process process = Process.GetCurrentProcess())
            {
                return process.StartTime.ToUniversalTime();
            }
        }

        private static CorePayloadDescriptor ParseCorePayload(
            IDictionary<string, object> softwareData)
        {
            if (softwareData == null)
            {
                return null;
            }
            object raw;
            if (!softwareData.TryGetValue("launcher.core_payload", out raw))
            {
                return null;
            }
            var value = raw as IDictionary<string, object>;
            if (value == null)
            {
                return null;
            }
            string artifactId = DictionaryString(value, "artifact_id");
            string artifactVersionId =
                DictionaryString(value, "artifact_version_id");
            string artifactVersion =
                DictionaryString(value, "artifact_version");
            ulong maximumBytes;
            if (string.IsNullOrWhiteSpace(artifactId) ||
                string.IsNullOrWhiteSpace(artifactVersionId) ||
                string.IsNullOrWhiteSpace(artifactVersion) ||
                !DictionaryUInt64(value, "maximum_bytes", out maximumBytes) ||
                maximumBytes < 64 * 1024 ||
                maximumBytes > 16 * 1024 * 1024)
            {
                throw new VeriGateException(9);
            }
            return new CorePayloadDescriptor
            {
                ArtifactId = artifactId,
                ArtifactVersionId = artifactVersionId,
                ArtifactVersion = artifactVersion,
                MaximumBytes = maximumBytes
            };
        }

        private static CorePayloadDescriptor ParseSurvivalPayloadCustom(
            IDictionary<string, object> softwareData)
        {
            return ParsePayloadDescriptor(softwareData, "launcher.survival_payload_custom");
        }

        private static CorePayloadDescriptor ParseSurvivalPayloadNormal(
            IDictionary<string, object> softwareData)
        {
            return ParsePayloadDescriptor(softwareData, "launcher.survival_payload_normal");
        }

        private static CorePayloadDescriptor ParsePayloadDescriptor(
            IDictionary<string, object> softwareData,
            string dataKey)
        {
            if (softwareData == null)
            {
                return null;
            }
            object raw;
            if (!softwareData.TryGetValue(dataKey, out raw))
            {
                return null;
            }
            var value = raw as IDictionary<string, object>;
            if (value == null)
            {
                return null;
            }
            string artifactId = DictionaryString(value, "artifact_id");
            string artifactVersionId =
                DictionaryString(value, "artifact_version_id");
            string artifactVersion =
                DictionaryString(value, "artifact_version");
            ulong maximumBytes;
            if (string.IsNullOrWhiteSpace(artifactId) ||
                string.IsNullOrWhiteSpace(artifactVersionId) ||
                string.IsNullOrWhiteSpace(artifactVersion) ||
                !DictionaryUInt64(value, "maximum_bytes", out maximumBytes) ||
                maximumBytes < 64 * 1024 ||
                maximumBytes > 16 * 1024 * 1024)
            {
                throw new VeriGateException(9);
            }
            return new CorePayloadDescriptor
            {
                ArtifactId = artifactId,
                ArtifactVersionId = artifactVersionId,
                ArtifactVersion = artifactVersion,
                MaximumBytes = maximumBytes
            };
        }

        private static List<ulong> ParseProtectedCharacterIds(
            IDictionary<string, object> softwareData)
        {
            var result = new List<ulong>();
            if (softwareData == null)
            {
                return result;
            }
            object raw;
            if (!softwareData.TryGetValue(
                "survival.protected_character_ids",
                out raw))
            {
                return result;
            }
            var value = raw as IDictionary<string, object>;
            if (value == null)
            {
                return result;
            }
            object idsRaw;
            if (!value.TryGetValue("character_ids", out idsRaw) || idsRaw == null)
            {
                return result;
            }
            System.Collections.IEnumerable enumerable =
                idsRaw as System.Collections.IEnumerable;
            if (enumerable == null || enumerable is string)
            {
                return result;
            }
            foreach (object item in enumerable)
            {
                ulong id;
                if (item != null &&
                    ulong.TryParse(Convert.ToString(item), out id) &&
                    id != 0UL)
                {
                    result.Add(id);
                }
            }
            return result;
        }

        private static string DictionaryString(
            IDictionary<string, object> values,
            string key)
        {
            object value;
            return values.TryGetValue(key, out value)
                ? Convert.ToString(value)
                : string.Empty;
        }

        private static bool DictionaryUInt64(
            IDictionary<string, object> values,
            string key,
            out ulong result)
        {
            object value;
            result = 0;
            return values.TryGetValue(key, out value) &&
                ulong.TryParse(Convert.ToString(value), out result);
        }

        private static bool IsRecoverableInitializationFailure(Exception error)
        {
            for (Exception current = error;
                 current != null;
                 current = current.InnerException)
            {
                var verification = current as VeriGateException;
                if (verification != null)
                {
                    return verification.ErrorCode == 7 ||
                        verification.ErrorCode == 8;
                }
                if (current is TimeoutException ||
                    current is IOException ||
                    current is UnauthorizedAccessException ||
                    current is Win32Exception ||
                    current is InvalidOperationException)
                {
                    return true;
                }
            }
            return false;
        }

        private static IDisposable EnterProcessLock()
        {
            return EnterProcessLock(ProcessMutex, "authorization");
        }

        private static IDisposable EnterPublicTrialProcessLock()
        {
            return EnterProcessLock(PublicTrialProcessMutex, "public_trial");
        }

        private static IDisposable EnterProcessLock(
            Mutex processMutex,
            string scope)
        {
            var stopwatch = Stopwatch.StartNew();
            bool acquired = false;
            bool abandoned = false;
            try
            {
                acquired = processMutex.WaitOne(30000, false);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
                abandoned = true;
            }
            if (!acquired)
            {
                InjectionLog.Write(
                    "SDK process mutex acquisition failed elapsed_ms=" +
                    stopwatch.ElapsedMilliseconds +
                    " scope=" + scope);
                throw new TimeoutException("等待同机网络验证会话超时。");
            }
            InjectionLog.Write(
                "SDK process mutex acquired elapsed_ms=" +
                stopwatch.ElapsedMilliseconds +
                " scope=" + scope +
                " abandoned=" + abandoned);
            return new ProcessLock(processMutex);
        }

        private string CallJson(
            string stage,
            NativeJsonOperation operation)
        {
            for (int attempt = 1; attempt <= TransientAttemptCount; attempt++)
            {
                var stopwatch = Stopwatch.StartNew();
                NativeBuffer output;
                uint result = operation(_context, out output);
                if (result == 0)
                {
                    string value = ReadAndFree(output);
                    InjectionLog.Write(
                        "SDK stage succeeded stage=" + stage +
                        " attempt=" + attempt +
                        " elapsed_ms=" + stopwatch.ElapsedMilliseconds +
                        " response_bytes=" + output.Length);
                    return value;
                }
                if (!IsTransientError(result) ||
                    attempt == TransientAttemptCount)
                {
                    LogSdkFailure(
                        stage,
                        attempt,
                        result,
                        false,
                        stopwatch.ElapsedMilliseconds);
                    throw new VeriGateException(result);
                }
                LogSdkFailure(
                    stage,
                    attempt,
                    result,
                    true,
                    stopwatch.ElapsedMilliseconds);
                Thread.Sleep(400 * attempt);
            }
            throw new VeriGateException(7);
        }

        private string VerifyWithRetry(string request)
        {
            for (int attempt = 1; attempt <= TransientAttemptCount; attempt++)
            {
                var stopwatch = Stopwatch.StartNew();
                using (var requestSlice = new Utf8Slice(request))
                {
                    NativeBuffer output;
                    uint result = NativeMethods.vg_sdk_client_verify(
                        _context,
                        requestSlice.Value,
                        out output);
                    if (result == 0)
                    {
                        string value = ReadAndFree(output);
                        InjectionLog.Write(
                            "SDK stage succeeded stage=verify attempt=" + attempt +
                            " elapsed_ms=" + stopwatch.ElapsedMilliseconds +
                            " response_bytes=" + output.Length);
                        return value;
                    }
                    if (!IsTransientError(result) ||
                        attempt == TransientAttemptCount)
                    {
                        LogSdkFailure(
                            "verify",
                            attempt,
                            result,
                            false,
                            stopwatch.ElapsedMilliseconds);
                        throw new VeriGateException(result);
                    }
                    LogSdkFailure(
                        "verify",
                        attempt,
                        result,
                        true,
                        stopwatch.ElapsedMilliseconds);
                }
                Thread.Sleep(400 * attempt);
            }
            throw new VeriGateException(7);
        }

        private static bool IsTransientError(uint errorCode)
        {
            return errorCode == 7 || errorCode == 9;
        }

        private delegate uint PublicTrialOperation(
            NativeSlice configJson,
            out NativeBuffer output);

        private static string CallPublicTrial(
            string stage,
            PublicTrialOperation operation)
        {
            using (EnterPublicTrialProcessLock())
            {
                var stopwatch = Stopwatch.StartNew();
                InjectionLog.Write(
                    "SDK " + stage + " started " +
                    LauncherDiagnostics.EndpointSummary(VeriGateOptions.Origin) +
                    " fallback=" +
                    LauncherDiagnostics.EndpointSummary(
                        VeriGateOptions.TransportFallbackOrigin) +
                    " " + SdkRuntimeSummary() +
                    " timeout_seconds=20");
                NativeSdkLoader.EnsureLoaded();
                var serializer = new JavaScriptSerializer();
                string config = serializer.Serialize(
                    new Dictionary<string, object>
                    {
                        { "origin", VeriGateOptions.Origin },
                        {
                            "transport_fallback_origin",
                            VeriGateOptions.TransportFallbackOrigin
                        },
                        { "tenant_id", VeriGateOptions.TenantId },
                        { "application_id", VeriGateOptions.ApplicationId },
                        { "environment_id", VeriGateOptions.EnvironmentId },
                        {
                            "campaign_slug",
                            VeriGateOptions.PublicTrialCampaignSlug
                        },
                        { "storage_root", VeriGateCredentialStore.StorageRoot },
                        { "timeout_seconds", 20 }
                    });
                using (var configSlice = new Utf8Slice(config))
                {
                    NativeBuffer output;
                    uint result = operation(configSlice.Value, out output);
                    if (result != 0)
                    {
                        LogSdkFailure(
                            stage,
                            1,
                            result,
                            false,
                            stopwatch.ElapsedMilliseconds);
                    }
                    ThrowIfFailed(result);
                    string value = ReadAndFree(output);
                    InjectionLog.Write(
                        "SDK " + stage +
                        " succeeded elapsed_ms=" +
                        stopwatch.ElapsedMilliseconds +
                        " response_bytes=" + output.Length +
                        " sdk_diagnostic=" + LastSdkDiagnostic());
                    return value;
                }
            }
        }

        private static DateTime ParseServerTimestamp(string value)
        {
            DateTime timestamp;
            if (!DateTime.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal |
                DateTimeStyles.AdjustToUniversal,
                out timestamp))
            {
                throw new VeriGateException(9);
            }
            return timestamp;
        }

        private static void LogSdkFailure(
            string stage,
            int attempt,
            uint errorCode,
            bool retrying,
            long elapsedMilliseconds = -1)
        {
            int maximumAttempts = stage == "public_announcements" ||
                stage == "public_trial_status" ||
                stage == "public_trial_claim" ||
                stage == "client_new" || stage == "logout"
                ? 1
                : TransientAttemptCount;
            InjectionLog.Write(
                "SDK " + (retrying ? "transient failure" : "stage failed") +
                " stage=" + stage + " code=" + errorCode +
                " attempt=" + attempt + "/" + maximumAttempts +
                (elapsedMilliseconds >= 0
                    ? " elapsed_ms=" + elapsedMilliseconds
                    : string.Empty) +
                " diagnostic=" + ReadSdkDiagnostic());
        }

        private static string ReadSdkDiagnostic()
        {
            try
            {
                NativeBuffer output;
                uint result = NativeMethods.vg_sdk_last_error_diagnostic(out output);
                return result == 0
                    ? ReadAndFree(output)
                    : "diagnostic_api_code=" + result;
            }
            catch (Exception error)
            {
                return "diagnostic_exception=" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string ReadAndFree(NativeBuffer output)
        {
            try
            {
                ulong length = output.Length.ToUInt64();
                if (output.Data == IntPtr.Zero || length == 0 || length > 1024 * 1024)
                {
                    throw new VeriGateException(9);
                }
                var bytes = new byte[(int)length];
                Marshal.Copy(output.Data, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                NativeMethods.vg_sdk_buffer_free(output);
            }
        }

        private static byte[] ReadBytesAndFree(
            NativeBuffer output,
            ulong maximumBytes)
        {
            try
            {
                ulong length = output.Length.ToUInt64();
                if (output.Data == IntPtr.Zero ||
                    length < 64 * 1024 ||
                    length > maximumBytes ||
                    length > 16 * 1024 * 1024)
                {
                    throw new VeriGateException(9);
                }
                var bytes = new byte[(int)length];
                Marshal.Copy(output.Data, bytes, 0, bytes.Length);
                if (bytes.Length < 2 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    Array.Clear(bytes, 0, bytes.Length);
                    throw new VeriGateException(9);
                }
                return bytes;
            }
            finally
            {
                NativeMethods.vg_sdk_buffer_free(output);
            }
        }

        private static void ThrowIfFailed(uint errorCode)
        {
            if (errorCode != 0)
            {
                throw new VeriGateException(errorCode);
            }
        }

        private void EnsureNotDisposed()
        {
            if (_context == IntPtr.Zero)
            {
                throw new ObjectDisposedException("VeriGateClient");
            }
        }

        private sealed class VerifyEnvelope
        {
            public VerifyDecisionData[] decisions { get; set; }
            public SoftwareAnnouncementData[] announcements { get; set; }
            public Dictionary<string, object> software_data { get; set; }
        }

        private sealed class VerifyDecisionData
        {
            public bool allowed { get; set; }
            public string reason_code { get; set; }
            public string expires_at { get; set; }
            public string capability { get; set; }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint NativeJsonOperation(IntPtr context, out NativeBuffer output);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSlice
        {
            internal IntPtr Data;
            internal UIntPtr Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeBuffer
        {
            internal IntPtr Data;
            internal UIntPtr Length;
            internal UIntPtr Capacity;
        }

        private sealed class Utf8Slice : IDisposable
        {
            private readonly bool _sensitive;
            private IntPtr _data;
            private int _length;

            internal Utf8Slice(string value, bool sensitive = false)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                _length = bytes.Length;
                _sensitive = sensitive;
                _data = Marshal.AllocHGlobal(_length);
                Marshal.Copy(bytes, 0, _data, _length);
                if (sensitive)
                {
                    Array.Clear(bytes, 0, bytes.Length);
                }
            }

            internal NativeSlice Value
            {
                get
                {
                    return new NativeSlice
                    {
                        Data = _data,
                        Length = new UIntPtr((uint)_length)
                    };
                }
            }

            public void Dispose()
            {
                if (_data == IntPtr.Zero)
                {
                    return;
                }
                if (_sensitive)
                {
                    var zeros = new byte[_length];
                    Marshal.Copy(zeros, 0, _data, zeros.Length);
                }
                Marshal.FreeHGlobal(_data);
                _data = IntPtr.Zero;
                _length = 0;
            }
        }

        private sealed class ProcessLock : IDisposable
        {
            private readonly Mutex _mutex;
            private bool _released;

            internal ProcessLock(Mutex mutex)
            {
                _mutex = mutex;
            }

            public void Dispose()
            {
                if (_released)
                {
                    return;
                }
                _mutex.ReleaseMutex();
                _released = true;
            }
        }

        private static class NativeMethods
        {
            private const string Library = "verigate_sdk.dll";

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern ushort vg_sdk_protocol_version();

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_list_public_software_announcements(
                NativeSlice configJson,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_get_public_trial_campaign(
                NativeSlice configJson,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_claim_public_trial_campaign(
                NativeSlice configJson,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_last_error_diagnostic(
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_windows_client_new(
                NativeSlice configJson,
                NativeSlice directCard,
                out IntPtr output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern void vg_sdk_client_free(IntPtr context);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_client_activate(
                IntPtr context,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_client_create_session(
                IntPtr context,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_client_refresh(
                IntPtr context,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_client_verify(
                IntPtr context,
                NativeSlice requestJson,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_client_download_artifact(
                IntPtr context,
                NativeSlice requestJson,
                out NativeBuffer output);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern uint vg_sdk_client_logout(IntPtr context);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern void vg_sdk_buffer_free(NativeBuffer buffer);
        }

        private sealed class PublicTrialCampaignWire
        {
            public string name { get; set; }
            public string state { get; set; }
            public string claim_starts_at { get; set; }
            public string claim_ends_at { get; set; }
            public string entitlement_expires_at { get; set; }
            public int remaining_claims { get; set; }
        }

        private sealed class PublicTrialClaimWire
        {
            public string card_secret { get; set; }
            public string entitlement_expires_at { get; set; }
        }
    }
}
