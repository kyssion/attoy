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

[TestClass]
public sealed class DeepLinkAndSingleInstanceTests
{
    [TestMethod]
    public void Deep_links_parse_connect_pages_and_reject_invalid()
    {
        Assert.IsTrue(Uri.TryCreate("attoy://connect?host=example.com&user=alice&port=2222&key=%2Fkeys%2Fid&label=prod&dir=%2Fsrv", UriKind.Absolute, out var uri));
        Assert.IsTrue(DeepLink.TryParse(uri, out var host, out var page, out var error));
        Assert.IsNull(error);
        Assert.IsNull(page);
        Assert.IsNotNull(host);
        Assert.AreEqual("example.com", host!.Address);
        Assert.AreEqual("alice", host.User);
        Assert.AreEqual(2222, host.Port);
        Assert.AreEqual("/keys/id", host.IdentityFile);
        Assert.AreEqual("prod", host.Label);
        Assert.AreEqual("/srv", host.StartFolder);

        Assert.IsTrue(Uri.TryCreate("attoy://ssh/bob@host.test:2200?label=quick", UriKind.Absolute, out var uri2));
        Assert.IsTrue(DeepLink.TryParse(uri2, out var host2, out _, out _));
        Assert.AreEqual("bob", host2!.User);
        Assert.AreEqual(2200, host2.Port);

        Assert.IsTrue(Uri.TryCreate("attoy://settings", UriKind.Absolute, out var uri3));
        Assert.IsTrue(DeepLink.TryParse(uri3, out var host3, out var page3, out _));
        Assert.IsNull(host3);
        Assert.AreEqual("settings", page3);

        Assert.IsTrue(Uri.TryCreate("attoy://page/hosts", UriKind.Absolute, out var uri4));
        Assert.IsTrue(DeepLink.TryParse(uri4, out _, out var page4, out _));
        Assert.AreEqual("hosts", page4);

        Assert.IsTrue(Uri.TryCreate("https://example.com", UriKind.Absolute, out var wrong));
        Assert.IsFalse(DeepLink.TryParse(wrong, out _, out _, out var wrongError));
        Assert.IsNotNull(wrongError);
    }

    [TestMethod]
    public void Xsh_file_and_launch_options_support_deep_links_new_window_and_association()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-xsh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "prod.xsh");
        File.WriteAllText(file, """
            [CONNECTION]
            Protocol=SSH
            Host=10.0.0.9
            Port=2200
            UserName=deploy
            UserKey=/keys/prod
            SessionName=Prod Box
            StartFolder=/srv/app
            """);
        try
        {
            var options = AppLaunchOptions.Parse([file, "--new-window"]);
            Assert.IsTrue(options.NewWindow);
            Assert.IsNull(options.Error);
            Assert.IsNotNull(options.QuickConnect);
            Assert.AreEqual("10.0.0.9", options.QuickConnect!.Address);
            Assert.AreEqual(2200, options.QuickConnect.Port);
            Assert.AreEqual("deploy", options.QuickConnect.User);
            Assert.AreEqual("Prod Box", options.QuickConnect.Label);
            Assert.AreEqual("/keys/prod", options.QuickConnect.IdentityFile);
            Assert.AreEqual("/srv/app", options.QuickConnect.StartFolder);

            var link = AppLaunchOptions.Parse(["attoy://connect?host=box.test&user=u&port=2201", "--reuse-window"]);
            Assert.IsTrue(link.ReuseWindow);
            Assert.IsNull(link.Error);
            Assert.AreEqual("box.test", link.QuickConnect!.Address);

            var page = AppLaunchOptions.Parse(["attoy://settings"]);
            Assert.AreEqual("settings", page.StartPage);
            Assert.IsNull(page.Error);

            File.WriteAllText(file, "[CONNECTION]\nProtocol=RDP\nHost=win.box\n");
            var bad = AppLaunchOptions.Parse([file]);
            Assert.IsNull(bad.QuickConnect);
            StringAssert.Contains(bad.Error, "SSH");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void Single_instance_listener_and_client_forward_arguments()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-single-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.IsFalse(SingleInstance.TrySend(dir, ["early"]));
            var received = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var listener = SingleInstance.TryListen(dir, args => received.TrySetResult(args));
            Assert.IsNotNull(listener);
            Assert.IsNull(SingleInstance.TryListen(dir, _ => { }));
            Assert.IsTrue(SingleInstance.TrySend(dir, ["--reuse-window", "attoy://settings"]));
            Assert.IsTrue(received.Task.Wait(TimeSpan.FromSeconds(3)));
            CollectionAssert.AreEqual(new[] { "--reuse-window", "attoy://settings" }, received.Task.Result.ToArray());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void Global_hotkey_parser_validates_gestures()
    {
        Assert.IsTrue(GlobalHotkeyService.TryParse("CmdOrCtrl+Alt+A", out var spec));
        Assert.IsTrue(spec.Ctrl);
        Assert.IsTrue(spec.Alt);
        Assert.IsFalse(spec.Meta);
        Assert.AreEqual("A", spec.Key);
        Assert.IsTrue(GlobalHotkeyService.TryParse("Ctrl+Shift+F12", out var f12));
        Assert.IsTrue(f12.Shift);
        Assert.AreEqual("F12", f12.Key);
        Assert.IsTrue(GlobalHotkeyService.TryParse("Super+Space", out var space));
        Assert.IsTrue(space.Meta);
        Assert.AreEqual("SPACE", space.Key);
        Assert.IsFalse(GlobalHotkeyService.TryParse("", out _));
        Assert.IsFalse(GlobalHotkeyService.TryParse("Ctrl+NotAKey", out _));
        Assert.IsFalse(GlobalHotkeyService.TryParse("Hyper+A", out _));

        using var service = new GlobalHotkeyService();
        Assert.IsFalse(service.Register("Ctrl+InvalidKey", () => { }));
        Assert.IsNull(service.RegisteredGesture);
        if (OperatingSystem.IsMacOS())
        {
            Assert.IsTrue(service.Register("CmdOrCtrl+Alt+Shift+F12", () => { }), "Carbon hotkey registration failed");
            Assert.AreEqual("CmdOrCtrl+Alt+Shift+F12", service.RegisteredGesture);
            service.Unregister();
            Assert.IsNull(service.RegisteredGesture);
        }
    }
}

[TestClass]
public sealed class UpdateServiceTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<string> Requests { get; } = [];
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(_responder(request));
        }
    }

    private static HttpResponseMessage Json(string json, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    [TestMethod]
    public async Task Stable_release_check_detects_update_and_assets()
    {
        var handler = new FakeHandler(_ => Json("""
            {"tag_name":"v0.2.0","html_url":"https://github.com/kyssion/attoy/releases/tag/v0.2.0","body":"notes",
             "assets":[{"browser_download_url":"https://example.test/Attoy-osx-arm64.zip"},{"browser_download_url":"https://example.test/Attoy.dmg"}]}
            """));
        var service = new UpdateService(new HttpClient(handler), "0.1.0-dev");
        var result = await service.CheckAsync("stable");
        Assert.IsTrue(result.HasUpdate);
        Assert.IsNotNull(result.Latest);
        Assert.AreEqual("0.2.0", result.Latest!.Version);
        Assert.IsNotNull(result.Latest.DownloadUrl);
        StringAssert.StartsWith(result.Latest.DownloadUrl, "https://example.test/Attoy");
        StringAssert.Contains(result.Message, "v0.2.0");
        StringAssert.Contains(handler.Requests[0], "/releases/latest");

        var same = new UpdateService(new HttpClient(new FakeHandler(_ => Json("""
            {"tag_name":"v0.1.0","html_url":"https://example.test","assets":[]}
            """))), "0.1.0");
        var latest = await same.CheckAsync("stable");
        Assert.IsFalse(latest.HasUpdate);
        StringAssert.Contains(latest.Message, "最新");

        Assert.IsTrue(UpdateService.IsNewer("0.10.0", "0.9.9"));
        Assert.IsFalse(UpdateService.IsNewer("0.1.0", "0.1.0"));
        Assert.IsFalse(UpdateService.IsNewer("bad", "0.1.0"));
        Assert.IsTrue(UpdateService.IsNewer("0.1.0", "bad"));
    }

    [TestMethod]
    public async Task Beta_channel_picks_first_non_draft_and_errors_are_reported()
    {
        var handler = new FakeHandler(_ => Json("""
            [{"tag_name":"v0.3.0-beta.1","draft":true,"assets":[]},
             {"tag_name":"v0.2.0-beta.1","draft":false,"prerelease":true,"html_url":"https://example.test/beta","assets":[]}]
            """));
        var service = new UpdateService(new HttpClient(handler), "0.1.0");
        var result = await service.CheckAsync("beta");
        Assert.IsTrue(result.HasUpdate);
        Assert.AreEqual("0.2.0-beta.1", result.Latest!.Version);
        StringAssert.Contains(handler.Requests[0], "releases?per_page=10");

        var failing = new UpdateService(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden))), "0.1.0");
        var failed = await failing.CheckAsync("stable");
        Assert.IsFalse(failed.HasUpdate);
        StringAssert.Contains(failed.Message, "403");

        var throwing = new UpdateService(new HttpClient(new FakeHandler(_ => throw new HttpRequestException("offline"))), "0.1.0");
        var offline = await throwing.CheckAsync("stable");
        Assert.IsFalse(offline.HasUpdate);
        StringAssert.Contains(offline.Message, "offline");
    }

    [TestMethod]
    public void Putty_and_xshell_style_cli_arguments_map_to_quick_connect()
    {
        var putty = AppLaunchOptions.Parse(["-ssh", "alice@example.com", "-P", "2222", "-i", "/keys/id_ed25519", "-l", "root"]);
        Assert.IsNull(putty.Error);
        Assert.IsNotNull(putty.QuickConnect);
        Assert.AreEqual("example.com", putty.QuickConnect!.Address);
        Assert.AreEqual(2222, putty.QuickConnect.Port);
        Assert.AreEqual("root", putty.QuickConnect.User);
        Assert.AreEqual("/keys/id_ed25519", putty.QuickConnect.IdentityFile);

        var xshell = AppLaunchOptions.Parse(["-url", "ssh://bob@host.test:2200"]);
        Assert.IsNull(xshell.Error);
        Assert.AreEqual("bob", xshell.QuickConnect!.User);
        Assert.AreEqual(2200, xshell.QuickConnect.Port);

        var secureCrt = AppLaunchOptions.Parse(["/SSH2", "carol@box.test:2222"]);
        Assert.IsNull(secureCrt.Error);
        Assert.AreEqual("carol", secureCrt.QuickConnect!.User);
        Assert.AreEqual(2222, secureCrt.QuickConnect.Port);
    }

}
