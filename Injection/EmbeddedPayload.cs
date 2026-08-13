using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

namespace X1a0reN.Launcher.Injection
{
    internal sealed class StagedPayload : IDisposable
    {
        private readonly string _root;
        private readonly List<string> _files;
        private bool _disposed;

        internal StagedPayload(string root, List<string> files)
        {
            _root = root;
            _files = files;
        }

        internal byte[] Read(string fileName)
        {
            return File.ReadAllBytes(Path.Combine(_root, fileName));
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            for (int attempt = 0; attempt < 6; attempt++)
            {
                bool pending = false;
                for (int i = 0; i < _files.Count; i++)
                {
                    string path = _files[i];
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    try
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                        File.Delete(path);
                    }
                    catch
                    {
                        pending = true;
                    }
                }

                if (!pending)
                {
                    break;
                }
                Thread.Sleep(80);
            }

            try
            {
                if (Directory.Exists(_root) &&
                    Directory.GetFileSystemEntries(_root).Length == 0)
                {
                    File.SetAttributes(_root, FileAttributes.Directory);
                    Directory.Delete(_root, false);
                }
            }
            catch
            {
            }

            InjectionLog.Write(Directory.Exists(_root)
                ? "payload cleanup incomplete root=" + _root
                : "payload cleanup complete");
        }
    }

    internal static class EmbeddedPayload
    {
        internal const string HarmonyFileName = "0Harmony.dll";
        internal const string CecilFileName = "Mono.Cecil.dll";
        internal const string BouncyCastleFileName = "BouncyCastle.Crypto.dll";
        internal const string MainFileName = "ASWDEBUG.dll";

        private const string HarmonyResource =
            "X1a0reN.Launcher.Payload.0Harmony.dll";
        private const string CecilResource =
            "X1a0reN.Launcher.Payload.Mono.Cecil.dll";
        private const string BouncyCastleResource =
            "X1a0reN.Launcher.Payload.BouncyCastle.Crypto.dll";

        internal static StagedPayload Extract()
        {
            string cacheRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "CLR_v4.0",
                "NativeCache");
            Directory.CreateDirectory(cacheRoot);

            string root = Path.Combine(cacheRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var files = new List<string>(3);
            try
            {
                File.SetAttributes(root,
                    FileAttributes.Directory |
                    FileAttributes.Hidden |
                    FileAttributes.NotContentIndexed);
                ExtractOne(HarmonyResource, Path.Combine(root, HarmonyFileName), files);
                ExtractOne(CecilResource, Path.Combine(root, CecilFileName), files);
                ExtractOne(
                    BouncyCastleResource,
                    Path.Combine(root, BouncyCastleFileName),
                    files);
                InjectionLog.Write("payload staged root=" + root);
                return new StagedPayload(root, files);
            }
            catch
            {
                new StagedPayload(root, files).Dispose();
                throw;
            }
        }

        private static void ExtractOne(string resourceName, string path, List<string> files)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream input = assembly.GetManifestResourceStream(resourceName))
            {
                if (input == null)
                {
                    throw new InvalidOperationException(
                        "EXE 中缺少注入资源：" + resourceName);
                }

                using (var output = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.WriteThrough))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                }
            }

            // Register the completed file before nonessential attribute/log operations.
            files.Add(path);
            File.SetAttributes(path,
                FileAttributes.Hidden |
                FileAttributes.NotContentIndexed |
                FileAttributes.Temporary);
            InjectionLog.Write("payload extracted file=" + Path.GetFileName(path) +
                " sha256=" + ComputeSha256(path));
        }

        private static string ComputeSha256(string path)
        {
            using (var algorithm = SHA256.Create())
            using (var input = File.OpenRead(path))
            {
                return BitConverter.ToString(algorithm.ComputeHash(input))
                    .Replace("-", string.Empty);
            }
        }
    }
}
