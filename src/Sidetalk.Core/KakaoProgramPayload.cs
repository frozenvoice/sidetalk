using System.Security.Cryptography;
using System.Text.Json;

namespace Sidetalk.Core;

internal sealed record KakaoPayloadFile(string Path, long Length, string Sha256);

internal sealed record KakaoPayloadManifest(string Version, string InstallerSha256,
    IReadOnlyList<KakaoPayloadFile> Files, string Fingerprint);

/// <summary>Only the reviewed program bytes from the Kakao-signed installer may enter the runtime cache.</summary>
internal static class KakaoProgramPayload
{
    private static readonly Lazy<KakaoPayloadManifest> Reviewed = new(LoadReviewed);

    public static KakaoPayloadManifest? ForVersion(string version) =>
        version == "26.10.0.492" ? Reviewed.Value : null;

    // Inspecting the host reads only these exact program paths. Account folders,
    // updater state and unrelated files are neither enumerated nor copied.
    public static void Verify(string sourceRoot, KakaoPayloadManifest manifest, bool rejectExtraFiles = false)
    {
        ValidateManifest(manifest);
        var root = RequireRoot(sourceRoot);
        foreach (var file in manifest.Files)
        {
            using var source = OpenStable(Path.Combine(root, file.Path));
            RequireHash(source, file);
        }
        if (rejectExtraFiles) RequireExactFiles(root, manifest);
    }

    /// <summary>Populates only a fresh or empty caller-owned directory. Partial results remain for the caller to preserve.</summary>
    public static void Stage(string sourceRoot, string destination, KakaoPayloadManifest manifest)
    {
        ValidateManifest(manifest);
        var root = RequireRoot(sourceRoot);
        var target = RequireRoot(destination);
        if (target.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("프로그램 준비 경로가 설치 원본과 겹칩니다.");
        Directory.CreateDirectory(target);
        ProfileStore.RejectReparseAncestors(target);
        if (Directory.EnumerateFileSystemEntries(target).Any())
            throw new InvalidDataException("프로그램 준비 폴더가 비어 있지 않습니다. 기존 파일을 덮어쓰지 않습니다.");

        foreach (var file in manifest.Files)
        {
            using var source = OpenStable(Path.Combine(root, file.Path));
            RequireHash(source, file);
            source.Position = 0;
            var path = Path.Combine(target, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ProfileStore.RejectReparseAncestors(path);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            WindowsEvidenceFile.RequireActualPath(output.SafeFileHandle, path);
            source.CopyTo(output);
            output.Flush(flushToDisk: true);
            output.Position = 0;
            RequireHash(output, file);
        }
        RequireExactFiles(target, manifest);
    }

    private static KakaoPayloadManifest LoadReviewed()
    {
        using var stream = typeof(KakaoProgramPayload).Assembly.GetManifestResourceStream(
            "Sidetalk.Core.KakaoProgramPayload.26.10.0.492.json")
            ?? throw new InvalidDataException("검토된 카카오톡 프로그램 목록이 없습니다.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var data = bytes.ToArray();
        var document = JsonSerializer.Deserialize<ManifestDocument>(data)
            ?? throw new InvalidDataException("카카오톡 프로그램 목록을 읽을 수 없습니다.");
        var manifest = new KakaoPayloadManifest(document.Version, document.InstallerSha256,
            Array.AsReadOnly(document.Files), Convert.ToHexString(SHA256.HashData(data)));
        ValidateManifest(manifest);
        return manifest;
    }

    private static void ValidateManifest(KakaoPayloadManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Files.Count == 0 || manifest.Files.Count > 1000 || !IsHash(manifest.InstallerSha256) ||
            !IsHash(manifest.Fingerprint) || !Version.TryParse(manifest.Version, out _))
            throw new InvalidDataException("카카오톡 프로그램 목록의 형식이 올바르지 않습니다.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            var parts = file.Path.Split('\\');
            var programPath = file.Path == "version.info" ||
                (parts.Length > 1 && parts[0] is "bin" or "Qt6" or "translations");
            if (!programPath || parts.Any(part => string.IsNullOrEmpty(part) || part is "." or ".." ||
                    part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                !paths.Add(file.Path) || file.Length < 0 || file.Length > 512L * 1024 * 1024 || !IsHash(file.Sha256))
                throw new InvalidDataException("카카오톡 프로그램 목록에 허용되지 않은 파일 경로가 있습니다.");
        }
        if (!paths.Contains(@"bin\KakaoTalkUI.exe"))
            throw new InvalidDataException("카카오톡 프로그램 목록에 본체 파일이 없습니다.");
    }

    private static bool IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    private static string RequireRoot(string root)
    {
        if (root.Length <= 3 || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetFullPath(root).Equals(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("프로그램 파일의 실제 로컬 경로가 필요합니다.");
        ProfileStore.RejectReparseAncestors(root);
        return root.TrimEnd(Path.DirectorySeparatorChar);
    }

    private static FileStream OpenStable(string path)
    {
        ProfileStore.RejectReparseAncestors(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            WindowsEvidenceFile.RequireActualPath(file.SafeFileHandle, path);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static void RequireHash(FileStream source, KakaoPayloadFile expected)
    {
        if (source.Length != expected.Length ||
            !Convert.ToHexString(SHA256.HashData(source)).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("공식 설치 프로그램과 다른 프로그램 파일입니다: " + expected.Path);
    }

    private static void RequireExactFiles(string root, KakaoPayloadManifest manifest)
    {
        var expected = manifest.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
            for (var directory = Path.GetDirectoryName(file.Path); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
                directories.Add(directory);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("프로그램 준비 폴더에 연결된 파일 또는 폴더가 있습니다.");
                var relative = Path.GetRelativePath(root, path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!directories.Remove(relative))
                        throw new InvalidDataException("프로그램 준비 폴더에 검토되지 않은 폴더가 있습니다.");
                    pending.Push(path);
                }
                else if (!expected.Remove(relative))
                    throw new InvalidDataException("프로그램 준비 폴더에 검토되지 않은 파일이 있습니다.");
            }
        }
        if (expected.Count != 0) throw new InvalidDataException("프로그램 준비 폴더의 파일이 누락되었습니다.");
    }

    private sealed record ManifestDocument(string Version, string InstallerSha256, KakaoPayloadFile[] Files);
}
