using System.Threading.Channels;
using LibertyCore.Shared.World;

namespace LibertyCore.Shared.Ipc;

/// <summary>
/// Decouples Gateway network I/O from the World 20Hz simulation loop via bounded/unbounded channels.
/// </summary>
public sealed class WorldCommandChannel
{
    private readonly Channel<WorldCommand> _channel = Channel.CreateUnbounded<WorldCommand>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

    public ChannelWriter<WorldCommand> Writer => _channel.Writer;

    public ChannelReader<WorldCommand> Reader => _channel.Reader;
}
