using System.Threading.Channels;

namespace Arte.Api.Usage;

/// <summary>Bounded queue. A full queue drops the new event and counts it; the request still returns 202.</summary>
public sealed class UsageEventQueue
{
    private readonly Channel<UsageEventRow> _channel;
    private long _dropped;

    public UsageEventQueue(IConfiguration config)
    {
        var capacity = config.GetValue("Usage:QueueCapacity", 4000);
        if (capacity < 100) capacity = 100;
        _channel = Channel.CreateBounded<UsageEventRow>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public ChannelReader<UsageEventRow> Reader => _channel.Reader;
    public long Dropped => Interlocked.Read(ref _dropped);

    public bool TryEnqueue(UsageEventRow row)
    {
        if (_channel.Writer.TryWrite(row)) return true;
        Interlocked.Increment(ref _dropped);
        return false;
    }
}
