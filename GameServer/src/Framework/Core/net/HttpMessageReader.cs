using System;
using System.Reflection;
using System.Text;
using DotNetty.Codecs.Http;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Framework.Core.Net
{
    // Reads Base64-encoded game packets only. Raw HTTP endpoints use their own body format.
    internal static class HttpMessageReader
    {
        private static class Metadata<T> where T : Message
        {
            internal static readonly MessageMeta Value = typeof(T).GetCustomAttribute<MessageMeta>();
        }

        public static T Read<T>(IFullHttpRequest request, int maxBytes = int.MaxValue,
            bool postOnly = false, bool strictModule = false) where T : Message =>
            Read<T>(request, out _, maxBytes, postOnly, strictModule);

        public static T Read<T>(IFullHttpRequest request, out long routeTag, int maxBytes = int.MaxValue,
            bool postOnly = false, bool strictModule = false) where T : Message
        {
            routeTag = 0;
            if (request?.Content == null || (postOnly && !HttpMethod.Post.Equals(request.Method))) return null;
            int length = request.Content.ReadableBytes;
            if (length <= 0 || length > maxBytes) return null;

            string body = request.Content.ToString(request.Content.ReaderIndex, length, Encoding.UTF8);
            byte[] packet;
            try { packet = Convert.FromBase64String(body); }
            catch (FormatException) { return null; }
            if (packet.Length < ProtocolPacketLayout.HeaderLength) return null;

            short module = UtilsHelper.ReadShortLE(packet, ProtocolPacketLayout.ModuleOffset);
            // Legacy clients may put the machine ID in the upper byte.
            if (!strictModule) module = (short)(module & 0xff);
            short command = UtilsHelper.ReadShortLE(packet, ProtocolPacketLayout.CommandOffset);
            var expected = Metadata<T>.Value;
            if (expected == null || module != expected.module || command != expected.cmd) return null;

            var message = SerializerHelper.PbDecode(module, command, packet, ProtocolPacketLayout.HeaderLength,
                packet.Length - ProtocolPacketLayout.HeaderLength) as T;
            if (message != null) routeTag = UtilsHelper.ReadLongLE(packet, ProtocolPacketLayout.RouteTagOffset);
            return message;
        }
    }
}
