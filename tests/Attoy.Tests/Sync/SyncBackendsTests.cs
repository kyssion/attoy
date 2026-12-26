using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Attoy.Sync;

namespace Attoy.Tests.Sync;

[TestClass]
public sealed class SyncBackendTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string?> Bodies { get; } = [];
        public Queue<HttpResponseMessage> Responses { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            if (Responses.Count == 0) return new HttpResponseMessage(HttpStatusCode.NotFound);
            return Responses.Dequeue();
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body, string? etag = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (etag is not null) response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    [TestMethod]
    public void S3_signv4_matches_the_aws_documentation_example()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://examplebucket.s3.amazonaws.com/test.txt");
        request.Headers.TryAddWithoutValidation("Range", "bytes=0-9");
        request.Headers.TryAddWithoutValidation("X-Amz-Content-Sha256", S3Signer.EmptyPayloadHash);
        S3Signer.Sign(request, S3Signer.EmptyPayloadHash, "AKIAIOSFODNN7EXAMPLE",
            "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "us-east-1", new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));
        const string expected = "AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request," +
            " SignedHeaders=host;range;x-amz-content-sha256;x-amz-date," +
            " Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41";
        Assert.AreEqual(expected, request.Headers.GetValues("Authorization").Single());
    }

    [TestMethod]
    public async Task S3_fetch_push_conditionals_and_redirect_rejection()
    {
        var handler = new StubHandler();
        using var backend = new S3SyncBackend(new S3SyncOptions
        {
            Endpoint = new Uri("https://s3.example.test"),
            Bucket = "bucket",
            Key = "attoy/sync.bin",
            AccessKey = "AKID",
            SecretKey = "SECRET",
            PathStyle = true,
        }, handler, () => new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        Assert.AreEqual("https://s3.example.test/bucket/attoy/sync.bin", backend.TargetUri.AbsoluteUri);

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.IsNull(await backend.FetchAsync());

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("payload"u8.ToArray()),
            Headers = { ETag = new EntityTagHeaderValue("\"v1\"") },
        });
        var state = await backend.FetchAsync();
        Assert.AreEqual("\"v1\"", state!.ETag);
        Assert.AreEqual("payload", Encoding.UTF8.GetString(state.Payload!));
        Assert.IsNotEmpty(handler.Requests[0].Headers.GetValues("Authorization"));
        StringAssert.StartsWith(handler.Requests[0].Headers.GetValues("Authorization").Single(), "AWS4-HMAC-SHA256 Credential=AKID/20260102/us-east-1/s3/aws4_request");
        Assert.IsNotNull(handler.Requests[0].Headers.GetValues("X-Amz-Content-Sha256").Single());

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        var conflict = await backend.PushAsync(state, "next"u8.ToArray());
        Assert.IsTrue(conflict.Conflict);
        Assert.AreEqual("\"v1\"", handler.Requests[^1].Headers.IfMatch.ToString());

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Headers = { ETag = new EntityTagHeaderValue("\"v2\"") },
        });
        var pushed = await backend.PushAsync(null, "next"u8.ToArray());
        Assert.IsTrue(pushed.Success);
        Assert.AreEqual("\"v2\"", pushed.ETag);
        Assert.AreEqual("*", handler.Requests[^1].Headers.IfNoneMatch.ToString());

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://other.example.test/bucket/key") },
        });
        await Assert.ThrowsExactlyAsync<SyncBackendException>(() => backend.FetchAsync());
    }

    [TestMethod]
    public void S3_options_validate_and_support_virtual_host_style()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new S3SyncBackend(new S3SyncOptions
        {
            Endpoint = new Uri("http://s3.local"), Bucket = "b", AccessKey = "a", SecretKey = "s",
        }));
        using var backend = new S3SyncBackend(new S3SyncOptions
        {
            Endpoint = new Uri("https://s3.example.test"),
            Bucket = "bucket",
            Key = "a b/c.bin",
            AccessKey = "a",
            SecretKey = "s",
            PathStyle = false,
        }, new StubHandler());
        Assert.AreEqual("https://bucket.s3.example.test/a%20b/c.bin", backend.TargetUri.AbsoluteUri);
    }

    [TestMethod]
    public async Task Gist_fetch_push_and_conflict_for_github_and_gitee()
    {
        var handler = new StubHandler();
        using var backend = new GistSyncBackend(new GistSyncOptions
        {
            Provider = GistProvider.GitHub,
            GistId = "abc123",
            FileName = "attoy-sync.bin",
            Token = "tok",
        }, handler);
        var payload = "v1"u8.ToArray();
        var content = Convert.ToBase64String(payload);
        handler.Responses.Enqueue(Json(HttpStatusCode.OK, new { files = new Dictionary<string, object> { ["attoy-sync.bin"] = new { content } } }));
        var state = await backend.FetchAsync();
        Assert.IsNotNull(state);
        Assert.AreEqual("v1", Encoding.UTF8.GetString(state!.Payload!));
        Assert.AreEqual("Bearer tok", handler.Requests[0].Headers.Authorization!.ToString());

        handler.Responses.Enqueue(Json(HttpStatusCode.OK, new { files = new Dictionary<string, object> { ["attoy-sync.bin"] = new { content } } }));
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK));
        var pushed = await backend.PushAsync(state, "v2"u8.ToArray());
        Assert.IsTrue(pushed.Success);
        Assert.AreEqual(HttpMethod.Patch, handler.Requests[2].Method);
        StringAssert.Contains(handler.Bodies[2], Convert.ToBase64String("v2"u8.ToArray()));

        // Remote changed since state: push refuses without writing.
        handler.Responses.Enqueue(Json(HttpStatusCode.OK, new { files = new Dictionary<string, object> { ["attoy-sync.bin"] = new { content = Convert.ToBase64String("v3"u8.ToArray()) } } }));
        var conflict = await backend.PushAsync(state, "v4"u8.ToArray());
        Assert.IsTrue(conflict.Conflict);
        Assert.HasCount(4, handler.Requests);

        var gitee = new StubHandler();
        using var giteeBackend = new GistSyncBackend(new GistSyncOptions
        {
            Provider = GistProvider.Gitee,
            GistId = "g1",
            Token = "gtok",
        }, gitee);
        gitee.Responses.Enqueue(Json(HttpStatusCode.OK, new { files = new Dictionary<string, object> { ["attoy-sync.bin"] = new { content } } }));
        var giteeState = await giteeBackend.FetchAsync();
        Assert.IsNotNull(giteeState);
        StringAssert.Contains(gitee.Requests[0].RequestUri!.Query, "access_token=gtok");
        Assert.IsNull(gitee.Requests[0].Headers.Authorization);
    }

    [TestMethod]
    public async Task Gitea_and_gitlab_fetch_and_conditional_commit()
    {
        var giteaHandler = new StubHandler();
        using var gitea = new RepoFileSyncBackend(new RepoFileSyncOptions
        {
            Provider = RepoFileProvider.Gitea,
            Server = new Uri("https://git.example.test"),
            Repository = "alice/backups",
            Branch = "main",
            Path = "attoy/sync.bin",
            Token = "tok",
        }, giteaHandler);
        var content = Convert.ToBase64String("v1"u8.ToArray());
        giteaHandler.Responses.Enqueue(Json(HttpStatusCode.OK, new { content, sha = "sha1", size = 2 }));
        var state = await gitea.FetchAsync();
        Assert.AreEqual("sha1", state!.ETag);
        Assert.AreEqual("token tok", giteaHandler.Requests[0].Headers.Authorization!.ToString());
        Assert.AreEqual("https://git.example.test/api/v1/repos/alice/backups/contents/attoy/sync.bin?ref=main",
            giteaHandler.Requests[0].RequestUri!.AbsoluteUri);

        giteaHandler.Responses.Enqueue(Json(HttpStatusCode.OK, new { content, sha = "sha1", size = 2 }));
        giteaHandler.Responses.Enqueue(Json(HttpStatusCode.OK, new { content = new { sha = "sha2" } }));
        var pushed = await gitea.PushAsync(state, "v2"u8.ToArray());
        Assert.IsTrue(pushed.Success);
        Assert.AreEqual(HttpMethod.Put, giteaHandler.Requests[2].Method);
        StringAssert.Contains(giteaHandler.Bodies[2], "\"sha\":\"sha1\"");
        StringAssert.Contains(giteaHandler.Bodies[2], "commit_message");

        var gitlabHandler = new StubHandler();
        using var gitlab = new RepoFileSyncBackend(new RepoFileSyncOptions
        {
            Provider = RepoFileProvider.GitLab,
            Repository = "alice/team/backups",
            Branch = "main",
            Path = "attoy/sync.bin",
            Token = "tok",
        }, gitlabHandler);
        gitlabHandler.Responses.Enqueue(Json(HttpStatusCode.OK, new { content, last_commit_id = "commit1", size = 2 }));
        var gitlabState = await gitlab.FetchAsync();
        Assert.AreEqual("commit1", gitlabState!.ETag);
        Assert.AreEqual("Bearer tok", gitlabHandler.Requests[0].Headers.Authorization!.ToString());
        Assert.AreEqual("https://gitlab.com/api/v4/projects/alice%2Fteam%2Fbackups/repository/files/attoy%2Fsync.bin?ref=main",
            gitlabHandler.Requests[0].RequestUri!.AbsoluteUri);

        gitlabHandler.Responses.Enqueue(Json(HttpStatusCode.OK, new { content, last_commit_id = "commit1", size = 2 }));
        gitlabHandler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK));
        var gitlabPushed = await gitlab.PushAsync(gitlabState, "v2"u8.ToArray());
        Assert.IsTrue(gitlabPushed.Success);
        StringAssert.Contains(gitlabHandler.Bodies[2], "\"last_commit_id\":\"commit1\"");
        StringAssert.Contains(gitlabHandler.Bodies[2], "\"encoding\":\"base64\"");
    }

    [TestMethod]
    public async Task Repo_backend_creates_missing_file_with_post_and_reports_conflict()
    {
        var handler = new StubHandler();
        using var backend = new RepoFileSyncBackend(new RepoFileSyncOptions
        {
            Provider = RepoFileProvider.Gitea,
            Server = new Uri("https://git.example.test"),
            Repository = "alice/backups",
            Branch = "main",
            Token = "tok",
        }, handler);
        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.NotFound));
        handler.Responses.Enqueue(Json(HttpStatusCode.Created, new { content = new { sha = "sha1" } }));
        var pushed = await backend.PushAsync(null, "v1"u8.ToArray());
        Assert.IsTrue(pushed.Success);
        Assert.AreEqual(HttpMethod.Post, handler.Requests[1].Method);

        handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.NotFound));
        var conflict = await backend.PushAsync(new SyncRemoteState("old", "v0"u8.ToArray()), "v1"u8.ToArray());
        Assert.IsTrue(conflict.Conflict);
        Assert.HasCount(3, handler.Requests);
    }
}
