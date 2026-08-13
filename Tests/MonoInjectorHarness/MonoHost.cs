using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

internal static class MonoHost
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_set_dirs(string assemblyDir, string configDir);

    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_set_assemblies_path(string path);

    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_config_parse(string fileName);

    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mono_jit_init_version(
        string domainName,
        string runtimeVersion);

    [DllImport("mono.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void mono_jit_cleanup(IntPtr domain);

    private static int Main(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine(
                "usage: MonoHost.exe <mono-dir> <managed-dir> <ready-file>");
            return 2;
        }

        string monoDirectory = Path.GetFullPath(args[0]);
        string managedDirectory = Path.GetFullPath(args[1]);
        string readyFile = Path.GetFullPath(args[2]);
        string configDirectory = Path.Combine(monoDirectory, "etc");

        if (!SetDllDirectory(monoDirectory))
        {
            Console.Error.WriteLine(
                "SetDllDirectory failed: " + Marshal.GetLastWin32Error());
            return 3;
        }

        mono_set_dirs(managedDirectory, configDirectory);
        mono_set_assemblies_path(managedDirectory);
        mono_config_parse(null);

        IntPtr domain = mono_jit_init_version(
            "x1a0reN.InjectorHarness",
            "v2.0.50727");
        if (domain == IntPtr.Zero)
        {
            Console.Error.WriteLine("mono_jit_init_version failed");
            return 4;
        }

        try
        {
            File.WriteAllText(
                readyFile,
                Process.GetCurrentProcess().Id.ToString());
            Thread.Sleep(TimeSpan.FromMinutes(2));
            return 0;
        }
        finally
        {
            mono_jit_cleanup(domain);
        }
    }
}
