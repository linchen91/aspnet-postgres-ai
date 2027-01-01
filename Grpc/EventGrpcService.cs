using aspnet_postgres_ai.Models;
using AspnetPostgres.V1;
using Grpc.Core;
using ProtoEvent = AspnetPostgres.V1.Event;

namespace aspnet_postgres_ai.Grpc
{
    public sealed class EventGrpcService : EventService.EventServiceBase
    {
        private readonly SharedGrpcServices _shared;

        public EventGrpcService(SharedGrpcServices shared)
        {
            _shared = shared;
        }

        public override async Task<ProtoEvent> PublishEvent(
            PublishEventRequest request, ServerCallContext context)
        {
            var dto = new EventInDto
            {
                DeviceId = request.DeviceId,
                DeviceName = request.DeviceName,
                Status = request.Status,
                Type = request.Type,
                EventTime = request.HasEventTime ? request.EventTime : null
            };
            var result = await _shared.Events.PublishAsync(dto, context.CancellationToken);
            return ToProto(result);
        }

        public override async Task WatchEvents(
            WatchEventsRequest request,
            IServerStreamWriter<EventStreamMessage> responseStream,
            ServerCallContext context)
        {
            using var subscription = _shared.Broadcaster.Subscribe();
            try
            {
                var snapshot = await _shared.Events.GetLatestAsync(context.CancellationToken);
                var snapshotMessage = new EventStreamMessage
                {
                    Snapshot = new EventSnapshot()
                };
                snapshotMessage.Snapshot.Events.AddRange(snapshot.Select(ToProto));
                await responseStream.WriteAsync(snapshotMessage);

                while (!context.CancellationToken.IsCancellationRequested)
                {
                    var waitRead = subscription.Reader.WaitToReadAsync(context.CancellationToken).AsTask();
                    var timeout = Task.Delay(TimeSpan.FromSeconds(30), context.CancellationToken);
                    var completed = await Task.WhenAny(waitRead, timeout);

                    if (completed == waitRead)
                    {
                        if (!await waitRead)
                        {
                            break;
                        }

                        while (subscription.Reader.TryRead(out var evt))
                        {
                            await responseStream.WriteAsync(new EventStreamMessage
                            {
                                Event = ToProto(evt)
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            catch (IOException)
            {
                // Client disconnected while streaming.
            }
        }

        private static ProtoEvent ToProto(EventDto evt) => new()
        {
            DeviceId = evt.DeviceId,
            DeviceName = evt.DeviceName,
            Status = evt.Status,
            Type = evt.Type,
            EventTime = evt.EventTime
        };
    }
}
