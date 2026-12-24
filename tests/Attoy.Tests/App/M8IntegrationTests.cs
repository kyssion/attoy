using Attoy.App.Services;

namespace Attoy.Tests.App;

[TestClass]
public sealed class LaunchOptionsTests
{
    [TestMethod]
    public void Parses_dir_shell_command_reuse_start_page_and_quick_connect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-launch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var options = AppLaunchOptions.Parse(
            [
                "--dir", dir,
                "--local-shell=zsh",
                "--command", "echo ready",
                "--reuse-window",
                "--start-page", "settings",
                "ssh://alice@example.com:2222",
            ]);
            Assert.AreEqual(dir, options.Directory);
            Assert.AreEqual("zsh", options.LocalShell);
            Assert.AreEqual("echo ready", options.Command);
            Assert.IsTrue(options.ReuseWindow);
            Assert.AreEqual("settings", options.StartPage);
            Assert.IsNotNull(options.QuickConnect);
            Assert.AreEqual("alice", options.QuickConnect!.User);
            Assert.AreEqual("example.com", options.QuickConnect.Address);
            Assert.AreEqual(2222, options.QuickConnect.Port);
            Assert.IsNull(options.Error);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Accepts_bare_user_host_and_directory_and_reports_invalid_dir()
    {
        var options = AppLaunchOptions.Parse(["bob@host.test:2200"]);
        Assert.IsNotNull(options.QuickConnect);
        Assert.AreEqual("bob", options.QuickConnect!.User);
        Assert.AreEqual(2200, options.QuickConnect.Port);

        var dir = Path.Combine(Path.GetTempPath(), "attoy-launch-dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bare = AppLaunchOptions.Parse([dir]);
            Assert.AreEqual(dir, bare.Directory);
            Assert.IsNull(bare.Error);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        var missing = AppLaunchOptions.Parse(["--dir", Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N"))]);
        Assert.IsNull(missing.Directory);
        StringAssert.Contains(missing.Error, "目录不存在");
    }

    [TestMethod]
    public void Unknown_arguments_are_reported_without_throwing()
    {
        var options = AppLaunchOptions.Parse(["--unknown-flag", "plain-not-a-host"]);
        Assert.IsNotNull(options.Error);
        StringAssert.Contains(options.Error, "plain-not-a-host");
    }
}
