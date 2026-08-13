using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using X1a0reN.Launcher.Injection;

namespace X1a0reN.Launcher.Verification
{
    internal static class CompilerReferencePack
    {
        internal const string PackVersion = "managed-20260728-v1";

        private const int MaximumReferenceBytes = 16 * 1024 * 1024;
        private static readonly object Sync = new object();
        private static readonly ReferenceEntry[] Entries =
        {
            new ReferenceEntry(
                "UnityEngine.dll",
                "UnityEngine",
                "X1a0reN.Launcher.CompilerReferences.UnityEngine.dll.gz",
                1079296,
                "916757D5FE1E8D69283000FA740A47349C5C3EC3F6748FD0F84043FF9AB4CE12"),
            new ReferenceEntry(
                "Assembly-CSharp.dll",
                "Assembly-CSharp",
                "X1a0reN.Launcher.CompilerReferences.Assembly-CSharp.dll.gz",
                5252096,
                "B6FE97BC4783641B2DB0CF4CA7213FA146A1FE90CDAAA19339289E8D96BCEAAF")
        };

        private static string _releasedPath = string.Empty;

        internal static string EnsureReleased()
        {
            if (!string.IsNullOrEmpty(_releasedPath) &&
                VerifyPack(_releasedPath))
            {
                return _releasedPath;
            }

            lock (Sync)
            {
                if (!string.IsNullOrEmpty(_releasedPath) &&
                    VerifyPack(_releasedPath))
                {
                    return _releasedPath;
                }

                var stopwatch = Stopwatch.StartNew();
                string root = GetPackRoot();
                Directory.CreateDirectory(root);

                int created = 0;
                for (int i = 0; i < Entries.Length; i++)
                {
                    if (EnsureEntry(root, Entries[i]))
                    {
                        created++;
                    }
                }
                WriteManifest(root);

                if (!VerifyPack(root))
                {
                    throw new InvalidDataException(
                        "Compiler reference pack failed final verification.");
                }

                _releasedPath = root;
                InjectionLog.Write(
                    "compiler reference pack ready version=" + PackVersion +
                    " files=" + Entries.Length +
                    " refreshed=" + created +
                    " elapsed_ms=" + stopwatch.ElapsedMilliseconds +
                    " root=" + root);
                return root;
            }
        }

        private static string GetPackRoot()
        {
            string programData = Environment.GetFolderPath(
                Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrEmpty(programData))
            {
                programData = @"C:\ProgramData";
            }
            return Path.Combine(
                programData,
                "VeriGate",
                "CompilerReferences",
                PackVersion);
        }

        private static bool EnsureEntry(string root, ReferenceEntry entry)
        {
            string destination = Path.Combine(root, entry.FileName);
            if (VerifyFile(destination, entry))
            {
                return false;
            }

            string temporary = destination + ".tmp." +
                Process.GetCurrentProcess().Id + "." +
                Guid.NewGuid().ToString("N");
            try
            {
                ExtractEntry(entry, temporary);
                if (!VerifyFile(temporary, entry))
                {
                    throw new InvalidDataException(
                        "Embedded compiler reference failed verification: " +
                        entry.FileName);
                }

                try
                {
                    if (File.Exists(destination))
                    {
                        File.Replace(temporary, destination, null, true);
                    }
                    else
                    {
                        File.Move(temporary, destination);
                    }
                }
                catch (IOException)
                {
                    if (!VerifyFile(destination, entry))
                    {
                        throw;
                    }
                }

                if (!VerifyFile(destination, entry))
                {
                    throw new InvalidDataException(
                        "Published compiler reference failed verification: " +
                        entry.FileName);
                }
                InjectionLog.Write(
                    "compiler reference released file=" + entry.FileName +
                    " bytes=" + entry.ExpectedBytes +
                    " sha256=" + entry.ExpectedSha256);
                return true;
            }
            finally
            {
                TryDelete(temporary);
            }
        }

        private static void ExtractEntry(ReferenceEntry entry, string path)
        {
            Assembly owner = Assembly.GetExecutingAssembly();
            using (Stream compressed = owner.GetManifestResourceStream(
                entry.ResourceName))
            {
                if (compressed == null)
                {
                    throw new InvalidOperationException(
                        "Launcher is missing compiler reference resource: " +
                        entry.ResourceName);
                }

                using (var gzip = new GZipStream(
                    compressed,
                    CompressionMode.Decompress))
                using (var output = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    64 * 1024,
                    FileOptions.WriteThrough))
                {
                    byte[] buffer = new byte[64 * 1024];
                    int total = 0;
                    while (true)
                    {
                        int read = gzip.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            break;
                        }
                        if (total > MaximumReferenceBytes - read ||
                            total > entry.ExpectedBytes - read)
                        {
                            throw new InvalidDataException(
                                "Embedded compiler reference exceeds expected size: " +
                                entry.FileName);
                        }
                        output.Write(buffer, 0, read);
                        total += read;
                    }
                    if (total != entry.ExpectedBytes)
                    {
                        throw new InvalidDataException(
                            "Embedded compiler reference has unexpected size: " +
                            entry.FileName);
                    }
                    output.Flush(true);
                }
            }
        }

        private static bool VerifyPack(string root)
        {
            try
            {
                for (int i = 0; i < Entries.Length; i++)
                {
                    if (!VerifyFile(
                        Path.Combine(root, Entries[i].FileName),
                        Entries[i]))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool VerifyFile(string path, ReferenceEntry entry)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }
            try
            {
                var file = new FileInfo(path);
                if (file.Length != entry.ExpectedBytes)
                {
                    return false;
                }

                AssemblyName identity = AssemblyName.GetAssemblyName(path);
                if (identity == null ||
                    !string.Equals(
                        identity.Name,
                        entry.AssemblyName,
                        StringComparison.Ordinal))
                {
                    return false;
                }

                return string.Equals(
                    ComputeSha256(path),
                    entry.ExpectedSha256,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void WriteManifest(string root)
        {
            var text = new StringBuilder();
            text.AppendLine("format=verigate-compiler-reference-pack-v1");
            text.AppendLine("version=" + PackVersion);
            for (int i = 0; i < Entries.Length; i++)
            {
                ReferenceEntry entry = Entries[i];
                text.AppendLine(
                    entry.FileName + "=" + entry.ExpectedBytes + "," +
                    entry.ExpectedSha256);
            }

            string destination = Path.Combine(root, "pack.manifest");
            string temporary = destination + ".tmp." +
                Process.GetCurrentProcess().Id + "." +
                Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(
                    temporary,
                    text.ToString(),
                    new UTF8Encoding(false));
                if (File.Exists(destination))
                {
                    File.Replace(temporary, destination, null, true);
                }
                else
                {
                    File.Move(temporary, destination);
                }
            }
            catch (IOException)
            {
                if (!File.Exists(destination))
                {
                    throw;
                }
            }
            finally
            {
                TryDelete(temporary);
            }
        }

        private static string ComputeSha256(string path)
        {
            using (var algorithm = SHA256.Create())
            using (var input = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.SequentialScan))
            {
                return BitConverter.ToString(algorithm.ComputeHash(input))
                    .Replace("-", string.Empty);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        private sealed class ReferenceEntry
        {
            internal ReferenceEntry(
                string fileName,
                string assemblyName,
                string resourceName,
                int expectedBytes,
                string expectedSha256)
            {
                FileName = fileName;
                AssemblyName = assemblyName;
                ResourceName = resourceName;
                ExpectedBytes = expectedBytes;
                ExpectedSha256 = expectedSha256;
            }

            internal readonly string FileName;
            internal readonly string AssemblyName;
            internal readonly string ResourceName;
            internal readonly int ExpectedBytes;
            internal readonly string ExpectedSha256;
        }
    }
}
