using System.Runtime.InteropServices;

namespace UsageAI.Interop;

/// <summary>
/// Maps a process id to the TCP ports it is listening on, via
/// <c>GetExtendedTcpTable</c> in iphlpapi.dll. This is the Windows equivalent
/// of the original's `lsof -a -p &lt;pid&gt; -iTCP -sTCP:LISTEN` — Antigravity's
/// language server picks its port at random on every launch and never writes
/// it down, so the only way to find it is to ask the OS what that process has
/// bound.
/// </summary>
public static class TcpTable
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;

    public static IReadOnlyList<int> ListeningPortsForProcess(int pid)
    {
        var ports = new List<int>();
        var bufferSize = 0;

        _ = GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, sort: true, AfInet, TcpTableOwnerPidListener, 0);
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            var result = GetExtendedTcpTable(buffer, ref bufferSize, sort: true, AfInet, TcpTableOwnerPidListener, 0);
            if (result != 0) return ports;

            var rowCount = Marshal.ReadInt32(buffer);
            var rowPtr = IntPtr.Add(buffer, 4);
            var rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();

            for (var i = 0; i < rowCount; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(
                    IntPtr.Add(rowPtr, i * rowSize));
                if (row.owningPid != pid) continue;

                // The port sits in the low 16 bits of a little-endian DWORD,
                // but in network (big-endian) byte order within those two
                // bytes — so the first byte in memory is the port's high byte.
                var port = (row.localPort0 << 8) | row.localPort1;
                ports.Add(port);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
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

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr tcpTable, ref int size, bool sort, int ipVersion, int tableClass, int reserved);
}
