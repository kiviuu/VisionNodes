using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// Windows' own isolation for the worker. Low Integrity Level: a copy of the app's token marked "low" - Windows then
/// refuses the process every write to objects of normal ("medium") integrity: the user's files, folders and registry.
/// Only folders labelled "low" (the worker's own temp folder) can be written.
/// </summary>
/// <remarks>
/// This is the mechanism browsers used for their "protected mode": it needs no administrator rights and changes
/// nothing in the system. It does NOT stop reading files or using the network - the AppContainer does, when the user
/// allows it (see <see cref="WindowsAppContainer"/>); until then the audit hook covers those.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class WindowsSandbox
{
    private const string LowIntegritySid = "S-1-16-4096";

    /// <summary>A primary token like the app's, with Low Integrity Level - for CreateProcessAsUser.</summary>
    public static SafeAccessTokenHandle CreateLowIntegrityToken()
    {
        Check(OpenProcessToken(GetCurrentProcess(), TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT,
            out SafeAccessTokenHandle own), "OpenProcessToken");
        using (own)
        {
            Check(DuplicateTokenEx(own, TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT,
                IntPtr.Zero, SecurityImpersonation, TokenPrimary, out SafeAccessTokenHandle low), "DuplicateTokenEx");
            IntPtr sid = IntPtr.Zero, label = IntPtr.Zero;
            try
            {
                Check(ConvertStringSidToSidW(LowIntegritySid, out sid), "ConvertStringSidToSid");
                int size = Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + GetLengthSid(sid);
                label = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(new TOKEN_MANDATORY_LABEL { Sid = sid, Attributes = SE_GROUP_INTEGRITY }, label, false);
                Check(SetTokenInformation(low, TokenIntegrityLevel, label, size), "SetTokenInformation");
                return low;
            }
            catch
            {
                low.Dispose();
                throw;
            }
            finally
            {
                Marshal.FreeHGlobal(label);
                LocalFree(sid);
            }
        }
    }

    /// <summary>Labels a folder (and what is created in it) "low", so a low-integrity process may write there.</summary>
    public static void LabelLowIntegrity(string folder)
    {
        // SDDL: a mandatory label ACE (ML), inherited by files and folders (OICI), "no write up" (NW), low (LW).
        Check(ConvertStringSecurityDescriptorToSecurityDescriptorW("S:(ML;OICI;NW;;;LW)", 1, out IntPtr descriptor, IntPtr.Zero),
            "ConvertStringSecurityDescriptorToSecurityDescriptor");
        try
        {
            Check(GetSecurityDescriptorSacl(descriptor, out bool present, out IntPtr sacl, out _) && present, "GetSecurityDescriptorSacl");
            int error = SetNamedSecurityInfoW(folder, SE_FILE_OBJECT, LABEL_SECURITY_INFORMATION, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
            if (error != 0)
            {
                throw new Win32Exception(error, "SetNamedSecurityInfo (low integrity label) failed.");
            }
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"{what} failed.");
        }
    }

    private const uint TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008, TOKEN_ASSIGN_PRIMARY = 0x0001, TOKEN_ADJUST_DEFAULT = 0x0080;
    private const int SecurityImpersonation = 2, TokenPrimary = 1, TokenIntegrityLevel = 25;
    private const uint SE_GROUP_INTEGRITY = 0x00000020;
    private const int SE_FILE_OBJECT = 1;
    private const uint LABEL_SECURITY_INFORMATION = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_MANDATORY_LABEL
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, IntPtr attributes, int level, int type,
        out SafeAccessTokenHandle duplicate);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSidToSidW(string sid, out IntPtr result);

    [DllImport("advapi32.dll")]
    private static extern int GetLengthSid(IntPtr sid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int informationClass, IntPtr information, int length);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision, out IntPtr descriptor,
        IntPtr size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorSacl(IntPtr descriptor, out bool present, out IntPtr sacl, out bool defaulted);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetNamedSecurityInfoW(string name, int type, uint information, IntPtr owner, IntPtr group, IntPtr dacl,
        IntPtr sacl);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
