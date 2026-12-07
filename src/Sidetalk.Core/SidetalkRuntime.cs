using System.Security.Principal;

namespace Sidetalk.Core;

/// <summary>Native boundaries only; policy and lifecycle decisions remain in the controller.</summary>
public interface ISidetalkRuntime
{
    DependencyInfo Kakao();
    DependencyInfo Sandboxie();
    void RequireHost();
    ISidetalkRuntimeSession Open(DependencyInfo sandboxie);
    void VerifyCommandFiles(string startExe, string kakaoExe);
    void PrepareUserProgram(BoxProfile profile, DependencyInfo host) =>
        throw new InvalidOperationException("사용자별 카카오톡 프로그램 파일을 준비할 수 없습니다.");
    // Existing fake runtimes never fall through to native file inspection.
    StaleProgramCopyScan? ReadStaleProgramCopy(BoxProfile profile, DependencyInfo hostKakao) => null;
}

public interface ISidetalkRuntimeSession : IDisposable
{
    RuntimeVerifier.ServiceVerification ServiceIdentity { get; }
    ConfigurationLayers ReadConfiguration(string boxName);
    string FileRoot(string boxName);
    IReadOnlyList<BoxProcess> Processes(BoxProfile profile);
    // Existing fake runtimes never fall through to native image or file inspection.
    IReadOnlyList<KakaoImageEvidence> ReadKakaoImageEvidence(BoxProfile profile, DependencyInfo host, IReadOnlyList<BoxProcess> processes) =>
        AdminRightsObservation.UnavailableImages(processes);
}

public sealed class SidetalkRuntime : ISidetalkRuntime
{
    public DependencyInfo Kakao() => DependencyDetector.Kakao();
    public DependencyInfo Sandboxie() => DependencyDetector.Sandboxie();
    public void RequireHost()
    {
        if (!Environment.Is64BitProcess || !Environment.Is64BitOperatingSystem || Environment.OSVersion.Version.Build < 22000)
            throw new InvalidOperationException("Windows 11 x64가 필요합니다.");
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("일반 권한으로 다시 열어주세요. SIDETALK와 보조 카카오톡은 관리자 권한으로 실행하지 않습니다.");
    }
    public ISidetalkRuntimeSession Open(DependencyInfo sandboxie)
    {
        if (!sandboxie.Available || sandboxie.Path is null)
            throw new InvalidOperationException("Sandboxie Plus 설치와 서명을 확인하세요.");
        var folder = Path.GetDirectoryName(sandboxie.Path)!;
        var service = RuntimeVerifier.RequireInstallation(folder);
        return new Session(new SandboxieApi(folder), service);
    }
    public void VerifyCommandFiles(string startExe, string kakaoExe)
    {
        RuntimeVerifier.RequireComponent(startExe);
        _ = KakaoExecutable.ReadVerifiedIdentity(kakaoExe);
    }

    public void PrepareUserProgram(BoxProfile profile, DependencyInfo host)
    {
        if (!host.Available || !KakaoExecutable.IsUserInstallation(host.Path))
            throw new InvalidDataException(KakaoExecutable.UnsupportedLaunchPath);
        var executable = KakaoProgramCache.Prepare(host.Path!, host.Version);
        if (!string.Equals(executable, KakaoProgramCache.ExecutablePath(host.Version), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(KakaoExecutable.UnsupportedLaunchPath);
        RequireUnshadowedProgram(profile.StoragePath, executable);
    }

    // Check only the cache's program subtree in Sandboxie's all-users and drive layouts.
    // A virtual copy would take precedence over the verified host-side bytes.
    internal static void RequireUnshadowedProgram(string storagePath, string executable)
    {
        var programRoot = Path.GetDirectoryName(Path.GetDirectoryName(executable))!;
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var relative = Path.GetRelativePath(common, programRoot);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InvalidDataException(KakaoExecutable.UnsupportedLaunchPath);
        foreach (var candidate in new[] {
            Path.Combine(storagePath, "user", "all", relative),
            Path.Combine(storagePath, "drive", programRoot[..1], programRoot[3..]) })
        {
            ProfileStore.RejectReparseAncestors(candidate);
            try { _ = File.GetAttributes(candidate); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            throw new InvalidDataException("전용 환경에 실행용 프로그램 폴더의 사본이 있어 파일을 검증할 수 없습니다. 기존 파일을 보존하고 실행을 중단했습니다.");
        }
    }
    // Signature verification reads the whole executable; inspection runs every few seconds.
    private (string Key, ProgramFileIdentity Identity)? programFileCache;
    public StaleProgramCopyScan? ReadStaleProgramCopy(BoxProfile profile, DependencyInfo hostKakao) =>
        StaleProgramCopy.Scan(profile, hostKakao, path =>
        {
            var file = new FileInfo(path);
            var key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
            if (programFileCache is { } cached && cached.Key == key) return cached.Identity;
            var identity = WindowsKakaoImageDiagnostics.ReadIdentity(path);
            programFileCache = (key, identity);
            return identity;
        });
    private sealed class Session(SandboxieApi api, RuntimeVerifier.ServiceVerification service) : ISidetalkRuntimeSession
    {
        public RuntimeVerifier.ServiceVerification ServiceIdentity => service;
        public ConfigurationLayers ReadConfiguration(string boxName) => api.ReadConfiguration(boxName);
        public string FileRoot(string boxName) => api.FileRoot(boxName);
        public IReadOnlyList<BoxProcess> Processes(BoxProfile profile) => api.Processes(profile);
        public IReadOnlyList<KakaoImageEvidence> ReadKakaoImageEvidence(BoxProfile profile, DependencyInfo host, IReadOnlyList<BoxProcess> processes) =>
            WindowsKakaoImageDiagnostics.Read(profile, host, processes, () => api.Processes(profile));
        public void Dispose() => api.Dispose();
    }
}
