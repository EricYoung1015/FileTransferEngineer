using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace FileManager.Service.Tests;

public sealed class BrowserFileOperationsTests
{
    [Fact]
    public async Task Browser_commands_require_session_and_explicit_request_header()
    {
        var root = CreateRoot();
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "a");
        await using var server = new EmbeddedWebDavServer(root, 0, "phone", "secret");
        await server.StartAsync(0, IPAddress.Loopback);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        try
        {
            var uri = new Uri($"http://127.0.0.1:{server.Port}/_fte/api/rename");
            var anonymous = await http.PostAsJsonAsync(uri, new { path = "a.txt", newName = "b.txt" });
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            using var noHeader = AuthorizedRequest(
                uri,
                new { path = "a.txt", newName = "b.txt" },
                includeRequestHeader: false);
            var rejected = await http.SendAsync(noHeader);
            Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
            Assert.True(File.Exists(Path.Combine(root, "a.txt")));
        }
        finally
        {
            await server.StopAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Browser_can_compress_selected_items_and_rename_without_overwriting()
    {
        var root = CreateRoot();
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "alpha");
        await File.WriteAllTextAsync(Path.Combine(root, "b.txt"), "beta");
        await using var server = new EmbeddedWebDavServer(root, 0, "phone", "secret");
        await server.StartAsync(0, IPAddress.Loopback);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var baseUri = new Uri($"http://127.0.0.1:{server.Port}/");
        try
        {
            using var compress = AuthorizedRequest(
                new Uri(baseUri, "_fte/api/compress"),
                new { paths = new[] { "a.txt", "b.txt" } });
            var started = await http.SendAsync(compress);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var jobId = (await started.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("id")
                .GetString();
            Assert.NotNull(jobId);

            JsonElement status;
            do
            {
                await Task.Delay(30);
                using var poll = AuthorizedRequest(
                    new Uri(baseUri, "_fte/api/operations/" + jobId),
                    null,
                    "GET");
                var response = await http.SendAsync(poll);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                status = await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            while (status.GetProperty("state").GetString() == "running");

            Assert.Equal("succeeded", status.GetProperty("state").GetString());
            var archivePath = Path.Combine(root, "压缩文件.zip");
            Assert.True(File.Exists(archivePath));
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                Assert.Equal(2, archive.Entries.Count);
            }

            using var rename = AuthorizedRequest(
                new Uri(baseUri, "_fte/api/rename"),
                new { path = "a.txt", newName = "renamed.txt" });
            var renamed = await http.SendAsync(rename);
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.True(File.Exists(Path.Combine(root, "renamed.txt")));

            using var conflict = AuthorizedRequest(
                new Uri(baseUri, "_fte/api/rename"),
                new { path = "renamed.txt", newName = "b.txt" });
            var conflictResponse = await http.SendAsync(conflict);
            Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);
            Assert.Equal("beta", await File.ReadAllTextAsync(Path.Combine(root, "b.txt")));
        }
        finally
        {
            await server.StopAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private static HttpRequestMessage AuthorizedRequest(
        Uri uri,
        object? body,
        string method = "POST",
        bool includeRequestHeader = true)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), uri)
        {
            Content = body is null
                ? null
                : new StringContent(
                    JsonSerializer.Serialize(body),
                    Encoding.UTF8,
                    "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("phone:secret")));
        if (includeRequestHeader)
        {
            request.Headers.TryAddWithoutValidation("X-FTE-Request", "1");
        }
        return request;
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "fte-browser-operations-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
