using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// The strongest Windows isolation for Python nodes: an AppContainer - the sandbox of Store apps and browser tabs. A
/// process in it has NO network (no capabilities are given) and can open only what is shared with it explicitly:
/// Windows checks every file access against the container's own identity (a SID), not the user's.
/// </summary>
/// <remarks>
/// <para>
/// The price: the Python installation must be readable by that identity, and by default it is not (only "Program
/// Files" is). <see cref="Grant"/> adds ONE read-only entry for VisionNodes' own sandbox identity - not for all apps -
/// to the interpreter's folders; <see cref="Revoke"/> removes it again. Because this changes permissions on the
/// user's disk, the app does it only after asking; until then the worker runs at Low Integrity Level.
/// </para>
/// <para>The worker's temp folder gets full access for the container (it is the app's own folder).</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public static class WindowsAppContainer
{
    public const string ProfileName = "VisionNodes.PythonSandbox";

    private static readonly Lazy<SecurityIdentifier> LazySid = new(CreateOrOpenProfile);

    /// <summary>The sandbox's identity (created on first use, the same on every later start).</summary>
    public static SecurityIdentifier Sid => LazySid.Value;

    /// <summary>The folders the sandbox must be able to read for this interpreter: its installation and its venv.</summary>
    public static IReadOnlyList<string> FoldersOf(PythonInterpreter interpreter)
    {
        List<string> all = new[] { interpreter.BasePrefix, interpreter.Prefix }.Concat(interpreter.ExtraSitePackages)
            .Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p))
            .Select(p => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        // A folder inside another one is covered by inheritance: only the outermost ones get the entry.
        return all.Where(p => !all.Any(o => !string.Equals(o, p, StringComparison.OrdinalIgnoreCase)
                                            && p.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>True when every folder of the interpreter is readable by the sandbox.</summary>
    public static bool IsGranted(PythonInterpreter interpreter) =>
        FoldersOf(interpreter).All(folder => HasRule(folder, FileSystemRights.ReadAndExecute));

    /// <summary>
    /// Some of the interpreter's folders have the sandbox's entry, others do not - typically a new venv of a Python that
    /// was allowed before. Such an interpreter runs in NEITHER sandbox: the AppContainer cannot read the folders without
    /// the entry, and Windows refuses a Low Integrity process every file whose permissions name an AppContainer.
    /// </summary>
    public static bool IsPartlyGranted(PythonInterpreter interpreter) =>
        !IsGranted(interpreter) && FoldersOf(interpreter).Any(folder => HasRule(folder, FileSystemRights.ReadAndExecute));

    /// <summary>Adds the read-only entry for the sandbox to the interpreter's folders (inherited by everything inside).</summary>
    /// <exception cref="UnauthorizedAccessException">The user may not change the permissions of a folder (e.g. installed for all users).</exception>
    public static void Grant(PythonInterpreter interpreter)
    {
        foreach (string folder in FoldersOf(interpreter))
        {
            AddRule(folder, FileSystemRights.ReadAndExecute);
        }
    }

    /// <summary>Removes the sandbox's entries again - the folders are as before <see cref="Grant"/>.</summary>
    public static void Revoke(PythonInterpreter interpreter)
    {
        foreach (string folder in FoldersOf(interpreter))
        {
            var directory = new DirectoryInfo(folder);
            DirectorySecurity security = directory.GetAccessControl(AccessControlSections.Access);
            security.PurgeAccessRules(Sid);
            directory.SetAccessControl(security);
        }
    }

    /// <summary>The worker's own temp folder: everything allowed for the sandbox there.</summary>
    internal static void GrantWorkDirectory(string folder) => AddRule(folder, FileSystemRights.FullControl);

    private static bool HasRule(string folder, FileSystemRights rights) =>
        new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .Any(rule => rule.IdentityReference.Equals(Sid) && rule.AccessControlType == AccessControlType.Allow
                         && (rule.FileSystemRights & rights) == rights);

    private static void AddRule(string folder, FileSystemRights rights)
    {
        var directory = new DirectoryInfo(folder);
        DirectorySecurity security = directory.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(Sid, rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    private static SecurityIdentifier CreateOrOpenProfile()
    {
        int result = CreateAppContainerProfile(ProfileName, "VisionNodes Python sandbox",
            "Runs the code of VisionNodes' Python nodes without network and without access to the user's files.",
            IntPtr.Zero, 0, out IntPtr sid);
        if (result == unchecked((int)0x800700B7)) // HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS): created by an earlier start
        {
            result = DeriveAppContainerSidFromAppContainerName(ProfileName, out sid);
        }
        if (result != 0)
        {
            throw new Win32Exception(result, "The AppContainer profile could not be created.");
        }
        try
        {
            return new SecurityIdentifier(sid);
        }
        finally
        {
            FreeSid(sid);
        }
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateAppContainerProfile(string name, string displayName, string description, IntPtr capabilities,
        int capabilityCount, out IntPtr sid);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    private static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr FreeSid(IntPtr sid);
}
