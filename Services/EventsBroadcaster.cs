using System.Threading.Channels;
using aspnet_postgres_ai.Models;

namespace aspnet_postgres_ai.Services
{
    /// <summary>
    /// In-memory pub/sub for device events. Connected <c>/api/events/stream</c>
    /// clients receive a push only when <c>POST /api/events</c> actually changes
    /// data, so they do not poll <c>GET /api/events</c>.
    /// </summary>
    public sealed class EventsBroadcaster
    {
        private readonly object _gate = new();
        private readonly List<Channel<EventDto>> _subscribers = new();

        public Subscription Subscribe()
        {
            var channel = Channel.CreateUnbounded<EventDto>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });
            lock (_gate)
            {
                _subscribers.Add(channel);
            }
            return new Subscription(this, channel);
        }

        public void Publish(EventDto evt)
        {
            lock (_gate)
            {
                foreach (var subscriber in _subscribers)
                {
                    subscriber.Writer.TryWrite(evt);
                }
            }
        }

        private void Unsubscribe(Channel<EventDto> channel)
        {
            lock (_gate)
            {
                _subscribers.Remove(channel);
            }
            channel.Writer.TryComplete();
        }

        public sealed class Subscription : IDisposable
        {
            private readonly EventsBroadcaster _owner;
            private readonly Channel<EventDto> _channel;
            private int _disposed;

            internal Subscription(EventsBroadcaster owner, Channel<EventDto> channel)
            {
                _owner = owner;
                _channel = channel;
            }

            public ChannelReader<EventDto> Reader => _channel.Reader;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _owner.Unsubscribe(_channel);
                }
            }
        }
    }
}
