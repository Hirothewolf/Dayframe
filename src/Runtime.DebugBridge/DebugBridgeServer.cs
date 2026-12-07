#if DEBUG
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FSO.Client;
using FSO.Common.Utils;
using FSO.LotView;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.DebugBridge;

internal readonly record struct BridgeHttpResponse(
    int StatusCode,
    string ContentType,
    byte[] Body,
    IReadOnlyDictionary<string, string>? ExtraHeaders = null)
{
    public static BridgeHttpResponse Json(int statusCode, string json) =>
        new(statusCode, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));

    public static BridgeHttpResponse Error(int statusCode, string message) =>
        Json(statusCode, JsonSerializer.Serialize(new { ok = false, error = message }));
}

internal sealed class DebugBridgeServer : IDisposable
{
    private const int DefaultPort = 7777;
    private const int MainThreadTimeoutMs = 3000;
    private const int MaxHeaderBytes = 65536;
    private const int MaxBodyBytes = 262144;

    private readonly Func<byte[], int, int, int, int, byte[]> encodeScaledJpeg;
    private readonly Action<string>? logInfo;
    private readonly Action<string>? logWarn;
    private readonly int port;
    private readonly CancellationTokenSource cts = new();
    private readonly ConcurrentQueue<PendingRequest> updateQueue = new();
    private readonly ConcurrentQueue<PendingRequest> drawQueue = new();
    private readonly DebugTelemetryCollector telemetry;
    private readonly DebugUiInspector uiInspector = new();
    private readonly DebugActionDispatcher actions;
    private readonly DebugFrameCapture frameCapture;
    private readonly TcpListener? listener;
    private readonly Task? acceptTask;
    private volatile bool disposed;

    private sealed class PendingRequest
    {
        public required string Method { get; init; }
        public required string Path { get; init; }
        public required Dictionary<string, string> Query { get; init; }
        public required byte[] Body { get; init; }
        public required TaskCompletionSource<BridgeHttpResponse> Completion { get; init; }
        public volatile bool TimedOut;
    }

    public int Port => port;
    public bool IsListening => listener != null && !disposed;

    public DebugBridgeServer(
        Func<byte[], int, int, int, int, byte[]> encodeScaledJpeg,
        Action<string>? logInfo = null,
        Action<string>? logWarn = null,
        int port = DefaultPort,
        Func<string?>? getGlVersionRaw = null,
        Func<bool?, bool?, int?, (bool Vsync, bool FixedTimeStep, double TargetElapsedMs)>? applyLoopSettings = null,
        Action<World?, GraphicsDevice>? onResScaleChanged = null,
        Func<bool>? getVsync = null,
        Func<bool>? getFixedTimeStep = null,
        Func<double>? getTargetElapsedMs = null)
    {
        this.encodeScaledJpeg = encodeScaledJpeg ?? throw new ArgumentNullException(nameof(encodeScaledJpeg));
        this.logInfo = logInfo;
        this.logWarn = logWarn;
        this.port = ResolvePort(port);
        this.telemetry = new DebugTelemetryCollector(getGlVersionRaw, getVsync, getFixedTimeStep, getTargetElapsedMs);
        this.actions = new DebugActionDispatcher(uiInspector, applyLoopSettings, onResScaleChanged);
        this.frameCapture = new DebugFrameCapture(encodeScaledJpeg);

        try
        {
            listener = new TcpListener(IPAddress.Loopback, this.port);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start(16);
            acceptTask = Task.Run(() => AcceptLoopAsync(cts.Token));
            logInfo?.Invoke($"Listening on http://127.0.0.1:{this.port} (DEBUG only)");
        }
        catch (Exception ex)
        {
            logWarn?.Invoke($"Failed to bind http://127.0.0.1:{this.port}: {ex.Message}");
            try { listener?.Stop(); } catch { }
            listener = null;
        }
    }

    private static int ResolvePort(int fallback)
    {
        if (TryGetEnvPort("DAYFRAME_DEBUG_PORT", out var primary))
            return primary;
        if (TryGetEnvPort("DAYFRAME_DEBUG_BRIDGE_PORT", out var secondary))
            return secondary;
        return fallback;
    }

    private static bool TryGetEnvPort(string envVarName, out int port)
    {
        var raw = Environment.GetEnvironmentVariable(envVarName);
        if (!string.IsNullOrWhiteSpace(raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed is >= 1024 and <= 65535)
        {
            port = parsed;
            return true;
        }
        port = 0;
        return false;
    }

    public void ProcessUpdate(GameTime gameTime, double updateDurationMs, int hostSimErrorCount)
    {
        if (disposed) return;

        var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
        telemetry.RecordUpdate(updateDurationMs, ts1);
        actions.Tick();

        var gd = GameFacade.GraphicsDevice;
        int processed = 0;
        while (processed < 16 && updateQueue.TryDequeue(out var req))
        {
            if (req.TimedOut || req.Completion.Task.IsCompleted)
                continue;

            processed++;
            BridgeHttpResponse response;
            try
            {
                response = req.Path switch
                {
                    "/telemetry" => BridgeHttpResponse.Json(200, telemetry.BuildSnapshotJson(gd, hostSimErrorCount)),
                    "/rt-audit" => BridgeHttpResponse.Json(200, DebugRtAudit.BuildAuditJson()),
                    "/ui" => BridgeHttpResponse.Json(200, uiInspector.BuildUiJson(req.Query)),
                    "/action" => ExecuteActionRequest(req.Body, gd),
                    _ => BridgeHttpResponse.Error(404, $"Unknown route '{req.Path}'.")
                };
            }
            catch (Exception ex)
            {
                response = BridgeHttpResponse.Error(500, ex.Message);
            }

            req.Completion.TrySetResult(response);
        }
    }

    public void ProcessDraw(GraphicsDevice? gd, double drawDurationMs)
    {
        if (disposed) return;

        var activeWorld = ResolveActiveWorld();
        telemetry.RecordDraw(gd, drawDurationMs, activeWorld);

        if (gd == null)
        {
            while (drawQueue.TryDequeue(out var missed))
            {
                if (!missed.TimedOut)
                    missed.Completion.TrySetResult(BridgeHttpResponse.Error(503, "GraphicsDevice is not ready."));
            }
            return;
        }

        int processed = 0;
        while (processed < 2 && drawQueue.TryDequeue(out var req))
        {
            if (req.TimedOut || req.Completion.Task.IsCompleted)
                continue;

            processed++;
            BridgeHttpResponse response;
            try
            {
                response = frameCapture.Capture(gd, req.Query);
            }
            catch (Exception ex)
            {
                response = BridgeHttpResponse.Error(500, $"Backbuffer capture failed: {ex.Message}");
            }

            req.Completion.TrySetResult(response);
        }
    }

    private BridgeHttpResponse ExecuteActionRequest(byte[] body, GraphicsDevice? gd)
    {
        if (body.Length == 0)
            return BridgeHttpResponse.Error(400, "POST /action requires a JSON body.");

        var (status, json) = actions.Execute(body, gd);
        return BridgeHttpResponse.Json(status, json);
    }

    private static World? ResolveActiveWorld()
    {
        if (GameFacade.Screens?.CurrentUIScreen is TS1GameScreen ts1)
        {
            if (ts1.LotControl?.World != null)
                return ts1.LotControl.World;
            if (ts1.vm?.Context?.World is World vmWorld)
                return vmWorld;
        }
        return GameFacade.Scenes?.Scenes.OfType<World>().FirstOrDefault();
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        if (listener == null) return;

        while (!token.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, token), token);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch (SocketException) when (token.IsCancellationRequested)
            {
                client?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                if (!token.IsCancellationRequested)
                    logWarn?.Invoke($"Accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            client.NoDelay = true;
            client.ReceiveTimeout = MainThreadTimeoutMs;
            client.SendTimeout = 5000;

            using var stream = client.GetStream();
            BridgeHttpResponse response;
            try
            {
                var parsed = await ReadHttpRequestAsync(stream, token).ConfigureAwait(false);
                if (parsed.ErrorResponse.HasValue)
                {
                    response = parsed.ErrorResponse.Value;
                }
                else
                {
                    response = await DispatchHttpRequestAsync(parsed.Method!, parsed.Path!, parsed.Query!, parsed.Body!, token)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                response = BridgeHttpResponse.Error(503, "Server shutting down.");
            }
            catch (Exception ex)
            {
                response = BridgeHttpResponse.Error(400, $"Malformed HTTP request: {ex.Message}");
            }

            try
            {
                await WriteHttpResponseAsync(stream, response, token).ConfigureAwait(false);
            }
            catch
            {
                // Ignore client disconnect while sending response
            }
        }
    }

    private async Task<BridgeHttpResponse> DispatchHttpRequestAsync(
        string method,
        string path,
        Dictionary<string, string> query,
        byte[] body,
        CancellationToken token)
    {
        if (disposed)
            return BridgeHttpResponse.Error(503, "Debug bridge is shutting down.");

        if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return BridgeHttpResponse.Error(405, "Use GET /health.");
            return BridgeHttpResponse.Json(200, JsonSerializer.Serialize(new { ok = true, port }));
        }

        ConcurrentQueue<PendingRequest>? targetQueue = null;
        if (string.Equals(path, "/telemetry", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return BridgeHttpResponse.Error(405, "Use GET /telemetry.");
            targetQueue = updateQueue;
        }
        else if (string.Equals(path, "/rt-audit", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return BridgeHttpResponse.Error(405, "Use GET /rt-audit.");
            targetQueue = updateQueue;
        }
        else if (string.Equals(path, "/ui", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return BridgeHttpResponse.Error(405, "Use GET /ui.");
            targetQueue = updateQueue;
        }
        else if (string.Equals(path, "/action", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                return BridgeHttpResponse.Error(405, "Use POST /action.");
            targetQueue = updateQueue;
        }
        else if (string.Equals(path, "/frame", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return BridgeHttpResponse.Error(405, "Use GET /frame.");
            targetQueue = drawQueue;
        }
        else
        {
            return BridgeHttpResponse.Error(404, $"Unknown endpoint '{path}'. Supported: /health, /telemetry, /rt-audit, /ui, /action, /frame.");
        }

        var pending = new PendingRequest
        {
            Method = method.ToUpperInvariant(),
            Path = path.ToLowerInvariant(),
            Query = query,
            Body = body,
            Completion = new TaskCompletionSource<BridgeHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        targetQueue.Enqueue(pending);

        var delayTask = Task.Delay(MainThreadTimeoutMs, token);
        var completed = await Task.WhenAny(pending.Completion.Task, delayTask).ConfigureAwait(false);
        if (completed != pending.Completion.Task)
        {
            pending.TimedOut = true;
            pending.Completion.TrySetCanceled();
            return BridgeHttpResponse.Error(504, $"Main thread did not drain '{path}' within {MainThreadTimeoutMs}ms.");
        }

        return await pending.Completion.Task.ConfigureAwait(false);
    }

    private readonly record struct ParsedHttpRequest(
        string? Method,
        string? Path,
        Dictionary<string, string>? Query,
        byte[]? Body,
        BridgeHttpResponse? ErrorResponse);

    private static async Task<ParsedHttpRequest> ReadHttpRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        int headerEnd = -1;

        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0)
                return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(400, "Empty HTTP request."));

            ms.Write(buffer, 0, read);
            if (ms.Length > MaxHeaderBytes)
                return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(431, "Request headers too large."));

            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }

        int totalRead = (int)ms.Length;
        byte[] raw = ms.GetBuffer();
        string headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
        string[] lines = headerText.Split(["\r\n"], StringSplitOptions.None);
        if (lines.Length == 0)
            return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(400, "Missing request line."));

        string[] requestLine = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2)
            return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(400, "Invalid HTTP request line."));

        string method = requestLine[0];
        string rawTarget = requestLine[1];
        int contentLength = 0;

        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var key = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                    return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(400, "Invalid Content-Length."));
            }
        }

        if (contentLength > MaxBodyBytes)
            return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(413, $"Body exceeds {MaxBodyBytes} bytes."));

        int bodyOffset = headerEnd + 4;
        int alreadyReadBody = Math.Max(0, totalRead - bodyOffset);
        var body = new byte[contentLength];
        if (alreadyReadBody > 0)
        {
            int copyLen = Math.Min(alreadyReadBody, contentLength);
            Buffer.BlockCopy(raw, bodyOffset, body, 0, copyLen);
            alreadyReadBody = copyLen;
        }

        while (alreadyReadBody < contentLength)
        {
            int read = await stream.ReadAsync(body.AsMemory(alreadyReadBody, contentLength - alreadyReadBody), token).ConfigureAwait(false);
            if (read <= 0)
                return new ParsedHttpRequest(null, null, null, null, BridgeHttpResponse.Error(400, "Truncated request body."));
            alreadyReadBody += read;
        }

        SplitPathAndQuery(rawTarget, out var path, out var query);
        return new ParsedHttpRequest(method, path, query, body, null);
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n' && data[i + 2] == (byte)'\r' && data[i + 3] == (byte)'\n')
                return i;
        }
        return -1;
    }

    private static void SplitPathAndQuery(string rawTarget, out string path, out Dictionary<string, string> query)
    {
        query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int qIdx = rawTarget.IndexOf('?');
        string rawPath = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
        path = Uri.UnescapeDataString(rawPath);

        if (qIdx < 0 || qIdx >= rawTarget.Length - 1)
            return;

        string qs = rawTarget[(qIdx + 1)..];
        foreach (var pair in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0)
            {
                query[Uri.UnescapeDataString(pair)] = "";
            }
            else
            {
                var k = Uri.UnescapeDataString(pair[..eq].Replace('+', ' '));
                var v = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                query[k] = v;
            }
        }
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, BridgeHttpResponse response, CancellationToken token)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(response.StatusCode).Append(' ').Append(ReasonPhrase(response.StatusCode)).Append("\r\n");
        sb.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(response.Body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n");
        if (response.ExtraHeaders != null)
        {
            foreach (var kv in response.ExtraHeaders)
            {
                sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            }
        }
        sb.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
        if (response.Body.Length > 0)
            await stream.WriteAsync(response.Body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int statusCode) => statusCode switch
    {
        200 => "OK",
        400 => "Bad Request",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Payload Too Large",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        504 => "Gateway Timeout",
        _ => "Status"
    };

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        actions.ResetInputLock();
        try { cts.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }

        while (updateQueue.TryDequeue(out var req))
            req.Completion.TrySetResult(BridgeHttpResponse.Error(503, "Debug bridge disposed."));
        while (drawQueue.TryDequeue(out var req))
            req.Completion.TrySetResult(BridgeHttpResponse.Error(503, "Debug bridge disposed."));

        try { acceptTask?.Wait(250); } catch { }
        cts.Dispose();
    }
}
#endif
