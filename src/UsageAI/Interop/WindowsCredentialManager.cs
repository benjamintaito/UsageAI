using System.Runtime.InteropServices;

namespace UsageAI.Interop;

/// <summary>
/// Thin wrapper over the Win32 Credential Manager API (Advapi32.dll).
///
/// Go's `keyring` package — what Antigravity uses to store its Google OAuth
/// token — picks the OS-native store on every platform: the login Keychain on
/// macOS, and the Windows Credential Manager here. This only ever reads; it
/// never writes or deletes a credential, matching codenotch's rule of
/// borrowing, not owning, the tools' own sign-ins.
/// </summary>
public static class WindowsCredentialManager
{
    private const int CredTypeGeneric = 1;

    public sealed record StoredCredential(string TargetName, string? UserName, byte[] Blob, DateTime LastWritten);

    /// <summary>
    /// Every generic credential stored for the current user. There is no
    /// substring filter in the Win32 API worth relying on (its wildcard only
    /// matches a prefix), so callers filter the (usually short) list
    /// themselves.
    /// </summary>
    public static IReadOnlyList<StoredCredential> EnumerateGenericCredentials()
    {
        var results = new List<StoredCredential>();

        if (!CredEnumerate(null, 0, out var count, out var pCredentials))
        {
            var error = Marshal.GetLastWin32Error();
            // ERROR_NOT_FOUND (1168): nothing stored at all — not a failure.
            if (error == 1168) return results;
            throw new InvalidOperationException($"CredEnumerate failed with Win32 error {error}");
        }

        try
        {
            for (var i = 0; i < count; i++)
            {
                var credentialPtr = Marshal.ReadIntPtr(pCredentials, i * IntPtr.Size);
                var credential = Marshal.PtrToStructure<CREDENTIAL>(credentialPtr);
                if (credential.Type != CredTypeGeneric) continue;

                var targetName = credential.TargetName == IntPtr.Zero
                    ? string.Empty
                    : Marshal.PtrToStringUni(credential.TargetName) ?? string.Empty;
                var userName = credential.UserName == IntPtr.Zero
                    ? null
                    : Marshal.PtrToStringUni(credential.UserName);

                var blob = Array.Empty<byte>();
                if (credential.CredentialBlobSize > 0 && credential.CredentialBlob != IntPtr.Zero)
                {
                    blob = new byte[credential.CredentialBlobSize];
                    Marshal.Copy(credential.CredentialBlob, blob, 0, credential.CredentialBlobSize);
                }

                var lastWritten = FileTimeToDateTime(credential.LastWritten);
                results.Add(new StoredCredential(targetName, userName, blob, lastWritten));
            }
        }
        finally
        {
            CredFree(pCredentials);
        }

        return results;
    }

    /// <summary>
    /// Finds a credential whose target name contains every one of
    /// <paramref name="targetContains"/> (case-insensitive), newest first.
    /// </summary>
    public static StoredCredential? FindByTargetContaining(params string[] targetContains)
    {
        return EnumerateGenericCredentials()
            .Where(c => targetContains.All(needle =>
                c.TargetName.Contains(needle, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(c => c.LastWritten)
            .FirstOrDefault();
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
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("Advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerate(string? filter, int flags, out int count, out IntPtr pCredentials);

    [DllImport("Advapi32.dll", EntryPoint = "CredFree", SetLastError = true)]
    private static extern void CredFree(IntPtr credentials);
}
