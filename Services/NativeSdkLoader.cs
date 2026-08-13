using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using X1a0reN.Launcher.Injection;

namespace X1a0reN.Launcher.Verification
{
    internal static class NativeSdkLoader
    {
        private const string ResourceName = "X1a0reN.Launcher.Native.verigate_sdk.dll";
        private static readonly object Sync = new object();
        private static string _digest = string.Empty;
        private static string _path = string.Empty;
        private static int _bytes;
        private static IntPtr _module;

        internal static string LoadedDigest
        {
            get
            {
                EnsureLoaded();
                return _digest;
            }
        }

        internal static string LoadedPath
        {
            get
            {
                EnsureLoaded();
                return _path;
            }
        }

        internal static int LoadedBytes
        {
            get
            {
                EnsureLoaded();
                return _bytes;
            }
        }

        internal static void EnsureLoaded()
        {
            if (_module != IntPtr.Zero)
            {
                return;
            }

            lock (Sync)
            {
                if (_module != IntPtr.Zero)
                {
                    return;
                }

                var stopwatch = Stopwatch.StartNew();
                string stage = "read_embedded";
                byte[] image = null;
                try
                {
                    InjectionLog.Write(
                        "native SDK load started resource=" + ResourceName);
                    image = ReadEmbeddedImage();
                    stage = "hash_embedded";
                    string digest = ComputeSha256(image);
                    stage = "prepare_cache";
                    string directory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "x1a0reN.Launcher",
                        "Native",
                        digest);
                    Directory.CreateDirectory(directory);

                    string path = Path.Combine(directory, "verigate_sdk.dll");
                    bool cacheExists = File.Exists(path);
                    EnsureImage(path, image, digest);
                    InjectionLog.Write(
                        "native SDK cache verified bytes=" + image.Length +
                        " sha256=" + digest +
                        " cache=" + (cacheExists ? "hit" : "created") +
                        " path=" + path);
                    stage = "publish_digest";
                    PublishCurrentDigest(
                        Path.GetDirectoryName(directory),
                        digest);
                    stage = "load_library";
                    IntPtr module = LoadLibrary(path);
                    if (module == IntPtr.Zero)
                    {
                        throw new Win32Exception(
                            Marshal.GetLastWin32Error(),
                            "无法加载内嵌的 VeriGate 客户端组件。");
                    }
                    _digest = digest;
                    _path = path;
                    _bytes = image.Length;
                    _module = module;
                    InjectionLog.Write(
                        "native SDK load succeeded bytes=" + image.Length +
                        " sha256=" + digest +
                        " elapsed_ms=" + stopwatch.ElapsedMilliseconds);
                }
                catch (Exception error)
                {
                    InjectionLog.WriteException(
                        "native SDK load failed stage=" + stage +
                        " elapsed_ms=" + stopwatch.ElapsedMilliseconds,
                        error);
                    throw;
                }
                finally
                {
                    if (image != null)
                    {
                        Array.Clear(image, 0, image.Length);
                    }
                }
            }
        }

        private static void PublishCurrentDigest(string root, string digest)
        {
            string path = Path.Combine(root, "current.sha256");
            string temporary = path + ".tmp." +
                Process.GetCurrentProcess().Id + "." +
                Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(
                    temporary,
                    digest,
                    new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(temporary, path, null);
                        return;
                    }
                    catch (IOException)
                    {
                    }
                }

                try
                {
                    File.Move(temporary, path);
                }
                catch (IOException)
                {
                    File.WriteAllText(
                        path,
                        digest,
                        new UTF8Encoding(false));
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch
                {
                }
            }
        }

        private static byte[] ReadEmbeddedImage()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream stream = assembly.GetManifestResourceStream(ResourceName))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("EXE 中缺少 VeriGate 客户端组件。");
                }

                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        private static void EnsureImage(string path, byte[] expected, string expectedDigest)
        {
            if (File.Exists(path))
            {
                using (FileStream existing = File.OpenRead(path))
                {
                    if (ComputeSha256(existing) != expectedDigest)
                    {
                        throw new InvalidDataException("VeriGate 客户端缓存文件校验失败。");
                    }
                }
                return;
            }

            string temporary = path + ".tmp." +
                Process.GetCurrentProcess().Id + "." +
                Guid.NewGuid().ToString("N");
            try
            {
                using (var output = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                    output.Write(expected, 0, expected.Length);
                    output.Flush(true);
                }

                try
                {
                    File.Move(temporary, path);
                }
                catch (IOException)
                {
                    if (!File.Exists(path))
                    {
                        throw;
                    }

                    using (FileStream existing = File.OpenRead(path))
                    {
                        if (ComputeSha256(existing) != expectedDigest)
                        {
                            throw new InvalidDataException(
                                "VeriGate 客户端缓存文件竞争校验失败。");
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch
                {
                }
            }
        }

        private static string ComputeSha256(byte[] value)
        {
            using (var algorithm = SHA256.Create())
            {
                return ToHex(algorithm.ComputeHash(value));
            }
        }

        private static string ComputeSha256(Stream value)
        {
            using (var algorithm = SHA256.Create())
            {
                return ToHex(algorithm.ComputeHash(value));
            }
        }

        private static string ToHex(byte[] value)
        {
            return BitConverter.ToString(value).Replace("-", string.Empty).ToLowerInvariant();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string fileName);
    }
}
