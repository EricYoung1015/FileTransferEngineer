using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace FileManager.Service.Tests;

public sealed class EmbeddedWebDavServerTests
{
    [Fact]
    public async Task Authenticated_client_can_list_upload_read_move_and_delete()
    {
        var root = Path.Combine(Path.GetTempPath(), "fte-dav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await using var server = new EmbeddedWebDavServer(root, 0, "phone", "secret");
        await server.StartAsync(0, IPAddress.Loopback);
        Assert.InRange(server.Port, 1024, 65535);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var baseUri = new Uri($"http://127.0.0.1:{server.Port}/");
        try
        {
            var anonymous = await http.SendAsync(PropFind(baseUri, null));
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            var mkcol = await http.SendAsync(Request("MKCOL", new Uri(baseUri, "docs/"), null));
            Assert.Equal(HttpStatusCode.Created, mkcol.StatusCode);

            var upload = await http.SendAsync(Request(
                "PUT", new Uri(baseUri, "docs/hello.txt"), "hello phone"));
            Assert.Equal(HttpStatusCode.Created, upload.StatusCode);

            var listing = await http.SendAsync(PropFind(new Uri(baseUri, "docs/"), "phone:secret"));
            Assert.Equal(HttpStatusCode.MultiStatus, listing.StatusCode);
            var xml = await listing.Content.ReadAsStringAsync();
            Assert.Contains("/docs/hello.txt", xml);
            Assert.Contains("<D:getcontentlength>11</D:getcontentlength>", xml);

            var browser = await http.SendAsync(Request("GET", new Uri(baseUri, "docs/"), null));
            var page = await browser.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, browser.StatusCode);
            Assert.Contains("上传文件", page);
            Assert.Contains("hello.txt", page);
            Assert.Contains("id=\"gridView\"", page);
            Assert.True(browser.Headers.CacheControl?.NoStore);
            Assert.Contains("no-cache", browser.Headers.Pragma.Select(item => item.Name));

            var download = await http.SendAsync(Request("GET", new Uri(baseUri, "docs/hello.txt"), null));
            Assert.Equal("hello phone", await download.Content.ReadAsStringAsync());

            var move = Request("MOVE", new Uri(baseUri, "docs/hello.txt"), null);
            move.Headers.TryAddWithoutValidation("Destination", new Uri(baseUri, "docs/moved.txt").AbsoluteUri);
            Assert.Equal(HttpStatusCode.Created, (await http.SendAsync(move)).StatusCode);
            Assert.False(File.Exists(Path.Combine(root, "docs", "hello.txt")));
            Assert.True(File.Exists(Path.Combine(root, "docs", "moved.txt")));

            var delete = await http.SendAsync(Request("DELETE", new Uri(baseUri, "docs/moved.txt"), null));
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
            Assert.False(File.Exists(Path.Combine(root, "docs", "moved.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Traversal_attempt_cannot_escape_shared_root()
    {
        var parent = Path.Combine(Path.GetTempPath(), "fte-dav-parent-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "shared");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(parent, "private.txt"), "not shared");
        var port = GetFreePort();
        await using var server = new EmbeddedWebDavServer(root, port, "phone", "secret");
        await server.StartAsync(port, IPAddress.Loopback);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        try
        {
            var response = await http.SendAsync(Request(
                "GET", new Uri($"http://127.0.0.1:{port}/%2e%2e/private.txt"), null));
            Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
            Assert.DoesNotContain("not shared", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task Browser_login_uses_four_digit_code_and_an_http_only_session_cookie()
    {
        var root = Path.Combine(Path.GetTempPath(), "fte-dav-login-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "private.txt"), "not visible before login");
        await using var server = new EmbeddedWebDavServer(root, 0, "filemanager", "4821");
        await server.StartAsync(0, IPAddress.Loopback);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var baseUri = new Uri($"http://127.0.0.1:{server.Port}/");
        try
        {
            var navigation = new HttpRequestMessage(HttpMethod.Get, baseUri);
            navigation.Headers.TryAddWithoutValidation("Accept", "text/html");
            var loginPage = await http.SendAsync(navigation);
            var loginHtml = await loginPage.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
            Assert.Contains("输入验证码", loginHtml);
            Assert.DoesNotContain("private.txt", loginHtml);
            Assert.DoesNotContain("WWW-Authenticate", loginPage.Headers.Select(header => header.Key));

            var wrong = await http.PostAsync(new Uri(baseUri, "_fte/login"), new StringContent("0000"));
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.DoesNotContain("WWW-Authenticate", wrong.Headers.Select(header => header.Key));

            var correct = await http.PostAsync(new Uri(baseUri, "_fte/login"), new StringContent("4821"));
            Assert.Equal(HttpStatusCode.OK, correct.StatusCode);
            var cookie = correct.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            Assert.Contains("HttpOnly", correct.Headers.GetValues("Set-Cookie").Single());

            var authorized = new HttpRequestMessage(HttpMethod.Get, baseUri);
            authorized.Headers.TryAddWithoutValidation("Cookie", cookie);
            var filesPage = await http.SendAsync(authorized);
            var filesHtml = await filesPage.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, filesPage.StatusCode);
            Assert.Contains("上传文件", filesHtml);
            Assert.Contains("private.txt", filesHtml);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static HttpRequestMessage PropFind(Uri uri, string? credentials)
    {
        var request = Request("PROPFIND", uri, null, credentials is not null);
        request.Headers.TryAddWithoutValidation("Depth", "1");
        return request;
    }

    private static HttpRequestMessage Request(string method, Uri uri, string? content, bool authorized = true)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), uri);
        if (authorized)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("phone:secret")));
        }
        if (content is not null) request.Content = new StringContent(content, Encoding.UTF8, "text/plain");
        return request;
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
