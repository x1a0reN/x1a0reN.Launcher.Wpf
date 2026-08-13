using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using X1a0reN.Launcher.Injection;

namespace X1a0reN.Launcher.Verification
{
    internal sealed class PublicTrialReceipt
    {
        internal PublicTrialReceipt(
            string campaignSlug,
            DateTime entitlementExpiresAtUtc)
        {
            CampaignSlug = campaignSlug;
            EntitlementExpiresAtUtc = entitlementExpiresAtUtc;
        }

        internal string CampaignSlug { get; private set; }
        internal DateTime EntitlementExpiresAtUtc { get; private set; }
    }

    internal static class VeriGateCredentialStore
    {
        private const string CredentialFileName = "direct-card.dpapi";
        private const string HandoffCredentialPrefix = "direct-card-handoff-";
        private const string PublicTrialReceiptFileName =
            "public-trial-receipt.dpapi";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(
            "VeriGate.DirectCard|" +
            VeriGateOptions.TenantId + "|" +
            VeriGateOptions.ApplicationId + "|" +
            VeriGateOptions.EnvironmentId);
        private static readonly byte[] PublicTrialReceiptEntropy =
            Encoding.UTF8.GetBytes(
                "VeriGate.PublicTrialReceipt|" +
                VeriGateOptions.TenantId + "|" +
                VeriGateOptions.ApplicationId + "|" +
                VeriGateOptions.EnvironmentId + "|" +
                VeriGateOptions.PublicTrialCampaignSlug);

        internal static string StorageRoot
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "x1a0reN.Launcher",
                    "VeriGate");
            }
        }

        internal static void Save(string directCard)
        {
            string normalized = (directCard ?? string.Empty).Trim();
            if (normalized.Length != 78)
            {
                throw new VeriGateException(1);
            }

            Directory.CreateDirectory(StorageRoot);
            byte[] plaintext = Encoding.UTF8.GetBytes(normalized);
            byte[] encrypted = null;
            try
            {
                encrypted = ProtectedData.Protect(
                    plaintext,
                    Entropy,
                    DataProtectionScope.CurrentUser);
                string path = Path.Combine(StorageRoot, CredentialFileName);
                string temporaryPath = path + ".tmp";
                File.WriteAllBytes(temporaryPath, encrypted);
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
                InjectionLog.Write(
                    "remembered access license saved protection=DPAPI/CurrentUser" +
                    " encrypted_bytes=" + encrypted.Length + " path=" + path);
            }
            finally
            {
                Array.Clear(plaintext, 0, plaintext.Length);
                if (encrypted != null)
                {
                    Array.Clear(encrypted, 0, encrypted.Length);
                }
            }
        }

        internal static void SaveHandoff(int processId, string directCard)
        {
            string normalized = (directCard ?? string.Empty).Trim();
            if (processId <= 0 || normalized.Length != 78)
            {
                throw new VeriGateException(1);
            }

            Directory.CreateDirectory(StorageRoot);
            string payload = DateTime.UtcNow.Ticks.ToString(
                CultureInfo.InvariantCulture) + "\n" + normalized;
            byte[] plaintext = Encoding.UTF8.GetBytes(payload);
            byte[] encrypted = null;
            try
            {
                encrypted = ProtectedData.Protect(
                    plaintext,
                    GetHandoffEntropy(processId),
                    DataProtectionScope.CurrentUser);
                string path = GetHandoffPath(processId);
                string temporaryPath = path + ".tmp";
                File.WriteAllBytes(temporaryPath, encrypted);
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
                File.SetAttributes(
                    path,
                    File.GetAttributes(path) | FileAttributes.Hidden);
                InjectionLog.Write(
                    "handoff access license saved protection=DPAPI/CurrentUser" +
                    " targetPid=" + processId +
                    " encrypted_bytes=" + encrypted.Length);
            }
            finally
            {
                Array.Clear(plaintext, 0, plaintext.Length);
                if (encrypted != null)
                {
                    Array.Clear(encrypted, 0, encrypted.Length);
                }
            }
        }

        internal static void SaveSurvivalHandoff(
            int processId,
            string directCard,
            string edition,
            IEnumerable<ulong> protectedCharacterIds)
        {
            string normalized = (directCard ?? string.Empty).Trim();
            if (processId <= 0 || normalized.Length != 78)
            {
                throw new VeriGateException(1);
            }

            List<ulong> ids = protectedCharacterIds == null
                ? new List<ulong>()
                : new List<ulong>(protectedCharacterIds);
            string idText = string.Join(
                ",",
                ids.ConvertAll(id => id.ToString(CultureInfo.InvariantCulture)));

            Directory.CreateDirectory(StorageRoot);
            string payload =
                "sv2\n" +
                DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + "\n" +
                normalized + "\n" +
                (edition ?? string.Empty).Trim() + "\n" +
                idText;
            byte[] plaintext = Encoding.UTF8.GetBytes(payload);
            byte[] encrypted = null;
            try
            {
                encrypted = ProtectedData.Protect(
                    plaintext,
                    GetHandoffEntropy(processId),
                    DataProtectionScope.CurrentUser);
                string path = GetHandoffPath(processId);
                string temporaryPath = path + ".tmp";
                File.WriteAllBytes(temporaryPath, encrypted);
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
                File.SetAttributes(
                    path,
                    File.GetAttributes(path) | FileAttributes.Hidden);
                InjectionLog.Write(
                    "survival handoff saved protection=DPAPI/CurrentUser" +
                    " targetPid=" + processId +
                    " edition=" + (edition ?? string.Empty) +
                    " protected_count=" + ids.Count);
            }
            finally
            {
                Array.Clear(plaintext, 0, plaintext.Length);
                if (encrypted != null)
                {
                    Array.Clear(encrypted, 0, encrypted.Length);
                }
            }
        }

        internal static string Load()
        {
            string path = Path.Combine(StorageRoot, CredentialFileName);
            if (!File.Exists(path))
            {
                InjectionLog.Write(
                    "remembered access license load skipped reason=file_missing" +
                    " path=" + path);
                return string.Empty;
            }

            byte[] encrypted = null;
            byte[] plaintext = null;
            try
            {
                encrypted = File.ReadAllBytes(path);
                plaintext = ProtectedData.Unprotect(
                    encrypted,
                    Entropy,
                    DataProtectionScope.CurrentUser);
                string directCard = Encoding.UTF8.GetString(plaintext).Trim();
                bool valid = directCard.Length == 78;
                InjectionLog.Write(
                    "remembered access license loaded protection=DPAPI/CurrentUser" +
                    " valid_length=" + valid +
                    " encrypted_bytes=" + encrypted.Length);
                return valid ? directCard : string.Empty;
            }
            catch (CryptographicException error)
            {
                InjectionLog.WriteException(
                    "remembered access license load failed stage=dpapi_unprotect",
                    error);
                return string.Empty;
            }
            catch (IOException error)
            {
                InjectionLog.WriteException(
                    "remembered access license load failed stage=file_read",
                    error);
                return string.Empty;
            }
            catch (UnauthorizedAccessException error)
            {
                InjectionLog.WriteException(
                    "remembered access license load failed stage=file_access",
                    error);
                return string.Empty;
            }
            finally
            {
                if (encrypted != null)
                {
                    Array.Clear(encrypted, 0, encrypted.Length);
                }
                if (plaintext != null)
                {
                    Array.Clear(plaintext, 0, plaintext.Length);
                }
            }
        }

        internal static void SavePublicTrialReceipt(
            DateTime entitlementExpiresAt)
        {
            DateTime expiresAtUtc = entitlementExpiresAt.ToUniversalTime();
            if (expiresAtUtc.Year < 2026 || expiresAtUtc.Year > 2100)
            {
                throw new VeriGateException(1);
            }

            Directory.CreateDirectory(StorageRoot);
            string payload =
                "v1\n" +
                VeriGateOptions.PublicTrialCampaignSlug + "\n" +
                expiresAtUtc.ToString("o", CultureInfo.InvariantCulture);
            byte[] plaintext = Encoding.UTF8.GetBytes(payload);
            byte[] encrypted = null;
            try
            {
                encrypted = ProtectedData.Protect(
                    plaintext,
                    PublicTrialReceiptEntropy,
                    DataProtectionScope.CurrentUser);
                string path = Path.Combine(
                    StorageRoot,
                    PublicTrialReceiptFileName);
                string temporaryPath = path + ".tmp";
                File.WriteAllBytes(temporaryPath, encrypted);
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
                File.SetAttributes(
                    path,
                    File.GetAttributes(path) | FileAttributes.Hidden);
                InjectionLog.Write(
                    "public trial receipt saved protection=DPAPI/CurrentUser" +
                    " campaign=" + VeriGateOptions.PublicTrialCampaignSlug +
                    " entitlement_expires_at=" +
                    expiresAtUtc.ToString("o", CultureInfo.InvariantCulture) +
                    " encrypted_bytes=" + encrypted.Length);
            }
            finally
            {
                Array.Clear(plaintext, 0, plaintext.Length);
                if (encrypted != null)
                {
                    Array.Clear(encrypted, 0, encrypted.Length);
                }
            }
        }

        internal static PublicTrialReceipt LoadPublicTrialReceipt()
        {
            string path = Path.Combine(
                StorageRoot,
                PublicTrialReceiptFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] encrypted = null;
            byte[] plaintext = null;
            try
            {
                encrypted = File.ReadAllBytes(path);
                plaintext = ProtectedData.Unprotect(
                    encrypted,
                    PublicTrialReceiptEntropy,
                    DataProtectionScope.CurrentUser);
                string[] fields = Encoding.UTF8.GetString(plaintext).Split('\n');
                DateTime expiresAt = DateTime.MinValue;
                bool valid =
                    fields.Length == 3 &&
                    string.Equals(fields[0], "v1", StringComparison.Ordinal) &&
                    string.Equals(
                        fields[1],
                        VeriGateOptions.PublicTrialCampaignSlug,
                        StringComparison.Ordinal) &&
                    DateTime.TryParseExact(
                        fields[2],
                        "o",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out expiresAt) &&
                    expiresAt.Year >= 2026 &&
                    expiresAt.Year <= 2100;
                InjectionLog.Write(
                    "public trial receipt loaded protection=DPAPI/CurrentUser" +
                    " valid=" + valid +
                    " encrypted_bytes=" + encrypted.Length);
                if (!valid)
                {
                    return null;
                }
                return new PublicTrialReceipt(
                    fields[1],
                    expiresAt.ToUniversalTime());
            }
            catch (CryptographicException error)
            {
                InjectionLog.WriteException(
                    "public trial receipt load failed stage=dpapi_unprotect",
                    error);
                return null;
            }
            catch (IOException error)
            {
                InjectionLog.WriteException(
                    "public trial receipt load failed stage=file_read",
                    error);
                return null;
            }
            catch (UnauthorizedAccessException error)
            {
                InjectionLog.WriteException(
                    "public trial receipt load failed stage=file_access",
                    error);
                return null;
            }
            finally
            {
                if (encrypted != null)
                {
                    Array.Clear(encrypted, 0, encrypted.Length);
                }
                if (plaintext != null)
                {
                    Array.Clear(plaintext, 0, plaintext.Length);
                }
            }
        }

        internal static void Forget()
        {
            string path = Path.Combine(StorageRoot, CredentialFileName);
            ForgetPath(path);
        }

        internal static void ForgetHandoff(int processId)
        {
            if (processId <= 0)
            {
                return;
            }
            ForgetPath(GetHandoffPath(processId));
        }

        private static string GetHandoffPath(int processId)
        {
            return Path.Combine(
                StorageRoot,
                HandoffCredentialPrefix +
                processId.ToString(CultureInfo.InvariantCulture) +
                ".dpapi");
        }

        private static byte[] GetHandoffEntropy(int processId)
        {
            return Encoding.UTF8.GetBytes(
                "VeriGate.DirectCard.Handoff|" +
                VeriGateOptions.TenantId + "|" +
                VeriGateOptions.ApplicationId + "|" +
                VeriGateOptions.EnvironmentId + "|" +
                processId.ToString(CultureInfo.InvariantCulture));
        }

        private static void ForgetPath(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    InjectionLog.Write(
                        "access license credential file removed path=" + path);
                }
            }
            catch (IOException error)
            {
                InjectionLog.WriteException(
                    "access license credential file removal failed stage=file_io",
                    error);
            }
            catch (UnauthorizedAccessException error)
            {
                InjectionLog.WriteException(
                    "access license credential file removal failed stage=file_access",
                    error);
            }
        }
    }
}
