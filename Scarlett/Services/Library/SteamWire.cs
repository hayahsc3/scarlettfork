using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The little of protobuf's format that Steam's chat connection needs, written from the format's public description.
    /// Defaults (0, false, "") are left out, as protobuf does, unless a call says otherwise.
    /// </summary>
    internal sealed class ProtoWriter
    {
        private readonly MemoryStream _to = new();

        public byte[] ToArray() => _to.ToArray();

        private void Raw(ulong value)
        {
            while (value >= 0x80)
            {
                _to.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }
            _to.WriteByte((byte)value);
        }

        public ProtoWriter Number(int field, ulong value, bool always = false)
        {
            if (value == 0 && !always) return this;
            Raw((ulong)field << 3);
            Raw(value);
            return this;
        }

        public ProtoWriter Flag(int field, bool value) => Number(field, value ? 1UL : 0);

        public ProtoWriter Fixed64(int field, ulong value)
        {
            Raw(((ulong)field << 3) | 1);
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            _to.Write(bytes);
            return this;
        }

        public ProtoWriter Fixed32(int field, uint value)
        {
            Raw(((ulong)field << 3) | 5);
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            _to.Write(bytes);
            return this;
        }

        public ProtoWriter Bytes(int field, ReadOnlySpan<byte> value)
        {
            Raw(((ulong)field << 3) | 2);
            Raw((ulong)value.Length);
            _to.Write(value);
            return this;
        }

        public ProtoWriter Text(int field, string value) => value.Length == 0 ? this : Bytes(field, Encoding.UTF8.GetBytes(value));
    }

    /// <summary>A protobuf message's fields as they came; unknown ones are simply not asked for. A broken one throws <see cref="InvalidDataException"/>.</summary>
    internal sealed class ProtoFields
    {
        private readonly List<(int Field, int Kind, ulong Value, ReadOnlyMemory<byte> Bytes)> _fields = new();

        public ProtoFields(ReadOnlyMemory<byte> data)
        {
            var span = data.Span;
            int at = 0;
            while (at < span.Length)
            {
                ulong tag = Raw(span, ref at);
                int field = (int)(tag >> 3 & 0x1FFFFFFF), kind = (int)(tag & 7);
                switch (kind)
                {
                    case 0: _fields.Add((field, kind, Raw(span, ref at), default)); break;
                    case 1:
                        Need(span, at, 8);
                        _fields.Add((field, kind, BinaryPrimitives.ReadUInt64LittleEndian(span[at..]), default));
                        at += 8;
                        break;
                    case 5:
                        Need(span, at, 4);
                        _fields.Add((field, kind, BinaryPrimitives.ReadUInt32LittleEndian(span[at..]), default));
                        at += 4;
                        break;
                    case 2:
                        ulong length = Raw(span, ref at);
                        if (length > (ulong)(span.Length - at)) throw new InvalidDataException("a field longer than its message");
                        _fields.Add((field, kind, 0, data.Slice(at, (int)length)));
                        at += (int)length;
                        break;
                    default: throw new InvalidDataException("a field of an unknown kind");
                }
            }
        }

        private static void Need(ReadOnlySpan<byte> span, int at, int bytes)
        {
            if (span.Length - at < bytes) throw new InvalidDataException("a message cut short");
        }

        private static ulong Raw(ReadOnlySpan<byte> span, ref int at)
        {
            ulong value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                Need(span, at, 1);
                byte b = span[at++];
                if (shift < 64) value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return value;
            }
            throw new InvalidDataException("a number too long");
        }

        /// <summary>A number's last value, as protobuf has it; null when it isn't there.</summary>
        public ulong? Number(int field)
        {
            ulong? value = null;
            foreach (var f in _fields) if (f.Field == field && f.Kind != 2) value = f.Value;
            return value;
        }

        public bool Flag(int field) => Number(field) is > 0;

        public ReadOnlyMemory<byte>? Bytes(int field)
        {
            ReadOnlyMemory<byte>? value = null;
            foreach (var f in _fields) if (f.Field == field && f.Kind == 2) value = f.Bytes;
            return value;
        }

        public string? Text(int field) => Bytes(field) is { } bytes ? Encoding.UTF8.GetString(bytes.Span) : null;

        /// <summary>Every message in a repeated field.</summary>
        public IEnumerable<ProtoFields> Many(int field)
        {
            foreach (var f in _fields) if (f.Field == field && f.Kind == 2) yield return new ProtoFields(f.Bytes);
        }
    }

    /// <summary>One message on Steam's connection: its number, its header and its body.</summary>
    internal sealed record SteamFrame(uint Kind, ProtoFields Header, ReadOnlyMemory<byte> Body)
    {
        public const uint Multi = 1, ServiceNotice = 146, ServiceAnswer = 147, ServiceCall = 151, Heartbeat = 703, LogOff = 706,
            ChangeStatus = 716, LogOnAnswer = 751, LoggedOff = 757, LogOn = 5514;

        // The header's fields.
        public const int HeaderSteamId = 1, HeaderSession = 2, HeaderJobFrom = 10, HeaderJobTo = 11, HeaderJobName = 12, HeaderResult = 13, HeaderTransport = 17;

        private const uint Proto = 0x80000000;
        /// <summary>What a packed message may unpack to: far more than any conversation, far less than memory.</summary>
        private const int MostUnpacked = 16 * 1024 * 1024;

        /// <summary>The body's own fields.</summary>
        public ProtoFields Fields() => new(Body);

        /// <summary>The result in the header; without one, Steam means it failed (2).</summary>
        public int Result => (int)(Header.Number(HeaderResult) ?? 2);

        public static byte[] Write(uint kind, byte[] header, byte[] body)
        {
            var frame = new byte[8 + header.Length + body.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(frame, kind | Proto);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), (uint)header.Length);
            header.CopyTo(frame, 8);
            body.CopyTo(frame, 8 + header.Length);
            return frame;
        }

        /// <summary>The messages in what one websocket message brought, packed ones taken apart, in order.</summary>
        public static List<SteamFrame> Read(ReadOnlyMemory<byte> data)
        {
            var frames = new List<SteamFrame>();
            Read(data, frames, 0);
            return frames;
        }

        private static void Read(ReadOnlyMemory<byte> data, List<SteamFrame> into, int depth)
        {
            if (data.Length < 8) throw new InvalidDataException("a message without its header");
            uint kind = BinaryPrimitives.ReadUInt32LittleEndian(data.Span), header = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[4..]);
            if ((kind & Proto) == 0) return; // an older kind of message: none of them is about chat
            if (header > data.Length - 8) throw new InvalidDataException("a header longer than its message");
            var frame = new SteamFrame(kind & ~Proto, new ProtoFields(data.Slice(8, (int)header)), data[(8 + (int)header)..]);
            if (frame.Kind != Multi)
            {
                into.Add(frame);
                return;
            }
            if (depth > 3) throw new InvalidDataException("messages packed too deep");
            var fields = frame.Fields();
            var inner = fields.Bytes(2) ?? ReadOnlyMemory<byte>.Empty;
            if (fields.Number(1) is ulong size and > 0) inner = Unpack(inner, size);
            while (inner.Length > 0)
            {
                if (inner.Length < 4) throw new InvalidDataException("packed messages cut short");
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(inner.Span);
                if (length > inner.Length - 4) throw new InvalidDataException("packed messages cut short");
                Read(inner.Slice(4, (int)length), into, depth + 1);
                inner = inner[(4 + (int)length)..];
            }
        }

        private static ReadOnlyMemory<byte> Unpack(ReadOnlyMemory<byte> packed, ulong size)
        {
            if (size > MostUnpacked) throw new InvalidDataException("packed messages too long");
            using var gzip = new GZipStream(new MemoryStream(packed.ToArray()), CompressionMode.Decompress);
            var whole = new MemoryStream((int)size);
            var buffer = new byte[16 * 1024];
            for (int read; (read = gzip.Read(buffer)) > 0;)
            {
                whole.Write(buffer, 0, read);
                if (whole.Length > MostUnpacked) throw new InvalidDataException("packed messages too long");
            }
            return whole.ToArray();
        }
    }
}
