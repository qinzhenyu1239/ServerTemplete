using DotNetty.Buffers;
using DotNetty.Codecs.Http.WebSockets;
using DotNetty.Transport.Channels.Embedded;
using Framework.Core.Net;

namespace GameServerTests.Net;

public sealed class NetworkBufferTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShortFrameReleasesOnlyInboundReference(bool gateway)
    {
        var channel = new EmbeddedChannel(new TcpSocketServerHandler(gateway));
        var buffer = PooledByteBufferAllocator.Default.Buffer(8);
        buffer.WriteInt(123);
        buffer.Retain();
        try
        {
            channel.WriteInbound(buffer);
            Assert.Equal(1, buffer.ReferenceCount);
        }
        finally
        {
            buffer.Release();
            channel.FinishAndReleaseAll();
        }
    }

    [Fact]
    public void ReadableSliceSkipsConsumedBytes()
    {
        var buffer = Unpooled.WrappedBuffer(new byte[] { 1, 2, 3, 4, 5 });
        try
        {
            var slice = buffer.Slice(1, 3);
            slice.ReadByte();
            Assert.Equal(new byte[] { 3, 4 }, TcpSocketServerHandler.ReadableSegment(slice).ToArray());
        }
        finally { buffer.Release(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BorrowedSendCopiesSliceAndOwnedSendWrapsPacket(bool web)
    {
        var channel = new EmbeddedChannel();
        var session = new IdSession { client = channel, isWebSocket = web };
        var bytes = new byte[] { 1, 2, 3, 4 };
        try
        {
            session.Send(bytes, 1, 2);
            bytes[1] = 9;
            session.SendOwned(bytes);
            IByteBuffer Read() => web ? channel.ReadOutbound<BinaryWebSocketFrame>().Content
                                      : channel.ReadOutbound<IByteBuffer>();
            var copy = Read();
            var owned = Read();
            try
            {
                Assert.Equal(new byte[] { 2, 3 }, TcpSocketServerHandler.ReadableSegment(copy).ToArray());
                Assert.Same(bytes, owned.Array);
                Assert.Equal(bytes.Length, owned.ReadableBytes);
            }
            finally { copy.Release(); owned.Release(); }
        }
        finally { channel.FinishAndReleaseAll(); }
    }
}
