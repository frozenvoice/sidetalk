namespace Sidetalk.Core;

/// <summary>Exact main-image names shared by discovery, commands and process classification.</summary>
public static class KakaoExecutable
{
    public const string LegacyName = "KakaoTalk.exe";
    public const string ModernName = "KakaoTalkUI.exe";
    public const string UserInstallGuidance = "실행하면 공식 설치본과 일치하는 프로그램 파일만 별도 폴더에 준비합니다. 보조 계정은 기존 전용 환경과 저장 공간을 그대로 사용합니다.";
    internal const string UnsupportedLaunchPath = "확인된 카카오톡 실행 경로가 아닙니다.";

    public static bool IsMainImageName(string? name) =>
        string.Equals(name, LegacyName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, ModernName, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> ModernPaths(string local, string programFiles, string programFilesX86) =>
        new[] { programFiles, programFilesX86, Path.Combine(local, "Programs") }
            .Select(root => Path.Combine(root, "Kakao", "KakaoTalk", "bin", ModernName))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static bool IsUserInstallation(string? path) =>
        string.Equals(Path.GetFileName(path), ModernName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(path, Path.Combine(HostProfileContext.LocalApplicationData(), "Programs", "Kakao", "KakaoTalk", "bin", ModernName), StringComparison.OrdinalIgnoreCase);

    internal static bool IsSupportedPath(string path, IReadOnlyList<string> modernPaths)
    {
        if (!IsCanonicalLocalPath(path)) return false;
        var name = Path.GetFileName(path);
        if (name.Equals(LegacyName, StringComparison.OrdinalIgnoreCase)) return true;
        return name.Equals(ModernName, StringComparison.OrdinalIgnoreCase) && modernPaths.Contains(path, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsMachineModernPath(string path)
    {
        var machinePaths = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        }.Select(root => Path.Combine(root, "Kakao", "KakaoTalk", "bin", ModernName)).ToArray();
        if (!IsMachineModernPath(path, machinePaths)) return false;
        try { ProfileStore.RejectReparseAncestors(path); return true; }
        catch (InvalidDataException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool IsMachineModernPath(string path, IReadOnlyList<string> machinePaths) =>
        IsCanonicalLocalPath(path) && machinePaths.Any(candidate => candidate.Equals(path, StringComparison.OrdinalIgnoreCase));

    private static bool IsCanonicalLocalPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        path.IndexOfAny(['\r', '\n', '\0', '"', '/']) < 0 &&
        Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase);

    internal static ProgramFileIdentity ReadVerifiedIdentity(string path)
    {
        var modernPaths = ModernPaths(HostProfileContext.LocalApplicationData(),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        if (!IsSupportedPath(path, modernPaths))
            throw new InvalidDataException("지원하는 공식 카카오톡 설치 경로가 아닙니다.");
        ProfileStore.RejectReparseAncestors(path);
        var identity = WindowsKakaoImageDiagnostics.ReadIdentity(path);
        if (!identity.PublisherVerified)
            throw new InvalidDataException("공식 카카오톡의 실제 파일 위치와 배포자 서명을 검증하지 못했습니다.");
        return identity;
    }
}
