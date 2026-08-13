using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace X1a0reN.Launcher.Verification
{
    internal static class LauncherDiagnostics
    {
        internal static string EnvironmentSummary()
        {
            return "os_version=" + Environment.OSVersion.VersionString +
                " os_service_pack=" + EmptyAsNone(Environment.OSVersion.ServicePack) +
                " " + WindowsReleaseSummary() +
                " os_64bit=" + Environment.Is64BitOperatingSystem +
                " process_bits=" + (IntPtr.Size * 8) +
                " clr_version=" + Environment.Version +
                " dotnet_release_32=" + DotNetRelease(RegistryView.Registry32) +
                " dotnet_release_64=" + DotNetRelease(RegistryView.Registry64) +
                " " + DotNetTlsSummary(RegistryView.Registry32, "32") +
                " " + DotNetTlsSummary(RegistryView.Registry64, "64") +
                " " + SchannelTls12Summary() +
                " culture=" + CultureInfo.CurrentCulture.Name +
                " ui_culture=" + CultureInfo.CurrentUICulture.Name +
                " timezone=" + TimeZoneInfo.Local.Id +
                " utc_now=" + DateTime.UtcNow.ToString("o") +
                " utc_offset_minutes=" +
                (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes +
                " process_elevated=" + IsProcessElevated() +
                " process_start_utc=" + ProcessStartUtc() +
                " processor_count=" + Environment.ProcessorCount +
                " working_set_bytes=" + Environment.WorkingSet +
                " gc_server=" + GCSettings.IsServerGC +
                " working_directory=" + Environment.CurrentDirectory +
                " network_available=" + NetworkInterface.GetIsNetworkAvailable() +
                " network_interfaces=" + NetworkInterfaceSummary() +
                " socket_ipv4=" + Socket.OSSupportsIPv4 +
                " socket_ipv6=" + Socket.OSSupportsIPv6 +
                " proxy_environment=" + ProxyEnvironmentSummary() +
                " schannel_protocol_default=" + ServicePointManager.SecurityProtocol;
        }

        internal static string EndpointSummary(string origin)
        {
            try
            {
                var uri = new Uri(origin);
                string addresses;
                long dnsElapsedMilliseconds;
                try
                {
                    var stopwatch = Stopwatch.StartNew();
                    addresses = string.Join(",",
                        Dns.GetHostAddresses(uri.DnsSafeHost)
                            .Select(value =>
                                (value.AddressFamily == AddressFamily.InterNetwork
                                    ? "ipv4:"
                                    : value.AddressFamily == AddressFamily.InterNetworkV6
                                        ? "ipv6:"
                                        : "other:") + value)
                            .OrderBy(value => value, StringComparer.Ordinal));
                    dnsElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                    if (addresses.Length == 0)
                    {
                        addresses = "none";
                    }
                }
                catch (Exception error)
                {
                    dnsElapsedMilliseconds = -1;
                    addresses = "error:" + error.GetType().Name +
                        "/0x" + error.HResult.ToString("X8");
                }

                return "origin_scheme=" + uri.Scheme +
                    " origin_host=" + uri.DnsSafeHost +
                    " origin_port=" + uri.Port +
                    " dns_elapsed_ms=" + dnsElapsedMilliseconds +
                    " dns_addresses=" + addresses +
                    " system_proxy=" + SystemProxySummary(uri) +
                    " proxy_environment=" + ProxyEnvironmentSummary();
            }
            catch (Exception error)
            {
                return "endpoint_context_error=" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        internal static string FileSummary(string path)
        {
            try
            {
                var info = new FileInfo(path);
                string digest;
                using (FileStream input = File.OpenRead(path))
                using (SHA256 algorithm = SHA256.Create())
                {
                    digest = BitConverter.ToString(algorithm.ComputeHash(input))
                        .Replace("-", string.Empty);
                }
                return "file_bytes=" + info.Length +
                    " file_sha256=" + digest +
                    " file_write_utc=" + info.LastWriteTimeUtc.ToString("o");
            }
            catch (Exception error)
            {
                return "file_summary_error=" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string SystemProxySummary(Uri destination)
        {
            try
            {
                IWebProxy proxy = WebRequest.GetSystemWebProxy();
                if (proxy == null || proxy.IsBypassed(destination))
                {
                    return "bypassed";
                }
                Uri value = proxy.GetProxy(destination);
                if (value == null || value == destination)
                {
                    return "none";
                }
                return value.Scheme + "://" + value.DnsSafeHost + ":" + value.Port;
            }
            catch (Exception error)
            {
                return "error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string ProxyEnvironmentSummary()
        {
            try
            {
                string[] names =
                {
                    "ALL_PROXY", "all_proxy", "HTTPS_PROXY", "https_proxy",
                    "HTTP_PROXY", "http_proxy"
                };
                string selected = "none";
                var present = new StringBuilder();
                foreach (string name in names)
                {
                    string value = Environment.GetEnvironmentVariable(name);
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        continue;
                    }
                    if (present.Length > 0)
                    {
                        present.Append(',');
                    }
                    present.Append(name);
                    if (selected == "none")
                    {
                        selected = name + ":" + SafeProxyEndpoint(value);
                    }
                }
                bool noProxyPresent =
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NO_PROXY")) ||
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("no_proxy"));
                return "selected=" + selected +
                    " present=" + (present.Length == 0 ? "none" : present.ToString()) +
                    " no_proxy_present=" + noProxyPresent;
            }
            catch (Exception error)
            {
                return "error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string SafeProxyEndpoint(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                string.IsNullOrWhiteSpace(uri.DnsSafeHost))
            {
                return "invalid";
            }
            return uri.Scheme + "://" + uri.DnsSafeHost + ":" + uri.Port +
                "/credentials_present=" + !string.IsNullOrEmpty(uri.UserInfo);
        }

        private static string NetworkInterfaceSummary()
        {
            try
            {
                NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
                string groups = string.Join(",",
                    interfaces
                        .GroupBy(value => value.NetworkInterfaceType + "/" +
                            value.OperationalStatus)
                        .OrderBy(value => value.Key, StringComparer.Ordinal)
                        .Select(value => value.Key + ":" + value.Count()));
                return "total=" + interfaces.Length +
                    "/up=" + interfaces.Count(value =>
                        value.OperationalStatus == OperationalStatus.Up) +
                    "/groups=" + (groups.Length == 0 ? "none" : groups);
            }
            catch (Exception error)
            {
                return "error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string IsProcessElevated()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(identity)
                        .IsInRole(WindowsBuiltInRole.Administrator)
                        .ToString();
                }
            }
            catch (Exception error)
            {
                return "error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string ProcessStartUtc()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    return process.StartTime.ToUniversalTime().ToString("o");
                }
            }
            catch (Exception error)
            {
                return "error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string WindowsReleaseSummary()
        {
            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(
                    RegistryHive.LocalMachine,
                    Environment.Is64BitOperatingSystem
                        ? RegistryView.Registry64
                        : RegistryView.Registry32).OpenSubKey(
                            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    return "windows_product=" + RegistryValue(key, "ProductName") +
                        " windows_display_version=" + RegistryValue(key, "DisplayVersion") +
                        " windows_build=" + RegistryValue(key, "CurrentBuildNumber") +
                        "." + RegistryValue(key, "UBR");
                }
            }
            catch (Exception error)
            {
                return "windows_release_error=" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string RegistryValue(RegistryKey key, string name)
        {
            object value = key == null ? null : key.GetValue(name);
            return value == null ? "missing" : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static string EmptyAsNone(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "none" : value;
        }

        private static string DotNetRelease(RegistryView view)
        {
            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(
                    RegistryHive.LocalMachine,
                    view).OpenSubKey(
                        @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    object value = key == null ? null : key.GetValue("Release");
                    return value == null ? "missing" : Convert.ToString(value);
                }
            }
            catch (Exception error)
            {
                return "error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string DotNetTlsSummary(RegistryView view, string suffix)
        {
            try
            {
                using (RegistryKey key = RegistryKey.OpenBaseKey(
                    RegistryHive.LocalMachine,
                    view).OpenSubKey(@"SOFTWARE\Microsoft\.NETFramework\v4.0.30319"))
                {
                    return "dotnet_tls_" + suffix + "=strong_crypto:" +
                        RegistryValue(key, "SchUseStrongCrypto") +
                        "/system_default:" +
                        RegistryValue(key, "SystemDefaultTlsVersions");
                }
            }
            catch (Exception error)
            {
                return "dotnet_tls_" + suffix + "=error:" +
                    error.GetType().Name + "/0x" + error.HResult.ToString("X8");
            }
        }

        private static string SchannelTls12Summary()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\TLS 1.2\Client"))
                {
                    return "schannel_tls12_client=enabled:" +
                        RegistryValue(key, "Enabled") +
                        "/disabled_by_default:" +
                        RegistryValue(key, "DisabledByDefault");
                }
            }
            catch (Exception error)
            {
                return "schannel_tls12_client=error:" + error.GetType().Name +
                    "/0x" + error.HResult.ToString("X8");
            }
        }
    }
}
