using Sidetalk.Core;

namespace Sidetalk.Tests;

internal static class ModernKakaoProcessTests
{
    public static void Run()
    {
        var profile = new BoxProfile(1, "SideTalk_0123456789abcdef0123456", new string('a', 32), "S-1-5-21-synthetic",
            @"C:\Synthetic-SIDETALK\Boxes\SideTalk_0123456789abcdef0123456");
        foreach (var name in new[] { "KakaoTalk.exe", "KakaoTalkUI.exe", "kakaotalkui.EXE" })
        {
            var executable = name.Equals(KakaoExecutable.LegacyName, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(@"C:\Synthetic-Kakao", name)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kakao", "KakaoTalk", "bin", name);
            var command = SandboxieCommands.Launch(@"C:\Synthetic-Sandboxie\Start.exe", profile.BoxName, executable);
            Assert.SequenceEqual(new[] { "/silent", "/box:" + profile.BoxName, executable }, command.ArgumentList);
            Assert.Equal(Path.GetDirectoryName(executable), command.WorkingDirectory);
            Assert.False(command.UseShellExecute);
            var main = new BoxProcess(1001, name, profile.UserSid, 1);
            var helper = main with { Id = 1002, ImageName = "CrashReporter.exe" };
            foreach (var processes in new BoxProcess[][] { [main], [main, helper] })
            {
                var observations = AdminRightsObservation.FromProcesses(profile, processes);
                var state = new AdminRightsObservation(["n"], ["n"], AdminRightsCondition.Disabled, true,
                    processes.Select(process => process.Id).ToArray(), null, []) { BoxProcesses = observations };
                Assert.Equal(BoxProcessState.KakaoRunning, state.ProcessState);
                Assert.Equal(1, state.KakaoProcessCount);
                Assert.Throws<InvalidOperationException>(() => ResidualBoxRecoverySafety.RequireProcesses(profile, processes, true));
                Assert.Equal(1, AdminRightsObservation.UnavailableImages(processes).Count);

                using var launch = new CommandLifecycle();
                launch.Begin(SidetalkCommandAction.Launch, new ExitedHandle());
                var launched = launch.InspectProcesses(() => processes).State;
                Assert.Equal(CommandLifecycleOutcome.LaunchObserved, launched.Outcome);
                Assert.True(launched.HasKakao);
                Assert.False(launched.IsPending);
                Assert.False(launched.Message.Contains("로그인 성공", StringComparison.Ordinal));

                using var stop = new CommandLifecycle();
                stop.Begin(SidetalkCommandAction.Stop, new ExitedHandle());
                Assert.Equal(CommandLifecycleOutcome.StopResidual, stop.InspectProcesses(() => processes).State.Outcome);
                stop.Begin(SidetalkCommandAction.Stop, new ExitedHandle());
                Assert.Equal(CommandLifecycleOutcome.StopSucceeded, stop.InspectProcesses(() => []).State.Outcome);
            }

            Assert.Throws<InvalidDataException>(() => ResidualBoxRecoverySafety.RequireProcesses(profile,
                [main with { UserSid = "foreign" }], true));
            Assert.Throws<InvalidDataException>(() => ResidualBoxRecoverySafety.RequireProcesses(profile, [main, main], true));
            Assert.True(WindowsKakaoImageDiagnostics.IsExactBoxExecutable(Path.Combine(profile.StoragePath, "program", name), profile.StoragePath));
            Assert.False(WindowsKakaoImageDiagnostics.IsExactBoxExecutable(executable, profile.StoragePath));
        }

        foreach (var name in new[] { "KakaoTalkUI.exe.bak", "OtherKakaoTalkUI.exe", "KakaoTalkUI-helper.exe", "CrashReporter.exe" })
        {
            Assert.False(KakaoExecutable.IsMainImageName(name));
            Assert.Throws<ArgumentException>(() => SandboxieCommands.Launch(@"C:\Synthetic-Sandboxie\Start.exe", profile.BoxName,
                Path.Combine(@"C:\Synthetic-Kakao\bin", name)));
        }
        var stopCommand = SandboxieCommands.Stop(@"C:\Synthetic-Sandboxie\Start.exe", profile.BoxName);
        Assert.SequenceEqual(new[] { "/silent", "/box:" + profile.BoxName, "/terminate" }, stopCommand.ArgumentList);
        Assert.Throws<ArgumentException>(() => SandboxieCommands.Stop(@"C:\Synthetic-Sandboxie\Start.exe", "DefaultBox"));
        var cached = SandboxieCommands.LaunchFromCache(@"C:\Sandboxie-Plus\Start.exe", profile.BoxName, "26.10.0.492");
        Assert.Equal(@"C:\Sandboxie-Plus", cached.WorkingDirectory);
        Assert.Equal(KakaoProgramCache.ExecutablePath("26.10.0.492"), cached.ArgumentList.Last());
        var storage = TestContext.CreateRunDirectory("program-cache-shadow");
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var program = Path.Combine(common, "SIDETALK-test-cache", "reviewed", "bin", KakaoExecutable.ModernName);
        SidetalkRuntime.RequireUnshadowedProgram(storage, program);
        foreach (var mapped in new[] {
            Path.Combine(storage, "user", "all", "SIDETALK-test-cache", "reviewed"),
            Path.Combine(storage, "drive", common[..1], common[3..], "SIDETALK-test-cache", "reviewed") })
        {
            Directory.CreateDirectory(mapped);
            Assert.Throws<InvalidDataException>(() => SidetalkRuntime.RequireUnshadowedProgram(storage, program));
            Assert.True(Directory.Exists(mapped));
            Directory.Delete(mapped);
        }
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var path = Path.Combine(Environment.GetFolderPath(root), "Kakao", "KakaoTalk", "bin", KakaoExecutable.ModernName);
            Assert.Equal(path, SandboxieCommands.Launch(@"C:\Synthetic-Sandboxie\Start.exe", profile.BoxName, path).ArgumentList.Last());
        }
        foreach (var unsupported in new[]
        {
            Path.Combine(HostProfileContext.LocalApplicationData(), "Programs", "Kakao", "KakaoTalk", "bin", KakaoExecutable.ModernName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unrelated", "bin", KakaoExecutable.ModernName),
            @"C:\Synthetic-Kakao\bin\KakaoTalkUI.exe"
        })
        {
            var error = Assert.Throws<InvalidDataException>(() => SandboxieCommands.Launch(@"C:\Synthetic-Sandboxie\Start.exe", profile.BoxName, unsupported));
            Assert.Equal(KakaoExecutable.UnsupportedLaunchPath, error.Message);
        }
        var unknown = new BoxProcess(2001, "KakaoTalkUI.exe", "foreign", 1);
        var unknownObservation = new AdminRightsObservation(["n"], ["n"], AdminRightsCondition.Disabled, true,
            [unknown.Id], null, []) { BoxProcesses = AdminRightsObservation.FromProcesses(profile, [unknown]) };
        Assert.Equal(BoxProcessState.Unknown, unknownObservation.ProcessState);
        Assert.Throws<InvalidDataException>(() => ResidualBoxRecoverySafety.RequireProcesses(profile, [unknown], true));
    }

    private sealed class ExitedHandle : ISidetalkCommandHandle
    {
        public bool HasExited => true;
        public int ExitCode => 0;
        public Task WaitForExitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
    }
}
