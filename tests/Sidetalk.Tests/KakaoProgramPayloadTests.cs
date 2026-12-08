using System.Diagnostics;
using System.Security.Cryptography;
using Sidetalk.Core;

namespace Sidetalk.Tests;

internal static class KakaoProgramPayloadTests
{
    public static void Run()
    {
        var reviewed = KakaoProgramPayload.ForVersion("26.10.0.492");
        Assert.True(reviewed is not null && reviewed.Files.Count == 335);
        Assert.True(KakaoProgramPayload.ForVersion("26.10.0.493") is null);
        Assert.True(reviewed!.Files.Any(file => file.Path == @"bin\KakaoTalkUI.exe"));
        Assert.False(reviewed.Files.Any(file => file.Path.Contains("uninstall", StringComparison.OrdinalIgnoreCase)));

        var root = TestContext.CreateRunDirectory("kakao-program-payload");
        var source = Path.Combine(root, "installed");
        Directory.CreateDirectory(Path.Combine(source, "bin"));
        File.WriteAllText(Path.Combine(source, "bin", "KakaoTalkUI.exe"), "synthetic official main");
        File.WriteAllText(Path.Combine(source, "bin", "library.dll"), "synthetic official library");
        var files = new[] { @"bin\KakaoTalkUI.exe", @"bin\library.dll" }.Select(path =>
        {
            var fullPath = Path.Combine(source, path);
            return new KakaoPayloadFile(path, new FileInfo(fullPath).Length,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath))));
        }).ToArray();
        var manifest = new KakaoPayloadManifest("26.10.0.492", new string('A', 64), Array.AsReadOnly(files), new string('B', 64));
        var accountPath = Path.Combine(source, "users", "synthetic-account.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(accountPath)!);
        File.WriteAllText(accountPath, "existing account data");
        File.WriteAllText(Path.Combine(source, "uninstall.exe"), "uninstaller must not be copied");
        using (var account = new FileStream(accountPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var target = Path.Combine(root, "cache");
            Directory.CreateDirectory(target);
            KakaoProgramPayload.Stage(source, target, manifest);
            Assert.Equal(2, Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);
            KakaoProgramPayload.Verify(target, manifest, rejectExtraFiles: true);
            Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Stage(source, target, manifest));
            var extraDirectory = Path.Combine(target, "unreviewed-folder");
            Directory.CreateDirectory(extraDirectory);
            Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Verify(target, manifest, rejectExtraFiles: true));
            Directory.Delete(extraDirectory);
            File.WriteAllText(Path.Combine(target, "extra.dll"), "unreviewed executable content");
            Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Verify(target, manifest, rejectExtraFiles: true));
        }
        Assert.Equal("existing account data", File.ReadAllText(accountPath));

        var library = Path.Combine(source, "bin", "library.dll");
        File.WriteAllText(library, "tampered official library");
        Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Verify(source, manifest));
        Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Stage(source, Path.Combine(root, "changed-cache"), manifest));

        foreach (var path in new[] { @"bin\..\users\account.dat", @"bin\KakaoTalkUI.exe:stream", @"bin\library.dll ", @"users\account.dat", @"bin\folder.\evil.dll" })
        {
            var bad = manifest with { Files = [files[0], files[1] with { Path = path }] };
            Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Verify(source, bad));
        }
        var duplicate = manifest with { Files = [files[0], files[0] with { Path = @"BIN\KAKAOTALKUI.EXE" }] };
        Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Verify(source, duplicate));

        var link = Path.Combine(root, "linked-installation");
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{source}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        try { Assert.Throws<InvalidDataException>(() => KakaoProgramPayload.Verify(link, manifest)); }
        finally { Directory.Delete(link); }
    }
}
