// <summary>
// Drives a Local AI provider publication through the real Gateway client, setup transport and
// configuration transport over a loopback WebSocket. A cancelled publication still queued behind
// another frame must be withdrawn, not written after its owner returns; one already written must
// keep draining its late acknowledgement for the window after its write, and the shared connection
// must stay usable.
// </summary>
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenClaw.Connection;
using OpenClaw.Connection.NativeGateway;
using OpenClaw.Shared;
using OpenClaw.TestSupport;
using OpenClawTray.Services;

namespace OpenClaw.SetupEngine.Tests;

public sealed class LocalAiPublicationSendQueueTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly GatewayRecord Record = new()
    {
        Id = "native",
        Url = "ws://127.0.0.1:55060",
        IsLocal = true,
        NativePackageFamilyName = "OpenClawFoundation.OpenClawGateway_test",
        NativeRuntimeContract = NativeGatewayPackageClient.IsolatedContract,
    };
    private static readonly GatewayAiSetupRoute Route = new("native", "main", "authority",
        GatewayDashboardBinding.Capture(Record), new string('A', 64), "agent:main:main");
    private static readonly JsonElement Publication = JsonSerializer.SerializeToElement(
        new { models = new { providers = new { llamacpp = new { baseUrl = "http://127.0.0.1:18803/v1" } } } });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledPublicationIsWithdrawnWhileQueuedButDrainsOnceWritten(bool written)
    {
        await using var gateway = await LoopbackGateway.StartAsync();
        var transport = new GatewayAiSetupTransport(gateway.Client, () => Route);
        var configuration = new LocalAiGatewayRpcConfigurationTransport(
            NativeLocalAiGatewayTarget.Capture(Record, Route), transport)
        {
            CancelledPublicationDrain = written ? Deadline : TimeSpan.FromMilliseconds(200),
        };
        var journaled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        configuration.BeforeMutationDispatch = () => journaled.TrySetResult();
        var snapshot = await configuration.CaptureAsync(CancellationToken.None);
        using var owner = new CancellationTokenSource();
        if (!written)
            Assert.True(await gateway.SendLock.WaitAsync(Deadline));

        var apply = configuration.ApplyAsync(snapshot, Publication, owner.Token);
        if (written)
            await gateway.PatchReceived.WaitAsync(Deadline);
        else
            await journaled.Task.WaitAsync(Deadline);
        owner.Cancel();

        if (written)
        {
            // The frame is on the wire, so the owner drains its acknowledgement after cancelling.
            Assert.False(apply.IsCompleted);
            gateway.ReleasePatchReply();
            await apply.WaitAsync(Deadline);
            Assert.Equal("after-hash", configuration.LastConfirmedHash);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply.WaitAsync(Deadline));
            gateway.SendLock.Release();
        }
        // Sends on one client are written in order, so this read follows any queued publication.
        var read = await transport.RequestAsync("config.get", new { }, 5_000, CancellationToken.None);
        Assert.Equal("base-hash", read.GetProperty("hash").GetString());
        Assert.Equal(written ? ["config.get", "config.patch", "config.get"] : ["config.get", "config.get"],
            gateway.Methods);
    }

    [Fact]
    public async Task CancelledPublicationQueuedPastTheDrainWindowStillDrainsAfterItsWrite()
    {
        await using var gateway = await LoopbackGateway.StartAsync();
        var transport = new GatewayAiSetupTransport(gateway.Client, () => Route);
        var time = new ManualTimeProvider();
        var configuration = new LocalAiGatewayRpcConfigurationTransport(
            NativeLocalAiGatewayTarget.Capture(Record, Route), transport) { Time = time };
        var journaled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        configuration.BeforeMutationDispatch = () => journaled.TrySetResult();
        var snapshot = await configuration.CaptureAsync(CancellationToken.None);
        using var owner = new CancellationTokenSource();
        Assert.True(await gateway.SendLock.WaitAsync(Deadline));

        var apply = configuration.ApplyAsync(snapshot, Publication, owner.Token);
        await journaled.Task.WaitAsync(Deadline);
        // The frame waits behind another send for longer than the whole drain window, then is written.
        time.Advance(configuration.CancelledPublicationDrain + TimeSpan.FromSeconds(1));
        gateway.SendLock.Release();
        await gateway.PatchReceived.WaitAsync(Deadline);
        owner.Cancel();
        gateway.ReleasePatchReply();

        // The drain window starts at the write, as a reply timeout does, so the late acknowledgement lands.
        await apply.WaitAsync(Deadline);
        Assert.Equal("after-hash", configuration.LastConfirmedHash);
    }

    [Fact]
    public async Task PublicationCancelledWhileItsReceiptIsJournaledIsACancellation()
    {
        await using var gateway = await LoopbackGateway.StartAsync();
        var transport = new GatewayAiSetupTransport(gateway.Client, () => Route);
        var configuration = new LocalAiGatewayRpcConfigurationTransport(
            NativeLocalAiGatewayTarget.Capture(Record, Route), transport);
        var snapshot = await configuration.CaptureAsync(CancellationToken.None);
        using var owner = new CancellationTokenSource();
        // The owner cancels after the dispatch check, so the send refuses the frame before it is queued.
        configuration.BeforeMutationDispatch = owner.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => configuration.ApplyAsync(snapshot, Publication, owner.Token));
        var read = await transport.RequestAsync("config.get", new { }, 5_000, CancellationToken.None);
        Assert.Equal("base-hash", read.GetProperty("hash").GetString());
        Assert.Equal(["config.get", "config.get"], gateway.Methods);
    }

    // The peer keeps the connection open but stops reading inside the publication frame, so the write
    // blocks on a full buffer. Stopping its owner must abort that write and its socket, not hold Stop for
    // the drain window, and leave the publication unconfirmed for recovery instead of writing it again.
    [Fact]
    public async Task StoppingAPublicationWhoseWriteStalledAbortsTheSocketAndLeavesItUnconfirmed()
    {
        await using var gateway = await LoopbackGateway.StartAsync();
        var transport = new GatewayAiSetupTransport(gateway.Client, () => Route);
        var configuration = new LocalAiGatewayRpcConfigurationTransport(
            NativeLocalAiGatewayTarget.Capture(Record, Route), transport)
        {
            // Longer than the wait below, so only an aborted write can end the publication in time.
            CancelledPublicationDrain = StalledDrain,
        };
        var snapshot = await configuration.CaptureAsync(CancellationToken.None);
        var socket = gateway.ClientSocket;
        await gateway.FillPeerBuffersAsync();
        using var owner = new CancellationTokenSource();

        var apply = configuration.ApplyAsync(snapshot, Publication, owner.Token);
        Assert.True(SpinWait.SpinUntil(() => gateway.SendLock.CurrentCount == 0, Deadline));
        // test-timing-exception: the frame write starts microseconds after the send lock; no hook marks it.
        await Task.Delay(WriteStartGrace);
        Assert.False(apply.IsCompleted);
        owner.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply.WaitAsync(Deadline));
        Assert.Equal(WebSocketState.Aborted, socket.State);
        Assert.Equal(1, gateway.SendLock.CurrentCount);
        Assert.Null(configuration.LastConfirmedHash);
        Assert.False(configuration.UnresolvedPublication?.IsCompleted ?? true);
        Assert.Equal(["config.get"], gateway.Methods);
    }

    // Without cancellation, a publication write that outlasts its request bound aborts the socket.
    [Fact]
    public async Task PublicationWriteStalledPastItsBoundAbortsTheSocket()
    {
        await using var gateway = await LoopbackGateway.StartAsync();
        var socket = gateway.ClientSocket;
        await gateway.FillPeerBuffersAsync();
        using var neverCancelled = new CancellationTokenSource();

        var send = gateway.Client.SendWizardRequestAsync(
            "config.patch", new { raw = Publication.GetRawText() }, StalledWriteBoundMs, neverCancelled.Token);

        // A write that completed would instead time out waiting for the reply.
        await Assert.ThrowsAsync<GatewayConnectionLostException>(() => send.WaitAsync(Deadline));
        Assert.Equal(WebSocketState.Aborted, socket.State);
        Assert.Equal(1, gateway.SendLock.CurrentCount);
        Assert.Empty(gateway.Methods);
    }

    private static readonly TimeSpan StalledDrain = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WriteStartGrace = TimeSpan.FromMilliseconds(500);
    private const int StalledWriteBoundMs = 1_000;
    // Windows accepts one send of any size into a socket buffer that still has room, so a frame larger
    // than one server read is written first and fills the buffers; the next write then blocks.
    private const int PeerBufferFillBytes = 16 * 1024 * 1024;

    private sealed class LoopbackGateway : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly string _identity;
        private readonly SemaphoreSlim _serverSend = new(1, 1);
        private readonly List<string> _methods = [];
        private readonly TaskCompletionSource _patchReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _patchReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _writeStalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _stallInsideLargeFrames;
        private WebSocket? _server;

        private LoopbackGateway(TcpListener listener, string identity)
        {
            _listener = listener;
            _identity = identity;
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Client = new OpenClawGatewayClient($"ws://127.0.0.1:{port}/", "test-token", null, identityPath: identity);
        }

        public OpenClawGatewayClient Client { get; }
        public Task PatchReceived => _patchReceived.Task;
        public void ReleasePatchReply() => _patchReply.TrySetResult();
        public SemaphoreSlim SendLock => (SemaphoreSlim)typeof(WebSocketClientBase)
            .GetField("_sendLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Client)!;
        public WebSocket ClientSocket => (WebSocket)typeof(WebSocketClientBase)
            .GetField("_webSocket", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Client)!;
        public string[] Methods { get { lock (_methods) return [.. _methods]; } }
        // The peer stops reading inside a frame larger than one read while the connection stays open.
        // That frame is written outside the client's send queue, so the next queued write blocks.
        public async Task FillPeerBuffersAsync()
        {
            _stallInsideLargeFrames = true;
            Assert.True(await SendLock.WaitAsync(Deadline));
            try
            {
                var fill = new byte[PeerBufferFillBytes];
                Array.Fill(fill, (byte)'x');
                await ClientSocket.SendAsync(fill, WebSocketMessageType.Text, true, CancellationToken.None)
                    .WaitAsync(Deadline);
            }
            finally { SendLock.Release(); }
            await _writeStalled.Task.WaitAsync(Deadline);
        }

        public static async Task<LoopbackGateway> StartAsync()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            // A small receive window lets a peer that stops reading block a sub-megabyte frame write.
            listener.Server.ReceiveBufferSize = 8 * 1024;
            listener.Start();
            var identity = Path.Combine(Path.GetTempPath(), "openclaw-publication-queue-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(identity);
            var gateway = new LoopbackGateway(listener, identity);
            var accept = AcceptAsync(listener);
            await gateway.Client.ConnectAsync();
            gateway._server = await accept.WaitAsync(Deadline);
            _ = gateway.ServeAsync();
            gateway.MarkHandshakeReady();
            return gateway;
        }

        private static async Task<WebSocket> AcceptAsync(TcpListener listener)
        {
            var stream = (await listener.AcceptTcpClientAsync()).GetStream();
            // Read the upgrade one byte at a time so no frame bytes are consumed with it.
            var request = new StringBuilder();
            var one = new byte[1];
            while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                if (await stream.ReadAsync(one) == 0) throw new IOException("The client closed during the upgrade.");
                request.Append((char)one[0]);
            }
            var key = request.ToString().Split("\r\n")
                .First(line => line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                .Split(':', 2)[1].Trim();
            var accept = Convert.ToBase64String(SHA1.HashData(
                Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n" +
                "Connection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"));
            return WebSocket.CreateFromStream(stream,
                new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = Timeout.InfiniteTimeSpan });
        }

        // The loopback peer sends no challenge, so mark the open socket ready as the handshake would.
        private void MarkHandshakeReady()
        {
            var generation = typeof(WebSocketClientBase).GetProperty("CurrentConnectionGeneration",
                BindingFlags.NonPublic | BindingFlags.Instance)!;
            void Set(string name, object value) => typeof(OpenClawGatewayClient)
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Client, value);
            Set("_mainSessionKeyIsCanonical", true);
            Set("_mainSessionKey", "agent:main:main");
            Set("_handshakeConnectionGeneration", (long)generation.GetValue(Client)!);
            Set("_hasHandshakeSnapshot", true);
            Set("_advertisedServerMethods", new[] { "config.get", "config.patch" });
            Set("_grantedOperatorScopes", new[] { "operator.admin" });
        }

        private async Task ServeAsync()
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (_server!.State == WebSocketState.Open)
                {
                    var text = new StringBuilder();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _server.ReceiveAsync(buffer, CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close) return;
                        if (!result.EndOfMessage && _stallInsideLargeFrames)
                        {
                            // Keep the connection open but never read again, so the client's write fills the buffers.
                            _writeStalled.TrySetResult();
                            await _disposed.Task;
                            return;
                        }
                        text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    } while (!result.EndOfMessage);
                    using var frame = JsonDocument.Parse(text.ToString());
                    if (!frame.RootElement.TryGetProperty("method", out var method)) continue;
                    var id = frame.RootElement.GetProperty("id").GetString()!;
                    lock (_methods) _methods.Add(method.GetString()!);
                    if (method.GetString() == "config.patch")
                    {
                        _patchReceived.TrySetResult();
                        _ = _patchReply.Task.ContinueWith(
                            _ => ReplyAsync(id, new { hash = "after-hash" }), TaskScheduler.Default).Unwrap();
                    }
                    else
                        await ReplyAsync(id, new { hash = "base-hash", config = new { }, valid = true });
                }
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
        }

        private async Task ReplyAsync(string id, object payload)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "res", id, ok = true, payload }));
            await _serverSend.WaitAsync();
            try { await _server!.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException) { }
            finally { _serverSend.Release(); }
        }

        public ValueTask DisposeAsync()
        {
            _disposed.TrySetResult();
            Client.Dispose();
            _server?.Dispose();
            _listener.Stop();
            try { Directory.Delete(_identity, true); } catch (IOException) { }
            return ValueTask.CompletedTask;
        }
    }
}
