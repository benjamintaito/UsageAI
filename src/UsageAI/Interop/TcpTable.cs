using System.Runtime.InteropServices;

namespace UsageAI.Interop;

/// <summary>
/// Maps a process id to the TCP ports it is listening on, via
/// <c>GetExtendedTcpTable</c> in iphlpapi.dll. Antigravity's language server
/// picks its port at random on every launch and never writes it down, so the
/// only way to find it is to ask the OS what that process has bound.
/// IPv4 only, which is what the language server binds (127.0.0.1).
/// </summary>
public static class TcpTable
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const uint NoError = 0;
    private const uint ErrorInsufficientBuffer = 122;

    public static IReadOnlyList<int> ListeningPortsForProcess(int pid)
    {
        var ports = new List<int>();
        var bufferSize = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, sort: false, AfInet, TcpTableOwnerPidListener, 0);

        // The table can grow between the sizing call and the real one, in
        // which case the API reports the new size and is asked again.
        for (var attempt = 0; attempt < 4 && bufferSize > 0; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(bufferSize);
            try
            {
                var result = GetExtendedTcpTable(buffer, ref bufferSize, sort: false, AfInet, TcpTableOwnerPidListener, 0);
                if (result == ErrorInsufficientBuffer) continue;
                if (result != NoError) return ports;

                var rowCount = Marshal.ReadInt32(buffer);
                var rowPtr = IntPtr.Add(buffer, sizeof(uint));
                var rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();

                for (var i = 0; i < rowCount; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(
                        IntPtr.Add(rowPtr, i * rowSize));
                    if (row.owningPid != pid) continue;

                    // The port sits in the low 16 bits of the DWORD in network
                    // (big-endian) byte order, so the first byte in memory is
                    // the port's high byte.
                    ports.Add((row.localPort0 << 8) | row.localPort1);
                }
                return ports;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return ports;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint state;
        public uint localAddr;
        public byte localPort0;
        public byte localPort1;
        public byte localPort2;
        public byte localPort3;
        public uint remoteAddr;
        public byte remotePort0;
        public byte remotePort1;
        public byte remotePort2;
        public byte remotePort3;
        public int owningPid;
    }

    // Returns its error code directly; it does not use the thread's last-error value.
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(
        IntPtr tcpTable, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort, int ipVersion, int tableClass,
        int reserved);
}
