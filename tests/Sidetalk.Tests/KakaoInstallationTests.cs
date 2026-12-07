using Sidetalk.Core;

namespace Sidetalk.Tests;

internal static class KakaoInstallationTests
{
    public static void Run()
    {
        ExactNamesAndPaths();
        DiscoverySelectsModernAndPreservesLegacy();
        UnverifiedModernInstallationBlocksFallback();
        MachineLocationRejectsAliases();
    }

    private static void ExactNamesAndPaths()
    {
        foreach (var name in new[] { "KakaoTalk.exe", "KakaoTalkUI.exe", "kakaotalkui.EXE" })
            Assert.True(KakaoExecutable.IsMainImageName(name), "Known main image was rejected.");
        foreach (var name in new string?[] { null, "", "KakaoTalkUI.exe ", "NotKakaoTalkUI.exe", "KakaoUpdate.exe", @"C:\Apps\KakaoTalkUI.exe" })
            Assert.False(KakaoExecutable.IsMainImageName(name), "A helper, path or lookalike was classified as the main image.");

        var modern = KakaoExecutable.ModernPaths(@"C:\Users\test\AppData\Local", @"C:\Program Files", @"C:\Program Files (x86)");
        Assert.Equal(@"C:\Program Files\Kakao\KakaoTalk\bin\KakaoTalkUI.exe", modern[0]);
        Assert.Equal(@"C:\Program Files (x86)\Kakao\KakaoTalk\bin\KakaoTalkUI.exe", modern[1]);
        Assert.Equal(@"C:\Users\test\AppData\Local\Programs\Kakao\KakaoTalk\bin\KakaoTalkUI.exe", modern[2]);
        foreach (var path in modern) Assert.True(KakaoExecutable.IsSupportedPath(path, modern), "Exact modern installation was rejected.");
        foreach (var path in new[] { @"C:\Users\other\AppData\Local\Programs\Kakao\KakaoTalk\bin\KakaoTalkUI.exe", @"C:\Downloads\KakaoTalkUI.exe", @"C:\Program Files\Kakao\KakaoTalkUI.exe", @"KakaoTalk.exe", @"C:\Apps\KakaoTalkUI.exe" })
            Assert.False(KakaoExecutable.IsSupportedPath(path, modern), "An arbitrary modern path was accepted.");
        Assert.True(KakaoExecutable.IsSupportedPath(@"D:\OfficialLegacy\KakaoTalk.exe", modern), "A legacy machine registry path stopped being supported.");
    }

    private static void DiscoverySelectsModernAndPreservesLegacy()
    {
        var modern = KakaoExecutable.ModernPaths(@"C:\Users\test\AppData\Local", @"C:\Program Files", @"C:\Program Files (x86)");
        const string legacy = @"C:\Program Files (x86)\Kakao\KakaoTalk\KakaoTalk.exe";
        var candidates = modern.Append(legacy).ToArray();
        var verified = new List<string>();
        ProgramFileIdentity Read(string path)
        {
            verified.Add(path);
            return new("26.10.0.492", true);
        }
        var result = DependencyDetector.ClassifyKakao(candidates, _ => true, Read);
        Assert.True(result.Available, "Modern installation was not available.");
        Assert.Equal(modern[0], result.Path);
        Assert.Equal(1, verified.Count);
        Assert.Equal("26.10.0.492", result.Version);

        result = DependencyDetector.ClassifyKakao(candidates, path => path == modern[2], Read);
        Assert.True(result.Available, "Verified per-user installation must remain observable for stop and diagnostics.");
        Assert.Equal(modern[2], result.Path);
        Assert.True(result.Detail.Contains(KakaoExecutable.ModernLocationGuidance, StringComparison.Ordinal), "Per-user location did not explain the execution block.");

        result = DependencyDetector.ClassifyKakao(candidates, path => path == legacy, Read);
        Assert.True(result.Available, "Legacy-only installation was not available.");
        Assert.Equal(legacy, result.Path);

        verified.Clear();
        result = DependencyDetector.ClassifyKakao(candidates, _ => false, Read);
        Assert.False(result.Available, "Missing installation was reported available.");
        Assert.Equal(DependencyCondition.NotInstalled, result.Condition);
        Assert.Equal(0, verified.Count);
    }

    private static void MachineLocationRejectsAliases()
    {
        var modern = KakaoExecutable.ModernPaths(@"C:\Users\test\AppData\Local", @"C:\Program Files", @"C:\Program Files (x86)");
        var machine = modern.Take(2).ToArray();
        Assert.True(KakaoExecutable.IsMachineModernPath(machine[0], machine), "Exact machine install was rejected.");
        Assert.True(KakaoExecutable.IsMachineModernPath(machine[1].ToUpperInvariant(), machine), "Case-insensitive machine install was rejected.");
        foreach (var path in new[]
        {
            modern[2], @"C:\PROGRA~1\Kakao\KakaoTalk\bin\KakaoTalkUI.exe",
            @"C:\Program Files\Kakao\KakaoTalk\bin\..\bin\KakaoTalkUI.exe",
            @"\\?\C:\Program Files\Kakao\KakaoTalk\bin\KakaoTalkUI.exe",
            @"C:/Program Files/Kakao/KakaoTalk/bin/KakaoTalkUI.exe",
            @"C:\Program Files\Kakao\KakaoTalk\bin\KakaoTalkUI.exe:stream", "KakaoTalkUI.exe"
        })
            Assert.False(KakaoExecutable.IsMachineModernPath(path, machine), "Noncanonical or user install was permitted for execution.");
    }

    private static void UnverifiedModernInstallationBlocksFallback()
    {
        var candidates = new[] { @"C:\Users\test\AppData\Local\Programs\Kakao\KakaoTalk\bin\KakaoTalkUI.exe", @"C:\Program Files\Kakao\KakaoTalk\KakaoTalk.exe" };
        foreach (var reject in new Func<string, ProgramFileIdentity>[]
        {
            _ => new("26.10.0.492", false),
            _ => throw new InvalidDataException("physical path changed"),
            _ => throw new InvalidDataException("reparse point")
        })
        {
            var reads = 0;
            var result = DependencyDetector.ClassifyKakao(candidates, _ => true, path => { reads++; return reject(path); });
            Assert.False(result.Available, "Unverified modern installation was accepted.");
            Assert.Equal(candidates[0], result.Path);
            Assert.Equal(DependencyCondition.SignatureInvalid, result.Condition);
            Assert.Equal(1, reads);
        }
    }
}
