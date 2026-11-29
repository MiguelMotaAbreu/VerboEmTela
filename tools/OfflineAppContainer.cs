using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

public sealed class OfflineAppContainer : IDisposable
{
    private const int ExtendedStartupInfoPresent = 0x00080000;
    private const int CreateNoWindow = 0x08000000;
    private const int UseStandardHandles = 0x00000100;
    private const int HandleList = 0x00020002;
    private const int SecurityCapabilities = 0x00020009;

    private readonly string _name = "VerboEmTelaOffline-" + Guid.NewGuid().ToString("N");
    private IntPtr _sid;

    public OfflineAppContainer()
    {
        Marshal.ThrowExceptionForHR(CreateAppContainerProfile(
            _name, _name, "VerboEmTela synthetic offline test", IntPtr.Zero, 0, out _sid));
    }

    public string Sid => new SecurityIdentifier(_sid).Value;

    public (int ExitCode, string Output) Run(string executable, string arguments, string workingDirectory)
    {
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        nuint size = 0;
        InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
        var attributes = Marshal.AllocHGlobal((nint)size);
        var caps = IntPtr.Zero;
        var handles = IntPtr.Zero;
        try
        {
            caps = Marshal.AllocHGlobal(Marshal.SizeOf<ContainerCapabilities>());
            handles = Marshal.AllocHGlobal(2 * IntPtr.Size);
            Check(InitializeProcThreadAttributeList(attributes, 2, 0, ref size));
            try
            {
                // Pass a package SID with an empty list of capabilities.
                Marshal.StructureToPtr(new ContainerCapabilities { Sid = _sid }, caps, false);
                Check(UpdateProcThreadAttribute(attributes, 0, SecurityCapabilities, caps,
                    (nuint)Marshal.SizeOf<ContainerCapabilities>(), IntPtr.Zero, IntPtr.Zero));

                var stdout = output.ClientSafePipeHandle.DangerousGetHandle();
                var stdin = input.ClientSafePipeHandle.DangerousGetHandle();
                Marshal.WriteIntPtr(handles, 0, stdout);
                Marshal.WriteIntPtr(handles, IntPtr.Size, stdin);
                Check(UpdateProcThreadAttribute(attributes, 0, HandleList, handles,
                    (nuint)(2 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero));

                var start = new StartupInfoEx
                {
                    Info = new StartupInfo
                    {
                        Size = Marshal.SizeOf<StartupInfoEx>(),
                        Flags = UseStandardHandles,
                        Input = stdin,
                        Output = stdout,
                        Error = stdout,
                    },
                    AttributeList = attributes,
                };
                Check(CreateProcessW(executable, new StringBuilder($"\"{executable}\" {arguments}"),
                    IntPtr.Zero, IntPtr.Zero, true, ExtendedStartupInfoPresent | CreateNoWindow,
                    IntPtr.Zero, workingDirectory, ref start, out var child));
                try
                {
                    output.DisposeLocalCopyOfClientHandle();
                    input.DisposeLocalCopyOfClientHandle();
                    input.Dispose();
                    using var reader = new StreamReader(output, Encoding.UTF8);
                    var transcript = reader.ReadToEndAsync();
                    if (WaitForSingleObject(child.Process, 35_000) != 0)
                    {
                        TerminateProcess(child.Process, 1);
                        WaitForSingleObject(child.Process, 3_000);
                        throw new TimeoutException("O processo isolado não foi concluído.");
                    }

                    Check(GetExitCodeProcess(child.Process, out var exitCode));
                    if (!transcript.Wait(3_000))
                    {
                        throw new TimeoutException("A saída do processo isolado ficou incompleta.");
                    }

                    return (unchecked((int)exitCode), transcript.Result);
                }
                finally
                {
                    CloseHandle(child.Thread);
                    CloseHandle(child.Process);
                }
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(caps);
            Marshal.FreeHGlobal(attributes);
        }
    }

    public void Dispose()
    {
        if (_sid != IntPtr.Zero)
        {
            FreeSid(_sid);
            _sid = IntPtr.Zero;
            Marshal.ThrowExceptionForHR(DeleteAppContainerProfile(_name));
        }
    }

    private static void Check(bool success)
    {
        if (!success)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ContainerCapabilities
    {
        public IntPtr Sid, Capabilities;
        public uint Count, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr Reserved2, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo Info;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateAppContainerProfile(string name, string label, string description, IntPtr caps, uint count, out IntPtr sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    private static extern int DeleteAppContainerProfile(string name);
    [DllImport("advapi32.dll")] private static extern IntPtr FreeSid(IntPtr sid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int count, int flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr attributes, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttrs, IntPtr threadAttrs,
        bool inherit, uint flags, IntPtr env, string directory, ref StartupInfoEx start, out ProcessInfo child);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr handle, uint code);
}
