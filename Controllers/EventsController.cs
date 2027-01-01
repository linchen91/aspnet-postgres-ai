using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using aspnet_postgres_ai.Helpers;
using aspnet_postgres_ai.Models;
using aspnet_postgres_ai.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace aspnet_postgres_ai.Controllers
{
    [Route("api/events")]
    [Route("events")]
    [ApiController]
    [Authorize]
    public class EventsController : ControllerBase
    {
        private const int HeartbeatSeconds = 15;

        private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private readonly DZServiceDBContext _context;
        private readonly EventsService _events;
        private readonly IConfiguration _configuration;

        public EventsController(DZServiceDBContext context, EventsService events, IConfiguration configuration)
        {
            _context = context;
            _events = events;
            _configuration = configuration;
        }

        [HttpGet]
        public async Task<ActionResult<IEnumerable<EventDto>>> Get()
        {
            var latest = await _events.GetLatestAsync(HttpContext.RequestAborted);
            return Ok(latest);
        }

        /// <summary>
        /// Live event stream as Server-Sent Events. Sends a <c>snapshot</c> on
        /// connect and an <c>event</c> frame whenever an event actually changes,
        /// so clients do not need to poll <c>GET /api/events</c>.
        /// </summary>
        [HttpGet("stream")]
        public async Task<IActionResult> Stream(CancellationToken cancellationToken)
        {
            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "text/event-stream; charset=utf-8";
            Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            Response.Headers.Connection = "keep-alive";
            Response.Headers["X-Accel-Buffering"] = "no";
            HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            // Subscribe before reading the snapshot so changes made while the
            // snapshot query runs are not missed.
            using var subscription = _events.Broadcaster.Subscribe();

            try
            {
                var latest = await _events.GetLatestAsync(cancellationToken);
                await WriteSseAsync("snapshot", new { events = latest }, cancellationToken);

                while (!cancellationToken.IsCancellationRequested)
                {
                    var waitRead = subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
                    var heartbeat = Task.Delay(TimeSpan.FromSeconds(HeartbeatSeconds), cancellationToken);
                    var completed = await Task.WhenAny(waitRead, heartbeat);

                    if (completed == waitRead)
                    {
                        if (!await waitRead)
                        {
                            break;
                        }

                        while (subscription.Reader.TryRead(out var evt))
                        {
                            await WriteSseAsync("event", evt, cancellationToken);
                        }
                    }
                    else
                    {
                        await WriteSseAsync("ping", new
                        {
                            ts = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        }, cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            catch (IOException)
            {
                // Client disconnected while the response was being written.
            }

            return new EmptyResult();
        }

        /// <summary>
        /// WebSocket event endpoint matching the Python reference app's
        /// <c>/events/ws?token=&lt;jwt&gt;</c>. Sends a <c>snapshot</c> message on
        /// connect, an <c>event</c> message on every publish, and answers a text
        /// <c>ping</c> with <c>{"kind":"pong","time":"..."}</c>. Missing or invalid
        /// tokens close the socket with code <c>4401</c>.
        /// </summary>
        [AllowAnonymous]
        [HttpGet("ws")]
        public async Task WebSocket(CancellationToken cancellationToken)
        {
            if (!HttpContext.WebSockets.IsWebSocketRequest)
            {
                Response.StatusCode = StatusCodes.Status400BadRequest;
                await Response.WriteAsync("Expected a WebSocket request.", cancellationToken);
                return;
            }

            using var socket = await HttpContext.WebSockets.AcceptWebSocketAsync();

            var token = Request.Query["token"].ToString();
            var account = string.Empty;
            var validToken = JwtTokenHelper.TryValidateToken(_configuration, token, out account);
            if (validToken)
            {
                try
                {
                    validToken = await _context.Users.AsNoTracking()
                        .AnyAsync(u => u.Account == account, cancellationToken);
                }
                catch (Exception)
                {
                    validToken = false;
                }
            }

            if (!validToken)
            {
                await CloseQuietlyAsync(socket, (WebSocketCloseStatus)4401, "Unauthorized");
                return;
            }

            // Subscribe before reading the snapshot so changes made while the
            // snapshot query runs are not missed.
            using var subscription = _events.Broadcaster.Subscribe();
            using var sendLock = new SemaphoreSlim(1, 1);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var linkedToken = linked.Token;

            try
            {
                var snapshot = await _events.GetLatestAsync(linkedToken);
                await SendJsonAsync(socket, new { kind = "snapshot", payload = snapshot }, sendLock, linkedToken);

                var receiveTask = ReceiveLoopAsync(socket, sendLock, linkedToken);
                var broadcastTask = BroadcastLoopAsync(socket, subscription.Reader, sendLock, linkedToken);

                await Task.WhenAny(receiveTask, broadcastTask);
                linked.Cancel();

                try
                {
                    await Task.WhenAll(receiveTask, broadcastTask);
                }
                catch (Exception)
                {
                    // One side ended/cancelled; the connection is closing.
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            catch (WebSocketException)
            {
                // Client disconnected or sent an invalid frame.
            }
            catch (IOException)
            {
                // Client disconnected while writing.
            }
            finally
            {
                if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                {
                    await CloseQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "Closing");
                }
            }
        }

        [HttpPost]
        public async Task<ActionResult<EventDto>> Post([FromBody] EventInDto dto)
        {
            var result = await _events.PublishAsync(dto, HttpContext.RequestAborted);
            return Ok(result);
        }

        private static async Task ReceiveLoopAsync(
            WebSocket socket, SemaphoreSlim sendLock, CancellationToken cancellationToken)
        {
            var buffer = new byte[4096];
            using var message = new MemoryStream();

            while (!cancellationToken.IsCancellationRequested &&
                   socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (socket.State == WebSocketState.CloseReceived)
                    {
                        await CloseQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "Closing");
                    }
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue;
                }

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);

                if (text == "ping")
                {
                    await SendJsonAsync(
                        socket,
                        new { kind = "pong", time = EventsService.NowString() },
                        sendLock,
                        cancellationToken);
                }
            }
        }

        private static async Task BroadcastLoopAsync(
            WebSocket socket,
            System.Threading.Channels.ChannelReader<EventDto> reader,
            SemaphoreSlim sendLock,
            CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested &&
                   socket.State == WebSocketState.Open)
            {
                if (!await reader.WaitToReadAsync(cancellationToken))
                {
                    break;
                }

                while (reader.TryRead(out var evt))
                {
                    await SendJsonAsync(
                        socket,
                        new { kind = "event", payload = evt },
                        sendLock,
                        cancellationToken);
                }
            }
        }

        private static async Task SendJsonAsync(
            WebSocket socket, object payload, SemaphoreSlim sendLock, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload, SseJson);
            var bytes = Encoding.UTF8.GetBytes(json);
            await sendLock.WaitAsync(cancellationToken);
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket.SendAsync(
                        new ArraySegment<byte>(bytes),
                        WebSocketMessageType.Text,
                        endOfMessage: true,
                        cancellationToken);
                }
            }
            finally
            {
                sendLock.Release();
            }
        }

        private static async Task CloseQuietlyAsync(
            WebSocket socket, WebSocketCloseStatus status, string description)
        {
            try
            {
                if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(status, description, CancellationToken.None);
                }
            }
            catch (Exception)
            {
                // Ignore close errors on an already broken connection.
            }
        }

        private async Task WriteSseAsync(string eventName, object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload, SseJson);
            var frame = $"event: {eventName}\ndata: {json}\n\n";
            await Response.WriteAsync(frame, cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }
}
