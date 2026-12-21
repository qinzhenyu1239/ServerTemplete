namespace Game.Datas.Messages
{
    // Fingerprint the original protobuf bytes, excluding only clocks refreshed by 207.
    // Zero denotes an uncacheable response. This is not an authorization check.
    internal static class ReconnectFingerprint
    {
        internal static long Compute(int command, byte[] bytes, int offset, int count)
        {
            uint clock = command switch { 26 => 88u, 111 => 32u, 139 => 24u, _ => 0u };
            long hash = unchecked((long)14695981039346656037UL);
            using var input = new Google.Protobuf.CodedInputStream(bytes, offset, count);
            long start = input.Position;
            bool success = false;
            while (!input.IsAtEnd)
            {
                int from = (int)(input.Position - start);
                uint tag = input.ReadTag();
                if (tag == 8) success = input.ReadInt32() == 1;
                else input.SkipLastField();
                if (tag == clock) continue;
                int end = (int)(input.Position - start);
                for (int i = from; i < end; i++)
                    hash = unchecked((hash ^ bytes[offset + i]) * 1099511628211L);
            }
            return success ? (hash == 0 ? 1 : hash) : 0;
        }
    }
}
