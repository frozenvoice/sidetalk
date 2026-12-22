using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Sidetalk.Core;

/// <summary>Public program bytes in a user-owned location visible under the existing box policy.</summary>
internal static class KakaoProgramCache
{
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);
    private const FileSystemRights ReadOnly = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
    private const FileSystemRights Control = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SIDETALK-KakaoRuntime-" + ProfileStore.CurrentSid());

    public static string ExecutablePath(string version)
    {
        var manifest = KakaoProgramPayload.ForVersion(version)
            ?? throw new InvalidDataException("현재 카카오톡 버전의 프로그램 파일 목록을 검토하지 않았습니다.");
        return Path.Combine(Root, manifest.Fingerprint, "bin", KakaoExecutable.ModernName);
    }

    public static string Prepare(string sourceExecutable, string version)
    {
        var manifest = KakaoProgramPayload.ForVersion(version)
            ?? throw new InvalidDataException("현재 카카오톡 버전의 프로그램 파일 목록을 검토하지 않았습니다.");
        if (!string.Equals(KakaoExecutable.ReadVerifiedIdentity(sourceExecutable).Version, version, StringComparison.Ordinal))
            throw new InvalidDataException("프로그램 준비 중 공식 카카오톡 버전이 바뀌었습니다.");
        var source = Path.GetDirectoryName(Path.GetDirectoryName(sourceExecutable))
            ?? throw new InvalidDataException("공식 카카오톡 프로그램 폴더를 확인하지 못했습니다.");
        RequireSafeParent(Root);
        return Ensure(Root, manifest.Fingerprint,
            destination => KakaoProgramPayload.Stage(source, destination, manifest),
            destination => KakaoProgramPayload.Verify(destination, manifest, rejectExtraFiles: true),
            verifySource: () => KakaoProgramPayload.Verify(source, manifest));
    }

    internal static string Ensure(string root, string fingerprint, Action<string> populate, Action<string> verify,
        Action? verifySource = null)
    {
        if (fingerprint.Length != 64 || fingerprint.Any(character => !char.IsAsciiHexDigit(character)))
            throw new InvalidDataException("프로그램 파일 목록 식별자가 올바르지 않습니다.");
        ProfileStore.RejectReparseAncestors(root);
        CreatePrivateDirectory(root);
        RequirePrivateDirectory(root);
        var lockPath = Path.Combine(root, "cache.lock");
        ProfileStore.RejectReparseAncestors(lockPath);
        using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var destination = Path.Combine(root, fingerprint);
        if (Directory.Exists(destination))
        {
            verifySource?.Invoke();
            RequirePrivateTree(destination);
            verify(destination);
            return Path.Combine(destination, "bin", KakaoExecutable.ModernName);
        }
        if (File.Exists(destination)) throw new InvalidDataException("프로그램 보관 경로에 다른 파일이 있습니다.");
        var staging = Path.Combine(root, ".preparing-" + fingerprint);
        if (Directory.Exists(staging))
        {
            // A completed but unpublished stage can safely resume. A partial or
            // unfamiliar stage blocks retries without accumulating new directories.
            verifySource?.Invoke();
            RequirePrivateTree(staging);
            verify(staging);
        }
        else
        {
            // A partial stage is preserved and blocks later retries, so refuse an
            // already unusable source before creating one.
            verifySource?.Invoke();
            CreatePrivateDirectory(staging);
            populate(staging);
        }
        RequirePrivateTree(staging);
        Directory.Move(staging, destination);
        RequirePrivateTree(destination);
        verify(destination);
        return Path.Combine(destination, "bin", KakaoExecutable.ModernName);
    }

    private static void RequireSafeParent(string root)
    {
        var currentSid = ProfileStore.CurrentSid();
        ProfileStore.RejectReparseAncestors(root);
        for (var parent = Path.GetDirectoryName(root); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            var security = new DirectoryInfo(parent).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            var owner = Owner(security);
            if (!IsTrusted(owner, currentSid)) throw new InvalidDataException("프로그램 보관 위치의 상위 폴더 소유자를 확인하지 못했습니다.");
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow &&
                    (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                    !IsTrusted((SecurityIdentifier)rule.IdentityReference, currentSid) && (rule.FileSystemRights & Control) != 0)
                    throw new InvalidDataException("다른 사용자가 프로그램 보관 위치의 상위 폴더를 바꿀 수 있습니다.");
        }
    }

    private static bool IsTrusted(SecurityIdentifier identity, string currentSid) =>
        identity.Value == currentSid || identity == SystemSid || identity == AdministratorsSid ||
        identity.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // Windows TrustedInstaller

    private static void CreatePrivateDirectory(string path)
    {
        var owner = new SecurityIdentifier(ProfileStore.CurrentSid());
        var security = new DirectorySecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var identity in new[] { owner, SystemSid, AdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(identity, FileSystemRights.FullControl, inheritance,
                PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(UsersSid, ReadOnly, inheritance,
            PropagationFlags.None, AccessControlType.Allow));
        var descriptor = security.GetSecurityDescriptorBinaryForm();
        var descriptorPointer = Marshal.AllocHGlobal(descriptor.Length);
        try
        {
            Marshal.Copy(descriptor, 0, descriptorPointer, descriptor.Length);
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptorPointer };
            if (!CreateDirectory(path, ref attributes))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 183) throw new IOException("프로그램 보관 폴더를 만들지 못했습니다.", new Win32Exception(error));
            }
        }
        finally { Marshal.FreeHGlobal(descriptorPointer); }
    }

    private static void RequirePrivateDirectory(string path, string? currentSid = null)
    {
        ProfileStore.RejectReparseAncestors(path);
        var directory = new DirectoryInfo(path);
        if (!directory.Exists) throw new InvalidDataException("검증된 프로그램 보관 폴더가 없습니다.");
        RequirePrivateSecurity(directory.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access),
            protectedRoot: true, currentSid ?? ProfileStore.CurrentSid());
    }

    private static void RequirePrivateTree(string root)
    {
        var currentSid = ProfileStore.CurrentSid();
        RequirePrivateDirectory(root, currentSid);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
            foreach (var entry in pending.Pop().EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("프로그램 보관 폴더에 연결 경로가 있습니다.");
                if (entry is DirectoryInfo directory)
                {
                    RequirePrivateSecurity(directory.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access), protectedRoot: false, currentSid);
                    pending.Push(directory);
                }
                else if (entry is FileInfo file)
                    RequirePrivateSecurity(file.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access), protectedRoot: false, currentSid);
            }
    }

    private static void RequirePrivateSecurity(FileSystemSecurity security, bool protectedRoot, string currentSid)
    {
        if (Owner(security).Value != currentSid ||
            protectedRoot && !security.AreAccessRulesProtected)
            throw new InvalidDataException("프로그램 보관 폴더의 사용자 소유권 또는 상속 보호를 확인하지 못했습니다.");
        var ownerFullControl = false;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow)
                throw new InvalidDataException("프로그램 보관 폴더에 검토되지 않은 접근 거부 규칙이 있습니다.");
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (sid.Value == currentSid &&
                (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                ownerFullControl = true;
            if (!IsTrusted(sid, currentSid) && (sid != UsersSid || (rule.FileSystemRights & ~ReadOnly) != 0))
                throw new InvalidDataException("다른 사용자가 프로그램 보관 파일을 변경할 수 있습니다.");
        }
        if (!ownerFullControl) throw new InvalidDataException("프로그램 보관 파일의 사용자 접근 권한을 확인하지 못했습니다.");
    }

    private static SecurityIdentifier Owner(FileSystemSecurity security) =>
        security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier
        ?? throw new InvalidDataException("프로그램 보관 폴더 소유자를 확인하지 못했습니다.");

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool Inherit;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, ref SecurityAttributes attributes);
}
