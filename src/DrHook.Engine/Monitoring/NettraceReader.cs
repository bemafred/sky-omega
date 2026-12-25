// Reads an EventPipe session's stream, the nettrace format, block by block.
//
// Why not TraceEvent, which the snapshot uses: it passes an event on only once a later one shows that nothing older can
// come, and keeps the newest events until then. At a debugger's stop nothing later comes, so the last collection before
// the stop would always be missing (probe 133). This reader gives each block's events as soon as the block is there; the
// caller sorts them by their timestamps.
//
// The format: https://github.com/microsoft/perfview/blob/main/src/TraceEvent/EventPipe/NetTraceFormat_v5.md. The client
// asks the runtime for version 4 of it. "Nettrace", then "!FastSerialization.1" with its length, then objects: a tag, a
// type (version, oldest reader, name), a payload, a tag. The Trace object's clock, the metadata blocks, the event blocks and
// the sequence points are read; any other block states its size and is passed over.
//
// A target that writes faster than its buffer is emptied loses events, and the runtime writes no event to say so. It numbers
// each thread's events, the lost ones too, so a gap in a thread's numbers is what was lost. A sequence point gives every
// thread's last number, which shows the events lost after the last one that came (probe 156).

using System.Buffers.Binary;
using System.Text;

namespace SkyOmega.DrHook.Engine.Monitoring;

/// <summary>One event of a trace: which provider's, its id there, when (in ticks of <see cref="NettraceReader.Frequency"/>,
/// the clock <see cref="System.Diagnostics.Stopwatch"/> reads on the same machine), and its payload.</summary>
internal readonly record struct NettraceEvent(string Provider, int EventId, long Timestamp, ReadOnlyMemory<byte> Payload);

/// <summary>Reads a nettrace stream as it is written. Not thread-safe: one thread reads.</summary>
internal sealed class NettraceReader(Stream stream)
{
    private const byte NullReference = 1, BeginPrivateObject = 5, EndObject = 6;

    // The runtime writes blocks of about 100 KB. A size past this is a stream misread, not a block.
    private const int LargestBlock = 16 * 1024 * 1024;

    private readonly Dictionary<int, (string Provider, int EventId)> _metadata = [];
    private readonly byte[] _small = new byte[48];
    // By the thread that wrote: the number of its last event read, and the highest read since the last sequence point. They differ
    // when the system has given a new thread, which numbers from 1, the id of one that ended.
    private readonly Dictionary<ulong, (uint Last, uint Highest)> _numbers = [];
    private long _position;
    private bool _started;

    /// <summary>The timestamps' ticks per second; 0 until the first block has been read.</summary>
    public long Frequency { get; private set; }

    /// <summary>How many events the target has lost since the trace began, as far as what has been read shows: a loss shows at
    /// the thread's next event, or at a sequence point.</summary>
    public long EventsLost { get; private set; }

    /// <summary>Read the next object, waiting for it, and add its events, if it has any, to <paramref name="events"/> in
    /// the order written: sorted for each thread, not across threads. False at the trace's end.</summary>
    /// <exception cref="InvalidDataException">The stream is not a nettrace of a version this reader knows.</exception>
    /// <exception cref="EndOfStreamException">The stream ended inside an object: the target ended or was killed.</exception>
    public bool ReadBlock(List<NettraceEvent> events)
    {
        if (!_started) ReadStart();
        byte tag = ReadByte();
        if (tag == NullReference) return false;
        Expect(tag, BeginPrivateObject);
        Expect(ReadByte(), BeginPrivateObject);
        Expect(ReadByte(), NullReference);
        int version = ReadInt32();
        int oldestReader = ReadInt32();
        string type = ReadName();
        Expect(ReadByte(), EndObject);

        if (type == "Trace")
        {
            if (oldestReader > 4) throw new InvalidDataException($"nettrace version {version} needs a reader of version {oldestReader}; this one reads 4");
            Fill(_small.AsSpan(0, 48));
            Frequency = BinaryPrimitives.ReadInt64LittleEndian(_small.AsSpan(24));
        }
        else
        {
            int size = ReadInt32();
            if (size is < 0 or > LargestBlock) throw new InvalidDataException($"a {type} of {size} bytes");
            int padding = (int)(-_position & 3);
            Fill(_small.AsSpan(0, padding));
            byte[] block = new byte[size];
            Fill(block);
            if (type == "MetadataBlock") ReadEvents(block, null);
            else if (type == "EventBlock") ReadEvents(block, events);
            else if (type == "SPBlock") ReadSequencePoint(block);
        }
        Expect(ReadByte(), EndObject);
        return true;
    }

    // The two kinds of block have one layout. A metadata block's payloads name the events that event blocks refer to.
    private void ReadEvents(byte[] block, List<NettraceEvent>? events)
    {
        int headerSize = BinaryPrimitives.ReadInt16LittleEndian(block);
        bool compressed = (BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(2)) & 1) != 0;
        if (!compressed) throw new InvalidDataException("a block without header compression, which the runtime has not written since .NET Core 3.0");
        int at = headerSize, metadataId = 0, payloadSize = 0;
        long timestamp = 0;
        uint number = 0;
        ulong writer = 0;
        while (at < block.Length)
        {
            byte flags = block[at++];
            if ((flags & 1) != 0) metadataId = (int)ReadVariable(block, ref at);
            if ((flags & 2) != 0)
            {
                number += (uint)ReadVariable(block, ref at);
                writer = ReadVariable(block, ref at);
                ReadVariable(block, ref at);                    // processor
            }
            if (metadataId != 0) number++;                      // a metadata block's have no number
            if ((flags & 4) != 0) ReadVariable(block, ref at);  // thread
            if ((flags & 8) != 0) ReadVariable(block, ref at);  // stack
            timestamp += (long)ReadVariable(block, ref at);
            if ((flags & 16) != 0) at += 16;                    // activity
            if ((flags & 32) != 0) at += 16;                    // related activity
            if ((flags & 128) != 0) payloadSize = (int)ReadVariable(block, ref at);
            if (payloadSize < 0 || at + payloadSize > block.Length) throw new InvalidDataException($"an event of {payloadSize} bytes at {at} of a block of {block.Length}");
            if (events is null) { ReadMetadata(block.AsSpan(at, payloadSize)); at += payloadSize; continue; }
            CountLost(writer, number);
            if (_metadata.TryGetValue(metadataId & 0x7FFFFFFF, out (string Provider, int EventId) known))
                events.Add(new NettraceEvent(known.Provider, known.EventId, timestamp, block.AsMemory(at, payloadSize)));
            at += payloadSize;
        }
    }

    private void CountLost(ulong writer, uint number)
    {
        (uint last, uint highest) = _numbers.GetValueOrDefault(writer);
        if (number <= last) last = 0; // a new thread with an ended one's id
        EventsLost += number - last - 1;
        _numbers[writer] = (number, Math.Max(highest, number));
    }

    private void ReadSequencePoint(ReadOnlySpan<byte> block)
    {
        int threads = BinaryPrimitives.ReadInt32LittleEndian(block[8..]); // after its timestamp
        for (int at = 12; threads > 0; threads--, at += 12)
        {
            ulong writer = BinaryPrimitives.ReadUInt64LittleEndian(block[at..]);
            uint number = BinaryPrimitives.ReadUInt32LittleEndian(block[(at + 8)..]);
            uint highest = _numbers.GetValueOrDefault(writer).Highest;
            if (number > highest) EventsLost += number - highest;
            _numbers[writer] = (number, number);
        }
    }

    private void ReadMetadata(ReadOnlySpan<byte> payload)
    {
        int id = BinaryPrimitives.ReadInt32LittleEndian(payload);
        ReadOnlySpan<byte> name = payload[4..];
        int length = 0;
        while (name[length] != 0 || name[length + 1] != 0) length += 2;
        _metadata[id] = (Encoding.Unicode.GetString(name[..length]), BinaryPrimitives.ReadInt32LittleEndian(name[(length + 2)..]));
    }

    private void ReadStart()
    {
        Fill(_small.AsSpan(0, 8));
        if (!_small.AsSpan(0, 8).SequenceEqual("Nettrace"u8)) throw new InvalidDataException("the stream does not start with \"Nettrace\"");
        if (ReadName() != "!FastSerialization.1") throw new InvalidDataException("the stream's serialization is not \"!FastSerialization.1\"");
        _started = true;
    }

    private string ReadName()
    {
        int length = ReadInt32();
        if (length < 0 || length > _small.Length) throw new InvalidDataException($"a name of {length} bytes");
        Fill(_small.AsSpan(0, length));
        return Encoding.UTF8.GetString(_small, 0, length);
    }

    private static ulong ReadVariable(byte[] block, ref int at)
    {
        ulong value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            byte b = block[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException("a variable-length number of more than 10 bytes");
    }

    private int ReadInt32() { Fill(_small.AsSpan(0, 4)); return BinaryPrimitives.ReadInt32LittleEndian(_small); }

    private byte ReadByte() { Fill(_small.AsSpan(0, 1)); return _small[0]; }

    private void Fill(Span<byte> buffer) { stream.ReadExactly(buffer); _position += buffer.Length; }

    private static void Expect(byte tag, byte expected)
    {
        if (tag != expected) throw new InvalidDataException($"tag {tag} where {expected} was expected");
    }
}
