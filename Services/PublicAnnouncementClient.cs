using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using X1a0reN.Launcher.Injection;

namespace X1a0reN.Launcher.Verification
{
    internal static class PublicAnnouncementClient
    {
        internal static Task<SoftwareAnnouncementDescriptor[]> GetAsync()
        {
            return GetAsync(
                VeriGateOptions.Origin,
                VeriGateOptions.AnnouncementFallbackOrigin);
        }

        internal static Task<SoftwareAnnouncementDescriptor[]> GetAsync(
            string primaryOrigin,
            string fallbackOrigin)
        {
            return Task.Run(delegate
            {
                var stopwatch = Stopwatch.StartNew();
                string route = "primary";
                string primaryDiagnostic = null;
                try
                {
                    InjectionLog.Write(
                        "public announcement request started " +
                        LauncherDiagnostics.EndpointSummary(primaryOrigin) +
                        " " + VeriGateClient.SdkRuntimeSummary() +
                        " transport_policy=direct_first/environment_proxy_on_transport_failure" +
                        " timeout_seconds=10");
                    string payload;
                    try
                    {
                        payload =
                            VeriGateClient.ListPublicSoftwareAnnouncements(primaryOrigin);
                    }
                    catch (VeriGateException error)
                    {
                        primaryDiagnostic = VeriGateClient.LastSdkDiagnostic();
                        if (!IsTransportFailure(primaryDiagnostic))
                        {
                            InjectionLog.Write(
                                "public announcement primary request failed without fallback" +
                                " code=" + error.ErrorCode +
                                " sdk_diagnostic=" + primaryDiagnostic +
                                " elapsed_ms=" + stopwatch.ElapsedMilliseconds);
                            throw;
                        }

                        route = "trusted_ip_fallback";
                        InjectionLog.Write(
                            "public announcement primary transport failed; trying trusted IP" +
                            " code=" + error.ErrorCode +
                            " primary_diagnostic=" + primaryDiagnostic +
                            " fallback=" +
                            LauncherDiagnostics.EndpointSummary(fallbackOrigin) +
                            " elapsed_ms=" + stopwatch.ElapsedMilliseconds);
                        payload =
                            VeriGateClient.ListPublicSoftwareAnnouncements(fallbackOrigin);
                    }
                    var serializer = new JavaScriptSerializer
                    {
                        MaxJsonLength = 128 * 1024,
                        RecursionLimit = 16
                    };
                    PublicAnnouncementsEnvelope envelope =
                        serializer.Deserialize<PublicAnnouncementsEnvelope>(payload);
                    if (envelope == null || envelope.announcements == null)
                    {
                        throw new InvalidOperationException(
                            "Public announcement response is invalid.");
                    }
                    SoftwareAnnouncementDescriptor[] result =
                        SoftwareAnnouncementParser.Parse(envelope.announcements);
                    InjectionLog.Write(
                        "public announcement request succeeded transport=rustls" +
                        " route=" + route +
                        " count=" + result.Length +
                        (primaryDiagnostic == null
                            ? string.Empty
                            : " primary_diagnostic=" + primaryDiagnostic) +
                        " sdk_diagnostic=" + VeriGateClient.LastSdkDiagnostic() +
                        " elapsed_ms=" + stopwatch.ElapsedMilliseconds);
                    return result;
                }
                catch (VeriGateException error)
                {
                    InjectionLog.Write(
                        "public announcement SDK request failed code=" +
                        error.ErrorCode +
                        " sdk_diagnostic=" + VeriGateClient.LastSdkDiagnostic() +
                        " elapsed_ms=" + stopwatch.ElapsedMilliseconds);
                    throw;
                }
            });
        }

        private static bool IsTransportFailure(string diagnostic)
        {
            if (string.IsNullOrEmpty(diagnostic))
            {
                return false;
            }

            int finalAttempt = diagnostic.LastIndexOf(
                "route=proxy",
                StringComparison.Ordinal);
            if (finalAttempt < 0)
            {
                finalAttempt = diagnostic.LastIndexOf(
                    "route=direct",
                    StringComparison.Ordinal);
            }
            return finalAttempt >= 0 &&
                diagnostic.IndexOf(
                    "transport_stage=",
                    finalAttempt,
                    StringComparison.Ordinal) >= 0;
        }

        private sealed class PublicAnnouncementsEnvelope
        {
            public SoftwareAnnouncementData[] announcements { get; set; }
        }
    }
}
