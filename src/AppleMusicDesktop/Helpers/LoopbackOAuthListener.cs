using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AppleMusicDesktop.Helpers;

public sealed record OAuthCallbackResult(string? Code, string? State, string? Error);

/// <summary>
/// Lightweight RFC 8252 loopback TCP listener for http://127.0.0.1:{port}/callback
/// without requiring Windows HttpListener URLACL reservations.
/// </summary>
public static class LoopbackOAuthListener
{
    public static async Task<OAuthCallbackResult> WaitForCallbackAsync(
        int port,
        string expectedPath = "/callback",
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromMinutes(3));

        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                readCts.CancelAfter(TimeSpan.FromSeconds(3));

                try
                {
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

                    var requestLine = await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(requestLine))
                    {
                        continue;
                    }

                    // Drain HTTP headers
                    while (true)
                    {
                        var headerLine = await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(headerLine))
                        {
                            break;
                        }
                    }

                    var parts = requestLine.Split(' ');
                    if (parts.Length < 2 ||
                        !Uri.TryCreate($"http://127.0.0.1:{port}{parts[1]}", UriKind.Absolute, out var targetUri))
                    {
                        continue;
                    }

                    if (!string.Equals(targetUri.AbsolutePath, expectedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteHtmlResponseAsync(stream, "404 Not Found", "<h3>无效回调路径</h3>", readCts.Token).ConfigureAwait(false);
                        continue;
                    }

                    var query = ParseQueryString(targetUri.Query);
                    query.TryGetValue("code", out var code);
                    query.TryGetValue("state", out var state);
                    query.TryGetValue("error", out var error);

                    if (string.IsNullOrEmpty(code) && string.IsNullOrEmpty(error))
                    {
                        await WriteHtmlResponseAsync(stream, "400 Bad Request", "<h3>缺少授权参数，请完成 Google 授权流程。</h3>", readCts.Token).ConfigureAwait(false);
                        continue;
                    }

                    var html = string.IsNullOrEmpty(error) && !string.IsNullOrEmpty(code)
                        ? """
                          <!DOCTYPE html>
                          <html lang="zh-CN"><head><meta charset="utf-8"><title>fufu FM 授权成功</title>
                          <style>body{font-family:system-ui,-apple-system,sans-serif;background:#18181a;color:#f5f5f7;display:flex;align-items:center;justify-content:center;height:100vh;margin:0}
                          .card{background:#242427;border:1px solid #363639;border-radius:16px;padding:32px 40px;text-align:center}
                          h2{color:#FA243C;margin:0 0 10px}p{color:#98989d;margin:0}</style></head>
                          <body><div class="card"><h2>Google / YouTube 授权成功</h2><p>您可以关闭此浏览器页面并返回 fufu FM 桌面端。</p></div></body></html>
                          """
                        : """
                          <!DOCTYPE html>
                          <html lang="zh-CN"><head><meta charset="utf-8"><title>fufu FM 授权未完成</title>
                          <style>body{font-family:system-ui,-apple-system,sans-serif;background:#18181a;color:#f5f5f7;display:flex;align-items:center;justify-content:center;height:100vh;margin:0}
                          .card{background:#242427;border:1px solid #363639;border-radius:16px;padding:32px 40px;text-align:center}
                          h2{color:#ff5f56;margin:0 0 10px}p{color:#98989d;margin:0}</style></head>
                          <body><div class="card"><h2>授权未完成或已取消</h2><p>请返回 fufu FM 客户端查看状态提示。</p></div></body></html>
                          """;

                    try
                    {
                        await WriteHtmlResponseAsync(stream, "200 OK", html, readCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or SocketException ||
                                               (ex is OperationCanceledException && !cts.IsCancellationRequested))
                    {
                        // Do not discard an already-received authorization result if the browser tab disconnects mid-response.
                    }

                    return new OAuthCallbackResult(code, state, error);
                }
                catch (Exception ex) when (ex is IOException or SocketException or FormatException or UriFormatException ||
                                           (ex is OperationCanceledException && !cts.IsCancellationRequested))
                {
                    // Ignore aborted browser pre-connections / idle sockets and continue awaiting the real OAuth redirect.
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("等待浏览器 Google 授权回调超时（3 分钟）。");
        }
        finally
        {
            listener.Stop();
        }
    }

    public static Dictionary<string, string> ParseQueryString(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return dict;
        }

        var trimmed = query.TrimStart('?');
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx < 0)
            {
                dict[DecodeFormComponent(pair)] = string.Empty;
            }
            else
            {
                var key = DecodeFormComponent(pair[..idx]);
                var val = DecodeFormComponent(pair[(idx + 1)..]);
                dict[key] = val;
            }
        }

        return dict;
    }

    private static string DecodeFormComponent(string value)
        => Uri.UnescapeDataString(value.Replace("+", " ", StringComparison.Ordinal));

    private static async Task WriteHtmlResponseAsync(NetworkStream stream, string status, string htmlBody, CancellationToken cancellationToken)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(htmlBody);
        var header = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
