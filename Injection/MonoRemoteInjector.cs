using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace X1a0reN.Launcher.Injection
{
    internal sealed class MonoRuntimeNotReadyException : Exception
    {
        internal MonoRuntimeNotReadyException(string message)
            : base(message)
        {
        }
    }

    internal sealed class MonoRemoteInjector : IDisposable
    {
        private const uint ProcessCreateThread = 0x0002;
        private const uint ProcessVmOperation = 0x0008;
        private const uint ProcessVmRead = 0x0010;
        private const uint ProcessVmWrite = 0x0020;
        private const uint ProcessQueryInformation = 0x0400;
        private const uint MemCommit = 0x1000;
        private const uint MemReserve = 0x2000;
        private const uint MemRelease = 0x8000;
        private const uint PageReadWrite = 0x04;
        private const uint PageExecuteReadWrite = 0x40;
        private const uint WaitObject0 = 0;
        private const uint WaitTimeout = 0x00000102;
        private const uint DontResolveDllReferences = 0x00000001;
        private const uint DefaultCallTimeoutMilliseconds = 10000;
        private const uint EntrypointCallTimeoutMilliseconds = 45000;
        private const int MaxMonoDomains = 32;
        private const int MonoAssemblyNameBufferBytes = 256;

        private readonly Process _process;
        private readonly IntPtr _processHandle;
        private readonly IntPtr _localMono;
        private readonly uint _remoteMonoBase;
        private uint _rootDomain;
        private bool _disposed;

        private MonoRemoteInjector(
            Process process,
            IntPtr processHandle,
            IntPtr localMono,
            uint remoteMonoBase,
            uint rootDomain)
        {
            _process = process;
            _processHandle = processHandle;
            _localMono = localMono;
            _remoteMonoBase = remoteMonoBase;
            _rootDomain = rootDomain;
        }

        internal static MonoRemoteInjector Open(Process process)
        {
            if (IntPtr.Size != 4)
            {
                throw new InvalidOperationException("Mono 注入器必须以 x86 运行。");
            }
            if (process == null || process.HasExited)
            {
                throw new MonoRuntimeNotReadyException("目标进程尚未运行。");
            }

            ProcessModule monoModule = FindMonoModule(process);
            if (monoModule == null)
            {
                throw new MonoRuntimeNotReadyException("目标 Mono 运行库尚未加载。");
            }

            IntPtr processHandle = OpenProcess(
                ProcessCreateThread |
                ProcessVmOperation |
                ProcessVmRead |
                ProcessVmWrite |
                ProcessQueryInformation,
                false,
                process.Id);
            if (processHandle == IntPtr.Zero)
            {
                int openError = Marshal.GetLastWin32Error();
                try
                {
                    if (process.HasExited)
                    {
                        throw new MonoRuntimeNotReadyException(
                            "目标进程已在初始化期间退出。");
                    }
                }
                catch (InvalidOperationException)
                {
                    throw new MonoRuntimeNotReadyException(
                        "目标进程已在初始化期间退出。");
                }
                throw new Win32Exception(
                    openError,
                    "无法打开目标游戏进程。");
            }

            IntPtr localMono = LoadLibraryEx(
                monoModule.FileName,
                IntPtr.Zero,
                DontResolveDllReferences);
            if (localMono == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                CloseHandle(processHandle);
                throw new Win32Exception(error, "无法读取目标 Mono 导出表。");
            }

            var injector = new MonoRemoteInjector(
                process,
                processHandle,
                localMono,
                unchecked((uint)monoModule.BaseAddress.ToInt32()),
                0);
            try
            {
                uint rootDomain = injector.Call(
                    injector.Resolve("mono_get_root_domain"),
                    new uint[0],
                    false);
                if (rootDomain == 0)
                {
                    throw new MonoRuntimeNotReadyException("Mono 根域尚未初始化。");
                }

                injector._rootDomain = rootDomain;
                injector._rootDomain = injector.SelectTargetDomain(rootDomain);
                return injector;
            }
            catch
            {
                injector.Dispose();
                throw;
            }
        }

        internal void Inject(
            byte[] harmonyImage,
            byte[] cecilImage,
            byte[] bouncyCastleImage,
            byte[] mainImage)
        {
            if (harmonyImage == null || harmonyImage.Length == 0)
            {
                throw new ArgumentException("0Harmony 资源为空。", "harmonyImage");
            }
            if (mainImage == null || mainImage.Length == 0)
            {
                throw new ArgumentException("ASWDEBUG 资源为空。", "mainImage");
            }

            if (cecilImage == null || cecilImage.Length == 0)
            {
                throw new ArgumentException(
                    "Mono.Cecil resource is empty.",
                    "cecilImage");
            }
            if (bouncyCastleImage == null || bouncyCastleImage.Length == 0)
            {
                throw new ArgumentException(
                    "BouncyCastle.Crypto resource is empty.",
                    "bouncyCastleImage");
            }

            LoadAssembly(harmonyImage, EmbeddedPayload.HarmonyFileName);
            LoadAssembly(cecilImage, EmbeddedPayload.CecilFileName);
            LoadAssembly(
                bouncyCastleImage,
                EmbeddedPayload.BouncyCastleFileName);
            uint mainAssembly = LoadAssembly(mainImage, EmbeddedPayload.MainFileName);
            uint image = Call(
                Resolve("mono_assembly_get_image"),
                new[] { mainAssembly },
                true);
            if (image == 0)
            {
                throw new InvalidOperationException("无法取得 ASWDEBUG MonoImage。");
            }

            InvokeStatic(image, "Doorstop", "Entrypoint", "StartInjected");
            InjectionLog.Write("mono runtime invoke completed targetPid=" + _process.Id);
        }

        private uint LoadAssembly(byte[] imageBytes, string fileName)
        {
            using (RemoteAllocation imageData = Allocate(imageBytes, PageReadWrite))
            using (RemoteAllocation status = Allocate(new byte[4], PageReadWrite))
            using (RemoteAllocation name = AllocateUtf8(fileName))
            {
                uint image = Call(
                    Resolve("mono_image_open_from_data_full"),
                    new[]
                    {
                        imageData.Address,
                        unchecked((uint)imageBytes.Length),
                        1u,
                        status.Address,
                        0u
                    },
                    true);
                if (image == 0)
                {
                    throw new InvalidOperationException(
                        "Mono 无法打开 " + fileName +
                        "，状态=" + ReadUInt32(status.Address));
                }

                Write(status.Address, new byte[4]);
                uint assembly = Call(
                    Resolve("mono_assembly_load_from_full"),
                    new[] { image, name.Address, status.Address, 0u },
                    true);
                if (assembly == 0)
                {
                    throw new InvalidOperationException(
                        "Mono 无法加载 " + fileName +
                        "，状态=" + ReadUInt32(status.Address));
                }

                InjectionLog.Write("mono assembly loaded file=" + fileName +
                    " assembly=0x" + assembly.ToString("X8"));
                return assembly;
            }
        }

        private void InvokeStatic(
            uint image,
            string namespaceName,
            string className,
            string methodName)
        {
            using (RemoteAllocation namespaceText = AllocateUtf8(namespaceName))
            using (RemoteAllocation classText = AllocateUtf8(className))
            using (RemoteAllocation methodText = AllocateUtf8(methodName))
            using (RemoteAllocation exception = Allocate(new byte[4], PageReadWrite))
            {
                uint klass = Call(
                    Resolve("mono_class_from_name"),
                    new[] { image, namespaceText.Address, classText.Address },
                    true);
                if (klass == 0)
                {
                    throw new MissingMemberException(
                        namespaceName + "." + className + " 不存在。");
                }

                uint method = Call(
                    Resolve("mono_class_get_method_from_name"),
                    new[] { klass, methodText.Address, 0u },
                    true);
                if (method == 0)
                {
                    throw new MissingMethodException(
                        namespaceName + "." + className + "." + methodName);
                }

                Call(
                    Resolve("mono_runtime_invoke"),
                    new[] { method, 0u, 0u, exception.Address },
                    true,
                    EntrypointCallTimeoutMilliseconds);
                uint exceptionObject = ReadUInt32(exception.Address);
                if (exceptionObject != 0)
                {
                    throw new InvalidOperationException(
                        "托管入口抛出异常，" +
                        DescribeManagedException(exceptionObject));
                }
            }
        }

        private string DescribeManagedException(uint exceptionObject)
        {
            string typeName = "unknown";
            try
            {
                uint klass = Call(
                    Resolve("mono_object_get_class"),
                    new[] { exceptionObject },
                    true);
                if (klass != 0)
                {
                    string className = ReadUtf8(
                        Call(
                            Resolve("mono_class_get_name"),
                            new[] { klass },
                            false),
                        512);
                    string namespaceName = ReadUtf8(
                        Call(
                            Resolve("mono_class_get_namespace"),
                            new[] { klass },
                            false),
                        512);
                    typeName = string.IsNullOrEmpty(namespaceName)
                        ? className
                        : namespaceName + "." + className;

                    using (RemoteAllocation methodName = AllocateUtf8("ToString"))
                    using (RemoteAllocation nestedException = Allocate(
                        new byte[4],
                        PageReadWrite))
                    {
                        uint method = Call(
                            Resolve("mono_class_get_method_from_name"),
                            new[] { klass, methodName.Address, 0u },
                            true);
                        if (method != 0)
                        {
                            uint virtualMethod = Call(
                                Resolve("mono_object_get_virtual_method"),
                                new[] { exceptionObject, method },
                                true);
                            if (virtualMethod != 0)
                            {
                                uint message = Call(
                                    Resolve("mono_runtime_invoke"),
                                    new[]
                                    {
                                        virtualMethod,
                                        exceptionObject,
                                        0u,
                                        nestedException.Address
                                    },
                                    true);
                                if (message != 0 &&
                                    ReadUInt32(nestedException.Address) == 0)
                                {
                                    uint utf8 = Call(
                                        Resolve("mono_string_to_utf8"),
                                        new[] { message },
                                        true);
                                    if (utf8 != 0)
                                    {
                                        try
                                        {
                                            string detail = ReadUtf8(utf8, 8192);
                                            if (!string.IsNullOrEmpty(detail))
                                            {
                                                return "type=" + typeName +
                                                    " detail=" + detail;
                                            }
                                        }
                                        finally
                                        {
                                            Call(
                                                Resolve("g_free"),
                                                new[] { utf8 },
                                                false);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception detailError)
            {
                InjectionLog.WriteException(
                    "managed exception detail extraction failed" +
                    " object=0x" + exceptionObject.ToString("X8") +
                    " type=" + typeName,
                    detailError);
            }
            return "type=" + typeName +
                " MonoObject=0x" + exceptionObject.ToString("X8");
        }

        private uint Call(
            uint function,
            uint[] arguments,
            bool attach,
            uint timeoutMilliseconds = DefaultCallTimeoutMilliseconds)
        {
            if (arguments == null)
            {
                arguments = new uint[0];
            }
            if (arguments.Length > 6)
            {
                throw new ArgumentOutOfRangeException("arguments");
            }

            byte[] context = new byte[44];
            PutUInt32(context, 0, function);
            for (int i = 0; i < arguments.Length; i++)
            {
                PutUInt32(context, 4 + i * 4, arguments[i]);
            }
            if (attach)
            {
                PutUInt32(context, 32, Resolve("mono_thread_attach"));
                PutUInt32(context, 36, _rootDomain);
                PutUInt32(context, 40, Resolve("mono_thread_detach"));
            }

            byte[] stub = BuildCallStub(arguments.Length);
            RemoteAllocation remoteContext = Allocate(context, PageReadWrite);
            RemoteAllocation remoteStub = null;
            IntPtr thread = IntPtr.Zero;
            bool threadStarted = false;
            bool threadCompleted = false;
            try
            {
                remoteStub = Allocate(stub, PageExecuteReadWrite);
                if (!FlushInstructionCache(
                    _processHandle,
                    new IntPtr(unchecked((int)remoteStub.Address)),
                    new UIntPtr(unchecked((uint)stub.Length))))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "刷新远程指令缓存失败。");
                }

                thread = CreateRemoteThread(
                    _processHandle,
                    IntPtr.Zero,
                    UIntPtr.Zero,
                    new IntPtr(unchecked((int)remoteStub.Address)),
                    new IntPtr(unchecked((int)remoteContext.Address)),
                    0,
                    IntPtr.Zero);
                if (thread == IntPtr.Zero)
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "无法创建 Mono 远程调用线程。");
                }
                threadStarted = true;

                uint wait = WaitForSingleObject(thread, timeoutMilliseconds);
                if (wait == WaitTimeout)
                {
                    throw new TimeoutException("Mono 远程调用超时。");
                }
                if (wait != WaitObject0)
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "等待 Mono 远程调用失败。");
                }
                threadCompleted = true;

                return ReadUInt32(remoteContext.Address + 28);
            }
            finally
            {
                if (thread != IntPtr.Zero)
                {
                    CloseHandle(thread);
                }

                // Never free code/context while a timed-out remote thread may still use them.
                if (!threadStarted || threadCompleted)
                {
                    if (remoteStub != null)
                    {
                        remoteStub.Dispose();
                    }
                    remoteContext.Dispose();
                }
                else
                {
                    InjectionLog.Write(
                        "remote call allocation retained after incomplete wait");
                }
            }
        }

        private uint Resolve(string exportName)
        {
            IntPtr localAddress = GetProcAddress(_localMono, exportName);
            if (localAddress == IntPtr.Zero)
            {
                throw new MissingMethodException("mono.dll!" + exportName);
            }

            long offset = localAddress.ToInt64() - _localMono.ToInt64();
            if (offset < 0 || offset > uint.MaxValue)
            {
                throw new InvalidDataException(
                    "Mono 导出地址超出 x86 地址范围：" + exportName);
            }
            return unchecked(_remoteMonoBase + (uint)offset);
        }

        private uint SelectTargetDomain(uint rootDomain)
        {
            try
            {
                uint[] domains = EnumerateDomains();
                if (domains.Length == 0)
                {
                    InjectionLog.Write(
                        "mono domain discovery returned no domains; using root" +
                        " root=0x" + rootDomain.ToString("X8"));
                    return rootDomain;
                }

                uint selected = rootDomain;
                var states = new StringBuilder();
                using (RemoteAllocation assemblyNameText =
                    AllocateUtf8("Assembly-CSharp"))
                using (RemoteAllocation assemblyName = Allocate(
                    new byte[MonoAssemblyNameBufferBytes],
                    PageReadWrite))
                {
                    uint parsed = Call(
                        Resolve("mono_assembly_name_parse"),
                        new[] { assemblyNameText.Address, assemblyName.Address },
                        false);
                    if (parsed == 0)
                    {
                        InjectionLog.Write(
                            "mono domain discovery could not parse Assembly-CSharp" +
                            " name; using root root=0x" +
                            rootDomain.ToString("X8"));
                        return rootDomain;
                    }

                    for (int i = 0; i < domains.Length; i++)
                    {
                        uint domain = domains[i];
                        _rootDomain = domain;
                        uint assembly = Call(
                            Resolve("mono_assembly_loaded"),
                            new[] { assemblyName.Address },
                            true);
                        if (states.Length > 0)
                        {
                            states.Append(',');
                        }
                        states.Append("0x");
                        states.Append(domain.ToString("X8"));
                        states.Append(domain == rootDomain ? ":root:" : ":child:");
                        states.Append(assembly == 0 ? "missing" : "loaded");

                        // Unity commonly loads game scripts into a child AppDomain.
                        if (assembly != 0 &&
                            (selected == rootDomain || domain != rootDomain))
                        {
                            selected = domain;
                        }
                    }
                }

                InjectionLog.Write(
                    "mono domains inspected count=" + domains.Length +
                    " states=" + states +
                    " selected=0x" + selected.ToString("X8") +
                    " root=0x" + rootDomain.ToString("X8"));
                return selected;
            }
            catch (Exception error)
            {
                _rootDomain = rootDomain;
                InjectionLog.WriteException(
                    "mono domain discovery failed; using root root=0x" +
                    rootDomain.ToString("X8"),
                    error);
                return rootDomain;
            }
        }

        private uint[] EnumerateDomains()
        {
            int contextSize = 4 + MaxMonoDomains * 4;
            byte[] callbackCode = BuildDomainEnumerationCallback();
            using (RemoteAllocation context = Allocate(
                new byte[contextSize],
                PageReadWrite))
            using (RemoteAllocation callback = Allocate(
                callbackCode,
                PageExecuteReadWrite))
            {
                if (!FlushInstructionCache(
                    _processHandle,
                    new IntPtr(unchecked((int)callback.Address)),
                    new UIntPtr(unchecked((uint)callbackCode.Length))))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "刷新 Mono AppDomain 枚举回调失败。");
                }

                Call(
                    Resolve("mono_domain_foreach"),
                    new[] { callback.Address, context.Address },
                    false);
                byte[] result = Read(context.Address, contextSize);
                int count = unchecked((int)BitConverter.ToUInt32(result, 0));
                count = Math.Max(0, Math.Min(count, MaxMonoDomains));
                var domains = new List<uint>(count);
                for (int i = 0; i < count; i++)
                {
                    uint domain = BitConverter.ToUInt32(result, 4 + i * 4);
                    if (domain != 0 && !domains.Contains(domain))
                    {
                        domains.Add(domain);
                    }
                }
                return domains.ToArray();
            }
        }

        private static byte[] BuildDomainEnumerationCallback()
        {
            return new byte[]
            {
                0x55,                         // push ebp
                0x8B, 0xEC,                   // mov ebp, esp
                0x56,                         // push esi
                0x8B, 0x75, 0x0C,             // mov esi, [ebp+0x0c]
                0x8B, 0x06,                   // mov eax, [esi]
                0x83, 0xF8, MaxMonoDomains,   // cmp eax, MaxMonoDomains
                0x73, 0x0A,                   // jae done
                0x8B, 0x55, 0x08,             // mov edx, [ebp+0x08]
                0x89, 0x54, 0x86, 0x04,       // mov [esi+eax*4+4], edx
                0x40,                         // inc eax
                0x89, 0x06,                   // mov [esi], eax
                0x5E,                         // done: pop esi
                0x8B, 0xE5,                   // mov esp, ebp
                0x5D,                         // pop ebp
                0xC3                          // ret
            };
        }

        private RemoteAllocation AllocateUtf8(string value)
        {
            byte[] text = Encoding.UTF8.GetBytes((value ?? string.Empty) + "\0");
            return Allocate(text, PageReadWrite);
        }

        private RemoteAllocation Allocate(byte[] value, uint protection)
        {
            IntPtr address = VirtualAllocEx(
                _processHandle,
                IntPtr.Zero,
                new UIntPtr(unchecked((uint)value.Length)),
                MemCommit | MemReserve,
                protection);
            if (address == IntPtr.Zero)
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "目标进程内存分配失败。");
            }

            var allocation = new RemoteAllocation(
                this,
                unchecked((uint)address.ToInt32()));
            try
            {
                Write(allocation.Address, value);
                return allocation;
            }
            catch
            {
                allocation.Dispose();
                throw;
            }
        }

        private void Write(uint address, byte[] value)
        {
            UIntPtr written;
            if (!WriteProcessMemory(
                _processHandle,
                new IntPtr(unchecked((int)address)),
                value,
                value.Length,
                out written) ||
                written.ToUInt64() != unchecked((ulong)value.Length))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "写入目标进程内存失败。");
            }
        }

        private uint ReadUInt32(uint address)
        {
            byte[] value = Read(address, 4);
            return BitConverter.ToUInt32(value, 0);
        }

        private byte[] Read(uint address, int size)
        {
            byte[] value = new byte[size];
            UIntPtr read;
            if (!ReadProcessMemory(
                _processHandle,
                new IntPtr(unchecked((int)address)),
                value,
                value.Length,
                out read) ||
                read.ToUInt64() != unchecked((ulong)value.Length))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "读取目标进程内存失败。");
            }
            return value;
        }

        private string ReadUtf8(uint address, int maxBytes)
        {
            if (address == 0 || maxBytes <= 0)
            {
                return string.Empty;
            }

            var bytes = new List<byte>(Math.Min(maxBytes, 256));
            const int ChunkBytes = 128;
            while (bytes.Count < maxBytes)
            {
                int requested = Math.Min(ChunkBytes, maxBytes - bytes.Count);
                byte[] chunk = new byte[requested];
                UIntPtr read;
                bool succeeded = ReadProcessMemory(
                    _processHandle,
                    new IntPtr(unchecked((int)(address + (uint)bytes.Count))),
                    chunk,
                    chunk.Length,
                    out read);
                int actual = unchecked((int)Math.Min(
                    read.ToUInt64(),
                    unchecked((ulong)chunk.Length)));
                if (!succeeded && actual == 0)
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "读取目标进程 UTF-8 字符串失败。");
                }

                for (int i = 0; i < actual; i++)
                {
                    if (chunk[i] == 0)
                    {
                        return Encoding.UTF8.GetString(bytes.ToArray());
                    }
                    bytes.Add(chunk[i]);
                }
                if (actual < requested)
                {
                    break;
                }
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        private void Free(uint address)
        {
            if (address == 0)
            {
                return;
            }
            VirtualFreeEx(
                _processHandle,
                new IntPtr(unchecked((int)address)),
                UIntPtr.Zero,
                MemRelease);
        }

        private static ProcessModule FindMonoModule(Process process)
        {
            try
            {
                foreach (ProcessModule module in process.Modules)
                {
                    if (string.Equals(
                        module.ModuleName,
                        "mono.dll",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        return module;
                    }
                }
                return null;
            }
            catch (Win32Exception error)
            {
                throw new MonoRuntimeNotReadyException(
                    "暂时无法读取目标模块：" + error.Message);
            }
            catch (InvalidOperationException error)
            {
                throw new MonoRuntimeNotReadyException(
                    "目标进程正在退出：" + error.Message);
            }
        }

        private static byte[] BuildCallStub(int argumentCount)
        {
            var code = new List<byte>(64);
            code.Add(0x55);
            code.Add(0x8B);
            code.Add(0xEC);
            code.Add(0x56);
            code.Add(0x57);
            code.Add(0x33);
            code.Add(0xFF);
            code.Add(0x8B);
            code.Add(0x75);
            code.Add(0x08);
            code.Add(0x8B);
            code.Add(0x46);
            code.Add(0x20);
            code.Add(0x85);
            code.Add(0xC0);
            code.Add(0x74);
            code.Add(0x0A);
            code.Add(0xFF);
            code.Add(0x76);
            code.Add(0x24);
            code.Add(0xFF);
            code.Add(0xD0);
            code.Add(0x83);
            code.Add(0xC4);
            code.Add(0x04);
            code.Add(0x8B);
            code.Add(0xF8);

            for (int i = argumentCount - 1; i >= 0; i--)
            {
                code.Add(0xFF);
                code.Add(0x76);
                code.Add(unchecked((byte)(4 + i * 4)));
            }

            code.Add(0x8B);
            code.Add(0x06);
            code.Add(0xFF);
            code.Add(0xD0);
            if (argumentCount > 0)
            {
                code.Add(0x83);
                code.Add(0xC4);
                code.Add(unchecked((byte)(argumentCount * 4)));
            }
            code.Add(0x89);
            code.Add(0x46);
            code.Add(0x1C);
            code.Add(0x8B);
            code.Add(0x46);
            code.Add(0x28);
            code.Add(0x85);
            code.Add(0xC0);
            code.Add(0x74);
            code.Add(0x0A);
            code.Add(0x85);
            code.Add(0xFF);
            code.Add(0x74);
            code.Add(0x06);
            code.Add(0x57);
            code.Add(0xFF);
            code.Add(0xD0);
            code.Add(0x83);
            code.Add(0xC4);
            code.Add(0x04);
            code.Add(0x5F);
            code.Add(0x5E);
            code.Add(0x8B);
            code.Add(0xE5);
            code.Add(0x5D);
            code.Add(0xC2);
            code.Add(0x04);
            code.Add(0x00);
            return code.ToArray();
        }

        private static void PutUInt32(byte[] target, int offset, uint value)
        {
            byte[] source = BitConverter.GetBytes(value);
            Buffer.BlockCopy(source, 0, target, offset, source.Length);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_localMono != IntPtr.Zero)
            {
                FreeLibrary(_localMono);
            }
            if (_processHandle != IntPtr.Zero)
            {
                CloseHandle(_processHandle);
            }
        }

        private sealed class RemoteAllocation : IDisposable
        {
            private MonoRemoteInjector _owner;

            internal RemoteAllocation(MonoRemoteInjector owner, uint address)
            {
                _owner = owner;
                Address = address;
            }

            internal uint Address { get; private set; }

            public void Dispose()
            {
                if (_owner == null)
                {
                    return;
                }
                _owner.Free(Address);
                _owner = null;
                Address = 0;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(
            uint desiredAccess,
            bool inheritHandle,
            int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(
            IntPtr process,
            IntPtr address,
            UIntPtr size,
            uint allocationType,
            uint protection);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(
            IntPtr process,
            IntPtr address,
            UIntPtr size,
            uint freeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(
            IntPtr process,
            IntPtr baseAddress,
            byte[] buffer,
            int size,
            out UIntPtr bytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(
            IntPtr process,
            IntPtr baseAddress,
            byte[] buffer,
            int size,
            out UIntPtr bytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(
            IntPtr process,
            IntPtr baseAddress,
            UIntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateRemoteThread(
            IntPtr process,
            IntPtr threadAttributes,
            UIntPtr stackSize,
            IntPtr startAddress,
            IntPtr parameter,
            uint creationFlags,
            IntPtr threadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(
            IntPtr handle,
            uint milliseconds);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(
            string fileName,
            IntPtr file,
            uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(
            IntPtr module,
            string procedureName);
    }
}
