using System;
using System.IO;

namespace Framework.Core.Serializer
{
    public class SerializerHelper {
        private static NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        static public byte[] PBEncoder(Message msg) {
            using var stream = new MemoryStream();
            if (GoogleProtocolCodec.TrySerialize(msg, stream, out string error)) return stream.ToArray();
            logger.Error(error);
            return null;
        }

        static public Message PbDecode(short module, short cmd, byte[] body, int offset, int count) {

            if (body == null || offset < 0 || count < 0 || offset > body.Length - count ||
                !MessageFactory.Instance.GetMessage(module, cmd, out Type msgType)) return null;
            using var stream = new MemoryStream(body, offset, count, writable: false);
            return GoogleProtocolCodec.TryDeserialize(msgType, stream, out Message message, out _)
                ? message : null;
        }
    }
}
