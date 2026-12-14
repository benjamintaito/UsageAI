using System.Runtime.InteropServices;

namespace UsageAI.Interop;

/// <summary>
/// Read-only wrapper over the Win32 Credential Manager API (Advapi32.dll).
///
/// Go's <c>keyring</c> package, which Antigravity uses to store its Google
/// OAuth token, picks the OS-native store on every platform; on Windows that
/// is the Credential Manager. Nothing here writes or deletes a credential.
/// </summary>
public static class WindowsCredentialManager
{
    private const int CredTypeGeneric = 1;
    private const int ErrorNotFound = 1168;

    public sealed record StoredCredential(string TargetName, string? UserName, byte[] Blob, DateTime LastWritten)
    {
        // Keeps the secret out of any log or debugger string made from this value.
        public override string ToString() => $"StoredCredential {{ TargetName = {TargetName} }}";
    }

    /// <summary>
    /// The most recently written generic credential whose target name
    /// satisfies <paramref name="targetMatches"/>, or <c>null</c>. The Win32
    /// filter only matches a prefix, so the (usually short) list is filtered
    /// here; secrets of entries that do not match are never copied out of
    /// the buffer Windows returns.
    /// </summary>
    public static StoredCredential? FindNewest(Func<string, bool> targetMatches)
    {
        if (!CredEnumerate(null, 0, out var count, out var pCredentials))
        {
            var error = Marshal.GetLastWin32Error();
            // Nothing stored at all is not a failure.
            if (error == ErrorNotFound) return null;
            throw new InvalidOperationException($"CredEnumerate failed with Win32 error {error}");
        }

        try
        {
            StoredCredential? newest = null;
            for (var i = 0; i < count; i++)
            {
                var credentialPtr = Marshal.ReadIntPtr(pCredentials, i * IntPtr.Size);
                var credential = Marshal.PtrToStructure<CREDENTIAL>(credentialPtr);
                if (credential.Type != CredTypeGeneric) continue;

                var targetName = credential.TargetName == IntPtr.Zero
                    ? string.Empty
                    : Marshal.PtrToStringUni(credential.TargetName) ?? string.Empty;
                if (!targetMatches(targetName)) continue;

                var lastWritten = FileTimeToDateTime(credential.LastWritten);
                if (newest is not null && lastWritten <= newest.LastWritten) continue;

                var userName = credential.UserName == IntPtr.Zero
                    ? null
                    : Marshal.PtrToStringUni(credential.UserName);

                var blob = Array.Empty<byte>();
                if (credential.CredentialBlobSize > 0 && credential.CredentialBlob != IntPtr.Zero)
                {
                    blob = new byte[credential.CredentialBlobSize];
                    Marshal.Copy(credential.CredentialBlob, blob, 0, blob.Length);
                }

                newest = new StoredCredential(targetName, userName, blob, lastWritten);
            }
            return newest;
        }
        finally
        {
            CredFree(pCredentials);
        }
    }

    private static DateTime FileTimeToDateTime(FILETIME fileTime)
    {
        var high = (long)fileTime.dwHighDateTime << 32;
        var low = (uint)fileTime.dwLowDateTime;
        try
        {
            return DateTime.FromFileTimeUtc(high | low);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.MinValue;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public int dwLowDateTime;
        public int dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("Advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredEnumerate(string? filter, int flags, out int count, out IntPtr pCredentials);

    [DllImport("Advapi32.dll", EntryPoint = "CredFree")]
    private static extern void CredFree(IntPtr credentials);
}
