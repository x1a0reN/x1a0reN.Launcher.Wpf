using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace X1a0reN.Launcher.Injection
{
    internal static class InjectionLog
    {
        private const int MaximumReadBytes = 256 * 1024;
        private static readonly object Sync = new object();
        private static readonly string SessionId = Guid.NewGuid().ToString("N");
        private static long _sequence;
        private static readonly Regex SecretPattern = new Regex(
            @"vg_(?:lic_[A-Za-z0-9_-]+|(?:at|rt|su)_[A-Za-z0-9_-]{16,})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex SensitiveHeaderPattern = new Regex(
            @"(?<key>\b(?:authorization|proxy-authorization|dpop|cookie|set-cookie))" +
            @"[""']?\s*[:=]\s*[^\r\n]+",
            RegexOptions.Compiled |
            RegexOptions.CultureInvariant |
            RegexOptions.IgnoreCase);
        private static readonly Regex SensitiveAssignmentPattern = new Regex(
            @"(?<key>\b(?:card(?:_secret)?|license(?:_key)?|login_pass|password|client_secret|" +
            @"access_token|refresh_token|private_key)" +
            @")[""']?\s*[:=]\s*[^\s,;]+",
            RegexOptions.Compiled |
            RegexOptions.CultureInvariant |
            RegexOptions.IgnoreCase);
        private static readonly Regex UriCredentialPattern = new Regex(
            @"(?<scheme>\b(?:https?|socks4a?|socks5h?))://[^\s/@]+@",
            RegexOptions.Compiled |
            RegexOptions.CultureInvariant |
            RegexOptions.IgnoreCase);
        private static readonly Regex PrivateKeyPattern = new Regex(
            @"-----BEGIN (?:RSA |EC |ENCRYPTED )?PRIVATE KEY-----[\s\S]*?" +
            @"-----END (?:RSA |EC |ENCRYPTED )?PRIVATE KEY-----",
            RegexOptions.Compiled |
            RegexOptions.CultureInvariant |
            RegexOptions.IgnoreCase);

        internal static string CurrentSessionId
        {
            get { return SessionId; }
        }

        internal static void Write(string message)
        {
            try
            {
                message = Redact(RemoveUnsafeControls(message ?? string.Empty));
                if (message.Length > 16 * 1024)
                {
                    message = message.Substring(0, 16 * 1024) + " [TRUNCATED]";
                }
                string directory = LogDirectory();
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "injection.log");
                long sequence = Interlocked.Increment(ref _sequence);
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") +
                    " [utc=" + DateTime.UtcNow.ToString("o") + "]" +
                    " [pid=" + Process.GetCurrentProcess().Id +
                    " tid=" + Thread.CurrentThread.ManagedThreadId +
                    " seq=" + sequence +
                    " session=" + SessionId + "] " + message +
                    Environment.NewLine;
                lock (Sync)
                {
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                }
            }
            catch
            {
            }
        }

        internal static void WriteException(string context, Exception error)
        {
            var result = new StringBuilder(context ?? "exception");
            Exception current = error;
            for (int depth = 0; current != null && depth < 6; depth++)
            {
                result.Append(Environment.NewLine);
                result.Append("exception_depth=");
                result.Append(depth);
                result.Append(" type=");
                result.Append(current.GetType().FullName);
                result.Append(" hresult=0x");
                result.Append(current.HResult.ToString("X8"));
                if (!string.IsNullOrWhiteSpace(current.Source))
                {
                    result.Append(" source=");
                    result.Append(current.Source);
                }
                if (current.TargetSite != null)
                {
                    result.Append(" target=");
                    result.Append(current.TargetSite.DeclaringType == null
                        ? current.TargetSite.Name
                        : current.TargetSite.DeclaringType.FullName + "." +
                            current.TargetSite.Name);
                }
                AppendTypedExceptionDetails(result, current);
                result.Append(" message=");
                result.Append(current.Message);
                if (!string.IsNullOrWhiteSpace(current.StackTrace))
                {
                    result.Append(Environment.NewLine);
                    result.Append("stack_depth=");
                    result.Append(depth);
                    result.Append(Environment.NewLine);
                    result.Append(current.StackTrace);
                }
                current = current.InnerException;
            }
            if (current != null)
            {
                result.Append(Environment.NewLine);
                result.Append("exception_chain_truncated=true");
            }
            Write(result.ToString());
        }

        private static void AppendTypedExceptionDetails(
            StringBuilder destination,
            Exception error)
        {
            var socket = error as SocketException;
            if (socket != null)
            {
                destination.Append(" socket_error=");
                destination.Append(socket.SocketErrorCode);
                destination.Append(" native_error=");
                destination.Append(socket.NativeErrorCode);
            }

            var web = error as WebException;
            if (web != null)
            {
                destination.Append(" web_status=");
                destination.Append(web.Status);
                var response = web.Response as HttpWebResponse;
                if (response != null)
                {
                    destination.Append(" http_status=");
                    destination.Append((int)response.StatusCode);
                    destination.Append(" response_bytes=");
                    destination.Append(response.ContentLength);
                }
            }

            var win32 = error as Win32Exception;
            if (win32 != null && socket == null)
            {
                destination.Append(" native_error=");
                destination.Append(win32.NativeErrorCode);
            }
        }

        internal static string ReadDiagnosticTail(int maximumUtf8Bytes)
        {
            if (maximumUtf8Bytes < 1024 || maximumUtf8Bytes > 48 * 1024)
            {
                throw new ArgumentOutOfRangeException("maximumUtf8Bytes");
            }

            try
            {
                var result = new StringBuilder();
                result.Append("===== Diagnostic context =====");
                result.Append(Environment.NewLine);
                result.Append("schema=2 launcher_log_session=");
                result.Append(SessionId);
                result.Append(" captured_at_utc=");
                result.Append(DateTime.UtcNow.ToString("o"));
                result.Append(Environment.NewLine);
                string localAppData = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                string aswDirectory = Path.Combine(localAppData, "ASWII");
                string aswLogDirectory = Path.Combine(aswDirectory, "Logs");

                AppendDiagnosticSource(
                    result,
                    "ASW runtime",
                    FindNewestRuntimeLog(aswLogDirectory),
                    10 * 1024);
                AppendDiagnosticSource(
                    result,
                    "Doorstop",
                    Path.Combine(aswDirectory, "doorstop_boot.log"),
                    6 * 1024);
                AppendDiagnosticSource(
                    result,
                    "Native loader",
                    Path.Combine(localAppData, "x1a0reN", "x1a0reN-loader.log"),
                    4 * 1024);
                lock (Sync)
                {
                AppendDiagnosticSource(
                    result,
                    "Launcher injection",
                    Path.Combine(LogDirectory(), "injection.log"),
                    12 * 1024);
                }

                string text = result.ToString();
                text = Redact(text);
                text = RemoveUnsafeControls(text);
                return Utf8Tail(text, maximumUtf8Bytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void AppendDiagnosticSource(
            StringBuilder destination,
            string label,
            string path,
            int maximumBytes)
        {
            string content = ReadFileTail(path, maximumBytes);
            if (string.IsNullOrWhiteSpace(content))
            {
                destination.Append("===== ");
                destination.Append(label);
                destination.Append(" ===== status=missing_empty_or_unreadable path=");
                destination.Append(path ?? string.Empty);
                destination.Append(Environment.NewLine);
                return;
            }
            destination.Append("===== ");
            destination.Append(label);
            destination.Append(" ===== status=available path=");
            destination.Append(path);
            try
            {
                var info = new FileInfo(path);
                destination.Append(" file_bytes=");
                destination.Append(info.Length);
                destination.Append(" last_write_utc=");
                destination.Append(info.LastWriteTimeUtc.ToString("o"));
            }
            catch
            {
                destination.Append(" file_metadata=unavailable");
            }
            destination.Append(Environment.NewLine);
            destination.Append(content);
            if (!content.EndsWith(Environment.NewLine, StringComparison.Ordinal))
            {
                destination.Append(Environment.NewLine);
            }
        }

        private static string FindNewestLog(string directory, string pattern)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    return string.Empty;
                }
                string newest = string.Empty;
                DateTime newestWrite = DateTime.MinValue;
                foreach (string path in Directory.GetFiles(directory, pattern))
                {
                    DateTime write = File.GetLastWriteTimeUtc(path);
                    if (write > newestWrite)
                    {
                        newest = path;
                        newestWrite = write;
                    }
                }
                return newest;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string FindNewestRuntimeLog(string legacyDirectory)
        {
            string legacy = FindNewestLog(
                legacyDirectory,
                "ASW_App.pid*.log");
            try
            {
                string roaming = Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData);
                string appData = Path.GetDirectoryName(roaming);
                string localLow = string.IsNullOrWhiteSpace(appData)
                    ? string.Empty
                    : Path.Combine(appData, "LocalLow");
                string localLowLog = FindNewestLogRecursive(
                    localLow,
                    "ASW_App.pid*.log");
                if (string.IsNullOrWhiteSpace(legacy))
                {
                    return localLowLog;
                }
                if (string.IsNullOrWhiteSpace(localLowLog))
                {
                    return legacy;
                }
                return File.GetLastWriteTimeUtc(localLowLog) >
                    File.GetLastWriteTimeUtc(legacy)
                        ? localLowLog
                        : legacy;
            }
            catch
            {
                return legacy;
            }
        }

        private static string FindNewestLogRecursive(
            string directory,
            string pattern)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(directory) ||
                    !Directory.Exists(directory))
                {
                    return string.Empty;
                }
                string newest = string.Empty;
                DateTime newestWrite = DateTime.MinValue;
                foreach (string path in Directory.GetFiles(
                    directory,
                    pattern,
                    SearchOption.AllDirectories))
                {
                    DateTime write = File.GetLastWriteTimeUtc(path);
                    if (write > newestWrite)
                    {
                        newest = path;
                        newestWrite = write;
                    }
                }
                return newest;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadFileTail(string path, int maximumBytes)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return string.Empty;
                }

                byte[] bytes;
                long start;
                using (var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    int readLimit = Math.Min(maximumBytes, MaximumReadBytes);
                    start = Math.Max(0, stream.Length - readLimit);
                    stream.Position = start;
                    bytes = new byte[(int)(stream.Length - start)];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = stream.Read(bytes, offset, bytes.Length - offset);
                        if (read == 0)
                        {
                            break;
                        }
                        offset += read;
                    }
                    if (offset != bytes.Length)
                    {
                        Array.Resize(ref bytes, offset);
                    }
                }

                string text = Encoding.UTF8.GetString(bytes);
                Array.Clear(bytes, 0, bytes.Length);
                if (start > 0)
                {
                    int firstLine = text.IndexOf('\n');
                    text = firstLine < 0 ? string.Empty : text.Substring(firstLine + 1);
                }
                return text;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string LogDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "x1a0reN.Launcher");
        }

        private static string RemoveUnsafeControls(string value)
        {
            var result = new StringBuilder(value.Length);
            foreach (char current in value)
            {
                if (!char.IsControl(current) ||
                    current == '\r' ||
                    current == '\n' ||
                    current == '\t')
                {
                    result.Append(current);
                }
            }
            return result.ToString();
        }

        private static string Redact(string value)
        {
            value = PrivateKeyPattern.Replace(value, "[REDACTED_PRIVATE_KEY]");
            value = UriCredentialPattern.Replace(
                value,
                "${scheme}://[REDACTED]@");
            value = SecretPattern.Replace(value, "[REDACTED]");
            value = SensitiveHeaderPattern.Replace(
                value,
                "${key}=[REDACTED]");
            return SensitiveAssignmentPattern.Replace(
                value,
                "${key}=[REDACTED]");
        }

        private static string Utf8Tail(string value, int maximumBytes)
        {
            var encoding = new UTF8Encoding(false);
            if (encoding.GetByteCount(value) <= maximumBytes)
            {
                return value;
            }

            int low = 0;
            int high = value.Length;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (encoding.GetByteCount(value.Substring(middle)) > maximumBytes)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            int start = low;
            if (start > 0 &&
                start < value.Length - 1 &&
                char.IsLowSurrogate(value[start]) &&
                char.IsHighSurrogate(value[start - 1]))
            {
                start++;
            }
            int nextLine = value.IndexOf('\n', start);
            if (nextLine >= 0 && nextLine + 1 < value.Length)
            {
                start = nextLine + 1;
            }
            return value.Substring(start);
        }
    }
}
