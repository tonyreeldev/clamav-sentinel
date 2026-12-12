using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>
/// Confía en el clamd registrado solo si el PID está vivo, su ejecutable es nuestro clamd.exe y es dueño del
/// puerto TCP en escucha (tabla TCP de Windows). Así un proceso ajeno que responda PONG no se reutiliza.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsClamdOwnershipVerifier : IClamdOwnershipVerifier
{
    public bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory)
    {
        if (instance.Endpoint is not TcpClamdEndpoint tcp)
        {
            return false;
        }
        var image = GetProcessImagePath(instance.Pid);
        if (image is null || !string.Equals(Path.GetFullPath(image), Path.GetFullPath(expectedClamdPath), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return FindListeningOwnerPids(tcp.Port).Contains(instance.Pid);
    }

    /// <summary>Ruta del ejecutable del proceso, o null si no existe o no se puede abrir.</summary>
    internal static unsafe string? GetProcessImagePath(int pid)
    {
        const uint processQueryLimitedInformation = 0x1000;
        var handle = OpenProcess(processQueryLimitedInformation, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            // Un proceso terminado cuyo handle sigue abierto por alguien no cuenta como vivo.
            if (GetExitCodeProcess(handle, out var exitCode) && exitCode != StillActive)
            {
                return null;
            }
            var buffer = new char[32768];
            var size = (uint)buffer.Length;
            fixed (char* p = buffer)
            {
                if (!QueryFullProcessImageNameW(handle, 0, p, ref size))
                {
                    return null;
                }
            }
            return new string(buffer, 0, (int)size);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>PIDs que escuchan en el puerto TCP IPv4 dado (en 127.0.0.1 o en todas las interfaces).</summary>
    internal static unsafe IReadOnlyList<int> FindListeningOwnerPids(int port)
    {
        const int afInet = 2;
        const int tcpTableOwnerPidListener = 3;
        const uint errorInsufficientBuffer = 122;

        var size = 0;
        var rc = GetExtendedTcpTable(IntPtr.Zero, ref size, false, afInet, tcpTableOwnerPidListener, 0);
        // La tabla puede crecer entre las dos llamadas: reintentar unas veces.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (rc != errorInsufficientBuffer && rc != 0)
            {
                return [];
            }
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                rc = GetExtendedTcpTable(buffer, ref size, false, afInet, tcpTableOwnerPidListener, 0);
                if (rc == errorInsufficientBuffer)
                {
                    continue;
                }
                if (rc != 0)
                {
                    return [];
                }

                var count = *(uint*)buffer;
                var rows = (MibTcpRowOwnerPid*)((byte*)buffer + sizeof(uint));
                var result = new List<int>();
                for (var i = 0; i < count; i++)
                {
                    var row = rows[i];
                    // El puerto está en orden de red en los 16 bits bajos.
                    var localPort = (int)(((row.LocalPort & 0xFF) << 8) | ((row.LocalPort >> 8) & 0xFF));
                    // 127.0.0.1 en orden de red = 0x0100007F; 0.0.0.0 = cualquiera.
                    var loopbackOrAny = row.LocalAddr is 0x0100007F or 0;
                    if (localPort == port && loopbackOrAny)
                    {
                        result.Add((int)row.OwningPid);
                    }
                }
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return [];
    }

    private const uint StillActive = 259;

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        [MarshalAs(UnmanagedType.Bool)] bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, char* lpExeName, ref uint lpdwSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
