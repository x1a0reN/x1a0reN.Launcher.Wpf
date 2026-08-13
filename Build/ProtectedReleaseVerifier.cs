using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class ProtectedReleaseVerifier
{
    private static readonly string[] RequiredTypes =
    {
        "X1a0reN.Launcher.App",
        "X1a0reN.Launcher.MainWindow",
        "X1a0reN.Launcher.Views.LoginView",
        "X1a0reN.Launcher.Injection.MonoRemoteInjector"
    };

    private static readonly string[] RequiredResources =
    {
        "X1a0reN.Launcher.Native.verigate_sdk.dll",
        "X1a0reN.Launcher.Payload.0Harmony.dll",
        "X1a0reN.Launcher.Payload.Mono.Cecil.dll",
        "X1a0reN.Launcher.Payload.BouncyCastle.Crypto.dll",
        "X1a0reN.Launcher.CompilerReferences.UnityEngine.dll.gz",
        "X1a0reN.Launcher.CompilerReferences.Assembly-CSharp.dll.gz"
    };

    private static readonly string[] MainWindowHandlers =
    {
        "Window_Loaded",
        "Window_Closing",
        "TitleBar_MouseLeftButtonDown",
        "MinimizeButton_Click",
        "CloseButton_Click"
    };

    private static readonly string[] LoginViewHandlers =
    {
        "PasteButton_Click",
        "LicenseTextBox_TextChanged",
        "LicenseTextBox_KeyDown",
        "HelpButton_Click",
        "LoginButton_Click",
        "AnnouncementCard_MouseEnter",
        "AnnouncementCard_MouseLeave",
        "AnnouncementFrontCard_MouseLeftButtonUp",
        "AnnouncementPreviousButton_Click",
        "AnnouncementNextButton_Click",
        "SuccessCloseButton_Click",
        "AnnouncementDialogCloseButton_Click",
        "AnnouncementDialogAcknowledgeButton_Click",
        "UpdateCloseButton_Click",
        "UpdateLaterButton_Click",
        "UpdateNowButton_Click"
    };

    private static readonly string[] ReflectedInjectorMethods =
    {
        "Open",
        "Inject"
    };

    private static readonly string[] RequiredNativeEntryPoints =
    {
        "CreateRoundRectRgn",
        "CreateRectRgn",
        "DeleteObject",
        "SetWindowRgn",
        "GetWindowRect",
        "OpenProcess",
        "QueryFullProcessImageName",
        "CloseHandle",
        "VirtualAllocEx",
        "VirtualFreeEx",
        "WriteProcessMemory",
        "ReadProcessMemory",
        "FlushInstructionCache",
        "CreateRemoteThread",
        "WaitForSingleObject",
        "LoadLibraryEx",
        "FreeLibrary",
        "GetProcAddress",
        "LoadLibrary",
        "vg_sdk_protocol_version",
        "vg_sdk_list_public_software_announcements",
        "vg_sdk_last_error_diagnostic",
        "vg_sdk_windows_client_new",
        "vg_sdk_client_free",
        "vg_sdk_client_activate",
        "vg_sdk_client_create_session",
        "vg_sdk_client_refresh",
        "vg_sdk_client_verify",
        "vg_sdk_client_download_artifact",
        "vg_sdk_client_logout",
        "vg_sdk_buffer_free"
    };

    private static readonly string[] SensitiveOriginalMethodNames =
    {
        "AcquireCorePayloadForInjection",
        "CompleteAuthorizationHandoff",
        "DownloadCorePayloadAsync",
        "ReadBytesAndFree",
        "InjectExistingGame"
    };

    private static int Main(string[] args)
    {
        if (args.Length != 4)
        {
            Console.Error.WriteLine(
                "Usage: ProtectedReleaseVerifier <raw> <protected> <mapping> <version>");
            return 2;
        }

        try
        {
            AssemblyDefinition raw = AssemblyDefinition.ReadAssembly(args[0]);
            AssemblyDefinition protectedAssembly =
                AssemblyDefinition.ReadAssembly(args[1]);
            VerifyAssembly(raw, "raw", args[3]);
            VerifyAssembly(protectedAssembly, "protected", args[3]);
            VerifyWpfContract(protectedAssembly);
            VerifyNativeImports(protectedAssembly);
            VerifyResources(protectedAssembly);
            VerifyCompilerReferenceResources(raw, "raw");
            VerifyCompilerReferenceResources(protectedAssembly, "protected");
            VerifySensitiveNamesRemoved(protectedAssembly);
            VerifyObfuscation(
                raw,
                protectedAssembly,
                args[0],
                args[1],
                args[2]);

            Console.WriteLine("Protected launcher IL verification passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                "Protected launcher verification failed: " + exception.Message);
            return 1;
        }
    }

    private static void VerifyAssembly(
        AssemblyDefinition assembly,
        string label,
        string expectedVersion)
    {
        ModuleDefinition module = assembly.MainModule;
        Require(
            string.Equals(
                assembly.Name.Version.ToString(),
                expectedVersion,
                StringComparison.Ordinal),
            label + " assembly version is " + assembly.Name.Version +
            ", expected " + expectedVersion + ".");
        Require(
            module.Runtime == TargetRuntime.Net_4_0 &&
            module.RuntimeVersion.StartsWith(
                "v4.0",
                StringComparison.OrdinalIgnoreCase),
            label + " assembly no longer targets CLR 4: " +
            module.Runtime + " / " + module.RuntimeVersion + ".");
        Require(
            module.Architecture == TargetArchitecture.I386,
            label + " assembly is not I386: " + module.Architecture + ".");
        Require(
            (module.Attributes & ModuleAttributes.Required32Bit) != 0,
            label + " assembly no longer requires a 32-bit process.");
        Require(
            module.EntryPoint != null,
            label + " assembly has no managed entry point.");
        Require(
            !HasUnsafeDebugging(assembly.CustomAttributes) &&
            !HasUnsafeDebugging(module.CustomAttributes),
            label + " assembly enables JIT tracking, edit-and-continue, or " +
            "disabled optimizations through DebuggableAttribute.");
    }

    private static void VerifyWpfContract(AssemblyDefinition assembly)
    {
        foreach (string typeName in RequiredTypes)
        {
            Require(
                FindType(assembly.MainModule, typeName) != null,
                "Required WPF/injector type was renamed or removed: " + typeName + ".");
        }

        TypeDefinition app = FindType(
            assembly.MainModule,
            "X1a0reN.Launcher.App");
        Require(
            assembly.MainModule.EntryPoint.DeclaringType.FullName == app.FullName,
            "WPF entry point no longer belongs to App.");

        VerifyMethods(
            FindType(assembly.MainModule, "X1a0reN.Launcher.MainWindow"),
            MainWindowHandlers,
            "MainWindow XAML handler");
        VerifyMethods(
            FindType(assembly.MainModule, "X1a0reN.Launcher.Views.LoginView"),
            LoginViewHandlers,
            "LoginView XAML handler");
        VerifyMethods(
            FindType(
                assembly.MainModule,
                "X1a0reN.Launcher.Injection.MonoRemoteInjector"),
            ReflectedInjectorMethods,
            "injector reflection entry point");
    }

    private static void VerifyMethods(
        TypeDefinition type,
        IEnumerable<string> methodNames,
        string label)
    {
        foreach (string methodName in methodNames)
        {
            Require(
                FindMethod(type, methodName) != null,
                label + " is missing: " + type.FullName + "." + methodName + ".");
        }
    }

    private static void VerifyNativeImports(AssemblyDefinition assembly)
    {
        HashSet<string> entryPoints = new HashSet<string>(StringComparer.Ordinal);
        foreach (TypeDefinition type in AllTypes(assembly.MainModule))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (method.PInvokeInfo != null)
                {
                    entryPoints.Add(method.PInvokeInfo.EntryPoint);
                }
            }
        }

        foreach (string expected in RequiredNativeEntryPoints)
        {
            Require(
                entryPoints.Contains(expected),
                "Required native import entry point is missing: " + expected + ".");
        }
    }

    private static void VerifyResources(AssemblyDefinition assembly)
    {
        HashSet<string> resources = new HashSet<string>(StringComparer.Ordinal);
        foreach (Resource resource in assembly.MainModule.Resources)
        {
            resources.Add(resource.Name);
            Require(
                !resource.Name.EndsWith(
                    ".ASWDEBUG.dll",
                    StringComparison.OrdinalIgnoreCase),
                "Core ASWDEBUG.dll must not be embedded in the launcher: " +
                resource.Name + ".");
        }

        foreach (string expected in RequiredResources)
        {
            Require(
                resources.Contains(expected),
                "Required embedded dependency is missing: " + expected + ".");
        }
    }

    private static void VerifyCompilerReferenceResources(
        AssemblyDefinition assembly,
        string label)
    {
        object[,] expected =
        {
            {
                "X1a0reN.Launcher.CompilerReferences.UnityEngine.dll.gz",
                "UnityEngine",
                1079296L,
                "916757D5FE1E8D69283000FA740A47349C5C3EC3F6748FD0F84043FF9AB4CE12"
            },
            {
                "X1a0reN.Launcher.CompilerReferences.Assembly-CSharp.dll.gz",
                "Assembly-CSharp",
                5252096L,
                "B6FE97BC4783641B2DB0CF4CA7213FA146A1FE90CDAAA19339289E8D96BCEAAF"
            }
        };

        for (int i = 0; i < expected.GetLength(0); i++)
        {
            string resourceName = (string)expected[i, 0];
            EmbeddedResource embedded = null;
            foreach (Resource candidate in assembly.MainModule.Resources)
            {
                if (string.Equals(
                    candidate.Name,
                    resourceName,
                    StringComparison.Ordinal))
                {
                    embedded = candidate as EmbeddedResource;
                    break;
                }
            }
            Require(
                embedded != null,
                label + " compiler reference resource is missing: " +
                resourceName + ".");

            using (Stream compressed = embedded.GetResourceStream())
            using (var gzip = new GZipStream(
                compressed,
                CompressionMode.Decompress))
            using (var image = new MemoryStream())
            {
                byte[] buffer = new byte[64 * 1024];
                while (true)
                {
                    int read = gzip.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }
                    Require(
                        image.Length <= 16 * 1024 * 1024 - read,
                        label + " compiler reference exceeds 16 MiB: " +
                        resourceName + ".");
                    image.Write(buffer, 0, read);
                }

                Require(
                    image.Length == (long)expected[i, 2],
                    label + " compiler reference has unexpected size: " +
                    resourceName + ".");
                byte[] bytes = image.ToArray();
                Require(
                    string.Equals(
                        ComputeSha256(bytes),
                        (string)expected[i, 3],
                        StringComparison.OrdinalIgnoreCase),
                    label + " compiler reference has unexpected SHA-256: " +
                    resourceName + ".");

                image.Position = 0;
                AssemblyDefinition reference =
                    AssemblyDefinition.ReadAssembly(image);
                Require(
                    string.Equals(
                        reference.Name.Name,
                        (string)expected[i, 1],
                        StringComparison.Ordinal),
                    label + " compiler reference has unexpected identity: " +
                    reference.Name.Name + ".");
            }
        }
    }

    private static void VerifySensitiveNamesRemoved(AssemblyDefinition assembly)
    {
        HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
        foreach (TypeDefinition type in AllTypes(assembly.MainModule))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                names.Add(method.Name);
            }
        }

        foreach (string originalName in SensitiveOriginalMethodNames)
        {
            Require(
                !names.Contains(originalName),
                "Sensitive implementation method was not renamed: " +
                originalName + ".");
        }
    }

    private static void VerifyObfuscation(
        AssemblyDefinition raw,
        AssemblyDefinition protectedAssembly,
        string rawPath,
        string protectedPath,
        string mappingPath)
    {
        Require(
            !HashesEqual(rawPath, protectedPath),
            "Protected assembly is byte-identical to the raw assembly.");

        XmlDocument mapping = new XmlDocument();
        mapping.Load(mappingPath);
        int renamed = 0;
        XmlNodeList elements = mapping.SelectNodes("//*");
        foreach (XmlNode element in elements)
        {
            if (element.Attributes == null)
            {
                continue;
            }

            string status = GetAttribute(element, "status");
            string oldName = GetAttribute(element, "oldName");
            string newName = GetAttribute(element, "newName");
            if ((!string.IsNullOrEmpty(status) &&
                 string.Equals(
                     status,
                     "renamed",
                     StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(oldName) &&
                 !string.IsNullOrEmpty(newName) &&
                 !string.Equals(oldName, newName, StringComparison.Ordinal)))
            {
                renamed++;
            }
        }
        Require(
            renamed >= 25,
            "Obfuscation mapping contains only " + renamed +
            " renamed items; expected at least 25.");

        int rawStrings = CountStringLiterals(raw.MainModule);
        int protectedStrings = CountStringLiterals(protectedAssembly.MainModule);
        Require(
            protectedStrings < rawStrings,
            "String hiding did not reduce IL string literals: raw=" + rawStrings +
            ", protected=" + protectedStrings + ".");
    }

    private static int CountStringLiterals(ModuleDefinition module)
    {
        int count = 0;
        foreach (TypeDefinition type in AllTypes(module))
        {
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (Instruction instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode == OpCodes.Ldstr)
                    {
                        count++;
                    }
                }
            }
        }
        return count;
    }

    private static bool HasUnsafeDebugging(
        IEnumerable<CustomAttribute> attributes)
    {
        foreach (CustomAttribute attribute in attributes)
        {
            if (!string.Equals(
                attribute.AttributeType.FullName,
                "System.Diagnostics.DebuggableAttribute",
                StringComparison.Ordinal))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Count == 1)
            {
                int modes = Convert.ToInt32(
                    attribute.ConstructorArguments[0].Value);
                const int Default = 1;
                const int EnableEditAndContinue = 4;
                const int DisableOptimizations = 256;
                int unsafeModes =
                    Default | EnableEditAndContinue | DisableOptimizations;
                if ((modes & unsafeModes) != 0)
                {
                    return true;
                }
            }
            else if (attribute.ConstructorArguments.Count == 2)
            {
                if (Convert.ToBoolean(attribute.ConstructorArguments[0].Value) ||
                    Convert.ToBoolean(attribute.ConstructorArguments[1].Value))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static TypeDefinition FindType(ModuleDefinition module, string fullName)
    {
        foreach (TypeDefinition type in AllTypes(module))
        {
            if (string.Equals(type.FullName, fullName, StringComparison.Ordinal))
            {
                return type;
            }
        }
        return null;
    }

    private static MethodDefinition FindMethod(TypeDefinition type, string name)
    {
        foreach (MethodDefinition method in type.Methods)
        {
            if (string.Equals(method.Name, name, StringComparison.Ordinal))
            {
                return method;
            }
        }
        return null;
    }

    private static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
    {
        foreach (TypeDefinition type in module.Types)
        {
            foreach (TypeDefinition descendant in AllTypes(type))
            {
                yield return descendant;
            }
        }
    }

    private static IEnumerable<TypeDefinition> AllTypes(TypeDefinition type)
    {
        yield return type;
        foreach (TypeDefinition nested in type.NestedTypes)
        {
            foreach (TypeDefinition descendant in AllTypes(nested))
            {
                yield return descendant;
            }
        }
    }

    private static bool HashesEqual(string leftPath, string rightPath)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream left = File.OpenRead(leftPath))
        using (FileStream right = File.OpenRead(rightPath))
        {
            byte[] leftHash = sha.ComputeHash(left);
            byte[] rightHash = sha.ComputeHash(right);
            if (leftHash.Length != rightHash.Length)
            {
                return false;
            }
            for (int index = 0; index < leftHash.Length; index++)
            {
                if (leftHash[index] != rightHash[index])
                {
                    return false;
                }
            }
            return true;
        }
    }

    private static string ComputeSha256(byte[] value)
    {
        using (SHA256 sha = SHA256.Create())
        {
            return BitConverter.ToString(sha.ComputeHash(value))
                .Replace("-", string.Empty);
        }
    }

    private static string GetAttribute(XmlNode node, string name)
    {
        XmlAttribute attribute = node.Attributes[name];
        return attribute == null ? null : attribute.Value;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
