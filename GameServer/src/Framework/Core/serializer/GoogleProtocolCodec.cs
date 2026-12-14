using Google.Protobuf;
using System;
using System.Collections.Generic;
using System.IO;

namespace Framework.Core.Serializer;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class WireMessageAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Field)]
internal sealed class WireFieldAttribute(int number) : Attribute
{
    public int Number { get; } = number;
}

// The build generates typed readers, writers and size calculations from WireField numbers.
public static partial class GoogleProtocolCodec
{
    public static bool TrySerialize(Message source, Stream stream, out string error)
    {
        try
        {
            using var output = new CodedOutputStream(stream, leaveOpen: true);
            WriteObject(output, source);
            output.Flush();
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    public static bool TryDeserialize(Type messageType, Stream stream, out Message message, out string error)
    {
        message = null;
        try
        {
            if (!typeof(Message).IsAssignableFrom(messageType))
                throw new InvalidDataException("Expected a registered game message.");
            message = (Message)ReadPayload(messageType, stream);
            error = null;
            return true;
        }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
    }

    internal static object ReadPayload(Type type, Stream stream)
    {
        using var input = new CodedInputStream(stream, leaveOpen: true);
        return ReadObject(input, type);
    }

    private static CodedInputStream Nested(CodedInputStream input) =>
        input.ReadBytes().CreateCodedInput();

    private static int EmbeddedSize(int length) => CodedOutputStream.ComputeLengthSize(length) + length;

    // Protobuf encodes a map<int32, int64> as repeated key/value messages.
    private static int Size(KeyValuePair<int, long> pair) =>
        2 + CodedOutputStream.ComputeInt32Size(pair.Key) + CodedOutputStream.ComputeInt64Size(pair.Value);

    private static void Write(CodedOutputStream output, KeyValuePair<int, long> pair)
    {
        output.WriteTag(1, WireFormat.WireType.Varint);
        output.WriteInt32(pair.Key);
        output.WriteTag(2, WireFormat.WireType.Varint);
        output.WriteInt64(pair.Value);
    }

    private static void ReadMap(CodedInputStream input, Dictionary<int, long> values)
    {
        int key = 0;
        long value = 0;
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            switch (tag)
            {
                case 8: key = input.ReadInt32(); break;
                case 16: value = input.ReadInt64(); break;
                default: input.SkipLastField(); break;
            }
        }
        values[key] = value;
    }
}
