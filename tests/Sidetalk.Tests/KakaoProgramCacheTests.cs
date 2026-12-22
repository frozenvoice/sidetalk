using System.Security.AccessControl;
using System.Security.Principal;
using Sidetalk.Core;

namespace Sidetalk.Tests;

internal static class KakaoProgramCacheTests
{
    public static void Run()
    {
        PublishAndReuseVerifiedBytes();
        RefuseChangedPublishedFiles();
        RefuseForeignWritableRoot();
        RetainFailedStageAndResumeCompleteStage();
        RefuseUnverifiedSourceBeforeStaging();
        RejectInvalidFingerprints();
    }

    private static void PublishAndReuseVerifiedBytes()
    {
        var root = Path.Combine(TestContext.CreateRunDirectory("program-cache-publish"), "cache");
        var populateCount = 0;
        var verifyCount = 0;
        void Populate(string stage) { populateCount++; WriteProgram(stage); }
        void Verify(string path) { verifyCount++; VerifyProgram(path); }
        var first = KakaoProgramCache.Ensure(root, Fingerprint, Populate, Verify);
        Assert.Equal(Path.Combine(root, Fingerprint, "bin", KakaoExecutable.ModernName), first);
        Assert.True(File.Exists(first));
        var original = File.ReadAllBytes(first);
        Assert.Equal(first, KakaoProgramCache.Ensure(root, Fingerprint, Populate, Verify));
        Assert.Equal(1, populateCount);
        Assert.Equal(2, verifyCount);
        Assert.SequenceEqual(original, File.ReadAllBytes(first));
        Assert.Throws<InvalidDataException>(() => KakaoProgramCache.Ensure(root, Fingerprint, Populate, Verify,
            verifySource: () => throw new InvalidDataException("synthetic installed DLL drift")));
        Assert.SequenceEqual(original, File.ReadAllBytes(first));
        Assert.False(Directory.EnumerateDirectories(root).Any(path => Path.GetFileName(path).StartsWith(".preparing-", StringComparison.Ordinal)));
    }

    private static void RefuseChangedPublishedFiles()
    {
        var root = Path.Combine(TestContext.CreateRunDirectory("program-cache-changed"), "cache");
        var executable = KakaoProgramCache.Ensure(root, Fingerprint, WriteProgram, VerifyProgram);
        File.WriteAllText(executable, "changed existing executable");
        Assert.Throws<InvalidDataException>(() => KakaoProgramCache.Ensure(root, Fingerprint, _ => throw new InvalidOperationException("Must not repopulate an existing cache"), VerifyProgram));
        Assert.Equal("changed existing executable", File.ReadAllText(executable));
        File.WriteAllText(executable, "reviewed program bytes");
        var extra = Path.Combine(Path.GetDirectoryName(executable)!, "unreviewed.dll");
        File.WriteAllText(extra, "must be preserved and refused");
        Assert.Throws<InvalidDataException>(() => KakaoProgramCache.Ensure(root, Fingerprint, WriteProgram, VerifyProgram));
        Assert.True(File.Exists(extra));
    }

    private static void RefuseForeignWritableRoot()
    {
        var root = Path.Combine(TestContext.CreateRunDirectory("program-cache-acl"), "cache");
        _ = KakaoProgramCache.Ensure(root, Fingerprint, WriteProgram, VerifyProgram);
        var directory = new DirectoryInfo(root);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.WriteData, AccessControlType.Allow));
        directory.SetAccessControl(security);
        Assert.Throws<InvalidDataException>(() => KakaoProgramCache.Ensure(root, Fingerprint, WriteProgram, VerifyProgram));
        Assert.True(directory.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Any(rule => rule.IdentityReference.Value == "S-1-1-0"));
    }

    private static void RetainFailedStageAndResumeCompleteStage()
    {
        var root = Path.Combine(TestContext.CreateRunDirectory("program-cache-interrupted"), "cache");
        Assert.Throws<IOException>(() => KakaoProgramCache.Ensure(root, Fingerprint, stage =>
        {
            File.WriteAllText(Path.Combine(stage, "partial"), "interrupted program staging");
            throw new IOException("synthetic interruption");
        }, VerifyProgram));
        var interrupted = Directory.GetDirectories(root).Single();
        Assert.False(Directory.Exists(Path.Combine(root, Fingerprint)));
        Assert.Throws<IOException>(() => KakaoProgramCache.Ensure(root, Fingerprint, WriteProgram, VerifyProgram));
        Assert.Equal("interrupted program staging", File.ReadAllText(Path.Combine(interrupted, "partial")));
        Assert.Equal(1, Directory.GetDirectories(root).Length);

        var completeRoot = Path.Combine(TestContext.CreateRunDirectory("program-cache-complete-stage"), "cache");
        Assert.Throws<IOException>(() => KakaoProgramCache.Ensure(completeRoot, Fingerprint, stage =>
        {
            WriteProgram(stage);
            throw new IOException("synthetic interruption after copying");
        }, VerifyProgram));
        var resumed = KakaoProgramCache.Ensure(completeRoot, Fingerprint,
            _ => throw new InvalidOperationException("A complete stage should be resumed"), VerifyProgram);
        Assert.True(File.Exists(resumed));
        Assert.Equal(1, Directory.GetDirectories(completeRoot).Length);
    }

    private static void RefuseUnverifiedSourceBeforeStaging()
    {
        // Partial stages are preserved and block retries, so a source that is already
        // known to be unusable must be refused before one is created.
        var root = Path.Combine(TestContext.CreateRunDirectory("program-cache-source"), "cache");
        var populateCount = 0;
        Assert.Throws<InvalidDataException>(() => KakaoProgramCache.Ensure(root, Fingerprint,
            stage =>
            {
                populateCount++;
                File.WriteAllText(Path.Combine(stage, "partial"), "copied before the bad source file");
                throw new InvalidDataException("synthetic source mismatch while copying");
            }, VerifyProgram, verifySource: () => throw new InvalidDataException("synthetic installed DLL drift")));
        Assert.Equal(0, populateCount);
        Assert.Equal(0, Directory.GetDirectories(root).Length);

        var executable = KakaoProgramCache.Ensure(root, Fingerprint, WriteProgram, VerifyProgram, verifySource: () => { });
        Assert.True(File.Exists(executable));
    }

    private static void RejectInvalidFingerprints()
    {
        var root = Path.Combine(TestContext.CreateRunDirectory("program-cache-path"), "cache");
        foreach (var fingerprint in new[] { "", "..", new string('g', 64), new string('a', 63), "..\\" + new string('a', 61) })
            Assert.Throws<InvalidDataException>(() => KakaoProgramCache.Ensure(root, fingerprint, WriteProgram, VerifyProgram));
        Assert.False(Directory.Exists(root));
    }

    private const string Fingerprint = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static void WriteProgram(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.WriteAllText(Path.Combine(root, "bin", KakaoExecutable.ModernName), "reviewed program bytes");
    }

    private static void VerifyProgram(string root)
    {
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        if (files.Length != 1 || File.ReadAllText(Path.Combine(root, "bin", KakaoExecutable.ModernName)) != "reviewed program bytes")
            throw new InvalidDataException("Synthetic program bytes changed");
    }
}
