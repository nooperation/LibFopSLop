using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LibFopSLop.Client
{
    /// <summary>What a record of a <see cref="PackStore"/> is found by: an asset and which of its forms this is.</summary>
    public readonly record struct PackKey(Guid Id, int Kind);

    /// <summary>
    /// A cache of many small records in a few large files. A file for each of them costs a name in a directory, a rename and a
    /// look by the virus scanner when written, and an open (3.3 ms on average the first time) when read; here a write is one
    /// append and a read is one read through a file that is open already.
    /// <para>
    /// Records are only ever appended, to the newest file ("segment"); the same key again hides the older record. When the
    /// store is over its limit the oldest segment is deleted as a whole. What is read from segments that are next in line is
    /// appended again first, so that things in use stay. Each process appends to a segment of its own and sees those of others
    /// as they were when it started.
    /// </para>
    /// <para>
    /// Segment: 16 bytes of magic, then records (magic, kind, id, length, check of these; the bytes; an end mark; their CRC),
    /// and, once it is full, a list of its records with a mark at the very end. Without that list, in the newest segment or after a crash, the
    /// records are walked from the start up to the first that is not whole. The CRC is checked by every read.
    /// </para>
    /// </summary>
    public sealed class PackStore : IDisposable
    {
        private const string Extension = ".pack";
        private const uint RecordMagic = 0x3152464C;
        private const uint RemovedMagic = 0x3158464C;
        private const uint EndMagic = 0x3145464C;
        private const int RecordHeaderBytes = 32;
        private const int RecordEndBytes = 8;
        private const int ListEntryBytes = 28;
        private const int ListEndBytes = 16;
        private const long SmallestSegmentBytes = 4L * 1024 * 1024;
        private const long LargestSegmentBytes = 64L * 1024 * 1024;

        private static ReadOnlySpan<byte> SegmentMagic => "LFPACK01\0\0\0\0\0\0\0\0"u8;

        private static ReadOnlySpan<byte> ListMagic => "LFLIST01"u8;

        private readonly Lock _gate = new();
        private readonly string _directory;
        private readonly Dictionary<PackKey, Location> _index = [];
        private readonly List<Segment> _segments = [];
        private Segment? _writer;
        private long _maximumBytes;
        private long _bytes;
        // The limit as far as the disk has room for it, seen when a segment is begun
        private long _limit;
        private volatile bool _loaded;
        private bool _disposed;
        private long _refreshed;
        private long _droppedSegments;

        public PackStore(string directory, long maximumBytes)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory);
            _directory = directory;
            _maximumBytes = maximumBytes;
            _limit = maximumBytes;
        }

        /// <summary>False until the segments have been opened, which the first use does unless <see cref="LoadAsync"/> did.</summary>
        public bool IsLoaded => _loaded;

        /// <summary>Opens the segments on the thread pool, so that no caller waits for it.</summary>
        public Task LoadAsync() => Task.Run(() =>
        {
            lock (_gate)
            {
                Load();
            }
        });

        private sealed class Segment(string path, SafeFileHandle handle)
        {
            public string Path { get; } = path;

            public SafeFileHandle Handle { get; } = handle;

            public long End { get; set; }

            /// <summary>Its records in order, kept while it is written to, for the list at its end.</summary>
            public List<(PackKey Key, uint Offset, int Length)>? Written { get; set; }

            public int Writing { get; set; }

            /// <summary>Nothing is appended any more; the last write in progress adds the list.</summary>
            public bool IsFull { get; set; }
        }

        /// <param name="Offset">Of the record's header.</param>
        private readonly record struct Location(Segment Segment, uint Offset, int Length);

        /// <summary>Records that can be read.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    Load();
                    return _index.Count;
                }
            }
        }

        /// <summary>The size of all segments.</summary>
        public long Bytes
        {
            get
            {
                lock (_gate)
                {
                    Load();
                    return _bytes;
                }
            }
        }

        /// <summary>Records appended again because their segment was about to go.</summary>
        public long Refreshed => Interlocked.Read(ref _refreshed);

        /// <summary>Segments deleted for the limit.</summary>
        public long DroppedSegments => Interlocked.Read(ref _droppedSegments);

        /// <summary>What the store may take now: less than was asked for on a disk that is nearly full.</summary>
        public long Limit => Volatile.Read(ref _limit);

        /// <summary>Why the last write failed, or null when none did.</summary>
        public string? LastFailure { get; private set; }

        private long SegmentBytes => Math.Clamp(_maximumBytes / 32, SmallestSegmentBytes, LargestSegmentBytes);

        public bool Contains(PackKey key)
        {
            lock (_gate)
            {
                Load();
                return _index.ContainsKey(key);
            }
        }

        /// <summary>True when there is a record of any of the kinds.</summary>
        public bool ContainsAny(Guid id, ReadOnlySpan<int> kinds)
        {
            lock (_gate)
            {
                Load();
                foreach (var kind in kinds)
                {
                    if (_index.ContainsKey(new PackKey(id, kind)))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>All keys, as they are now.</summary>
        public PackKey[] Keys()
        {
            lock (_gate)
            {
                Load();
                return [.. _index.Keys];
            }
        }

        /// <summary>
        /// Reads a record into a buffer from the shared pool, in one read. False when there is none (any more). The caller
        /// returns <paramref name="buffer"/> to <see cref="ArrayPool{T}.Shared"/>; the record is <paramref name="record"/> in it.
        /// </summary>
        public bool TryRent(PackKey key, out byte[] buffer, out ArraySegment<byte> record)
        {
            Location found;
            bool refresh;
            lock (_gate)
            {
                Load();
                if (_index.TryGetValue(key, out found) == false)
                {
                    buffer = [];
                    record = default;
                    return false;
                }

                refresh = IsNextToGo(found.Segment);
            }

            var size = RecordHeaderBytes + found.Length + RecordEndBytes;
            buffer = ArrayPool<byte>.Shared.Rent(size);
            var isWhole = false;
            try
            {
                var whole = buffer.AsSpan(0, size);
                isWhole = ReadFully(found.Segment.Handle, whole, found.Offset)
                    && TryParseHeader(whole, out var readKey, out var length, out var isRemoval)
                    && isRemoval == false
                    && readKey == key
                    && length == found.Length
                    && IsEnd(whole[(RecordHeaderBytes + length)..], length)
                    && BinaryPrimitives.ReadUInt32LittleEndian(whole[(size - 4)..]) == Crc(whole.Slice(RecordHeaderBytes, length));
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }

            if (isWhole == false)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = [];
                record = default;
                Forget(key, found);
                return false;
            }

            record = new ArraySegment<byte>(buffer, RecordHeaderBytes, found.Length);
            if (refresh && TryWrite(key, record))
            {
                Interlocked.Increment(ref _refreshed);
            }

            return true;
        }

        /// <summary>A copy of a record, or null.</summary>
        public byte[]? Read(PackKey key)
        {
            if (TryRent(key, out var buffer, out var record) == false)
            {
                return null;
            }

            var copy = record.AsSpan().ToArray();
            ArrayPool<byte>.Shared.Return(buffer);
            return copy;
        }

        /// <summary>Appends a record; false when the disk would not take it, which loses nothing that was there.</summary>
        public bool TryWrite(PackKey key, ReadOnlySpan<byte> record) => TryAppend(key, record, isRemoval: false);

        /// <summary>As <see cref="TryWrite"/>, for a record that is in several pieces.</summary>
        public bool TryWriteParts(PackKey key, IReadOnlyList<byte[]> parts)
        {
            var length = parts.Sum(static part => part.Length);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            var at = 0;
            foreach (var part in parts)
            {
                part.CopyTo(buffer, at);
                at += part.Length;
            }

            var isWritten = TryAppend(key, buffer.AsSpan(0, length), isRemoval: false);
            ArrayPool<byte>.Shared.Return(buffer);
            return isWritten;
        }

        /// <summary>Lets go of a record for good: a mark is appended, or it would be back at the next start.</summary>
        public void Remove(PackKey key)
        {
            lock (_gate)
            {
                Load();
                if (_index.Remove(key) == false)
                {
                    return;
                }
            }

            TryAppend(key, [], isRemoval: true);
        }

        /// <summary>A new limit; a smaller one deletes the oldest segments at once.</summary>
        public void SetLimit(long bytes)
        {
            lock (_gate)
            {
                _maximumBytes = bytes;
                _limit = DiskRoom.LimitFor(bytes, _bytes, _directory);
                if (_loaded)
                {
                    Trim();
                }
            }
        }

        /// <summary>Deletes everything and returns the bytes freed.</summary>
        public long Clear()
        {
            lock (_gate)
            {
                Load();
                var before = _bytes;
                while (_segments.Count > 0)
                {
                    Drop(_segments[0]);
                }

                return before;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (_writer is { } writer)
                {
                    Finish(writer);
                }

                foreach (var segment in _segments)
                {
                    segment.Handle.Dispose();
                }

                _segments.Clear();
                _index.Clear();
            }
        }

        private bool TryAppend(PackKey key, ReadOnlySpan<byte> record, bool isRemoval)
        {
            var size = RecordHeaderBytes + record.Length + RecordEndBytes;
            Segment segment;
            long offset;
            try
            {
                DiskRoom.ThrowIfPretendedFull();
                lock (_gate)
                {
                    Load();
                    if (_disposed)
                    {
                        return false;
                    }

                    if (_writer is { } full && full.End > SegmentMagic.Length && full.End + size > SegmentBytes)
                    {
                        Finish(full);
                    }

                    segment = _writer ??= Create();
                    offset = segment.End;
                    segment.End += size;
                    segment.Writing++;
                    _bytes += size;
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                LastFailure = exception.Message;
                return false;
            }

            var buffer = ArrayPool<byte>.Shared.Rent(size);
            var isWritten = false;
            try
            {
                var whole = buffer.AsSpan(0, size);
                WriteHeader(whole, key, record.Length, isRemoval);
                record.CopyTo(whole[RecordHeaderBytes..]);
                WriteEnd(whole[(RecordHeaderBytes + record.Length)..], record);
                RandomAccess.Write(segment.Handle, whole, offset);
                isWritten = true;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                LastFailure = exception.Message;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            lock (_gate)
            {
                segment.Writing--;
                if (isWritten)
                {
                    segment.Written?.Add((key, (uint)offset, isRemoval ? -1 : record.Length));
                    // Not when it was dropped meanwhile
                    if (isRemoval == false && _segments.Contains(segment))
                    {
                        _index[key] = new Location(segment, (uint)offset, record.Length);
                    }
                }
                else
                {
                    // A hole: what came after it would not be found by a walk
                    Finish(segment);
                }

                if (segment.IsFull && segment.Writing == 0)
                {
                    WriteList(segment);
                }

                Trim();
            }

            return isWritten;
        }

        private void Forget(PackKey key, Location location)
        {
            lock (_gate)
            {
                if (_index.TryGetValue(key, out var current) && current == location)
                {
                    _index.Remove(key);
                }
            }
        }

        /// <summary>True for a segment in the older part of a store that is filling up.</summary>
        private bool IsNextToGo(Segment segment)
        {
            if (_bytes < _limit / 4 * 3 || ReferenceEquals(segment, _writer))
            {
                return false;
            }

            long older = 0;
            foreach (var candidate in _segments)
            {
                if (ReferenceEquals(candidate, segment))
                {
                    return true;
                }

                older += candidate.End;
                if (older > _bytes / 4)
                {
                    return false;
                }
            }

            return false;
        }

        /// <summary>Deletes the oldest segments until the rest fits. Under the lock.</summary>
        private void Trim()
        {
            while (_bytes > _limit && _segments.Count > 1)
            {
                Drop(_segments[0]);
                Interlocked.Increment(ref _droppedSegments);
            }
        }

        private void Drop(Segment segment)
        {
            _segments.Remove(segment);
            _bytes -= segment.End;
            if (ReferenceEquals(_writer, segment))
            {
                _writer = null;
            }

            segment.Written = null;
            foreach (var pair in _index)
            {
                // Removing while walking is allowed
                if (ReferenceEquals(pair.Value.Segment, segment))
                {
                    _index.Remove(pair.Key);
                }
            }

            // Reads in progress hold the handle until they are done
            segment.Handle.Dispose();
            try
            {
                File.Delete(segment.Path);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }
        }

        /// <summary>No more records go into the segment; its list is written when none is being written.</summary>
        private void Finish(Segment segment)
        {
            if (ReferenceEquals(_writer, segment))
            {
                _writer = null;
            }

            segment.IsFull = true;
            if (segment.Writing == 0)
            {
                WriteList(segment);
            }
        }

        private void WriteList(Segment segment)
        {
            if (segment.Written is not { } written)
            {
                return;
            }

            segment.Written = null;
            var bytes = new byte[(written.Count * ListEntryBytes) + ListEndBytes];
            var at = bytes.AsSpan();
            foreach (var (key, offset, length) in written)
            {
                key.Id.TryWriteBytes(at);
                BinaryPrimitives.WriteInt32LittleEndian(at[16..], key.Kind);
                BinaryPrimitives.WriteUInt32LittleEndian(at[20..], offset);
                BinaryPrimitives.WriteInt32LittleEndian(at[24..], length);
                at = at[ListEntryBytes..];
            }

            ListMagic.CopyTo(at);
            BinaryPrimitives.WriteInt32LittleEndian(at[8..], written.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(at[12..], Check(bytes.AsSpan(0, bytes.Length - ListEndBytes)));
            try
            {
                RandomAccess.Write(segment.Handle, bytes, segment.End);
                segment.End += bytes.Length;
                _bytes += bytes.Length;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }
        }

        private Segment Create()
        {
            Directory.CreateDirectory(_directory);
            _limit = DiskRoom.LimitFor(_maximumBytes, _bytes, _directory);
            // Names sort by age
            var path = Path.Combine(_directory, $"{DateTime.UtcNow.Ticks:x16}-{Guid.NewGuid().ToString("N")[..8]}{Extension}");
            var handle = File.OpenHandle(
                path,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.Read | FileShare.Delete,
                FileOptions.RandomAccess,
                // In one piece on the disk. Elsewhere this would set the length, too, and the end would be unknown
                OperatingSystem.IsWindows() ? SegmentBytes : 0);
            RandomAccess.Write(handle, SegmentMagic, 0);
            var segment = new Segment(path, handle) { End = SegmentMagic.Length, Written = [] };
            _segments.Add(segment);
            _bytes += segment.End;
            return segment;
        }

        /// <summary>Opens the segments and learns what is in them, once. Under the lock.</summary>
        private void Load()
        {
            if (_loaded || _disposed)
            {
                return;
            }

            string[] paths = [];
            try
            {
                if (Directory.Exists(_directory))
                {
                    paths = Directory.GetFiles(_directory, "*" + Extension);
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
            }

            Array.Sort(paths, StringComparer.Ordinal);
            for (var index = 0; index < paths.Length; index++)
            {
                if (index == paths.Length - 1 && TryContinue(paths[index]))
                {
                    continue;
                }

                try
                {
                    var handle = File.OpenHandle(paths[index], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
                    Add(new Segment(paths[index], handle), out _);
                }
                catch (Exception exception) when (IsStorageFailure(exception))
                {
                }
            }

            // Not trimmed yet: the limit the user chose may come later
            _loaded = true;
        }

        /// <summary>Takes the newest segment to go on with, unless it is full or another process is writing to it.</summary>
        private bool TryContinue(string path)
        {
            Segment segment;
            List<(PackKey Key, uint Offset, int Length)> records;
            try
            {
                segment = new Segment(path, File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess));
                if (Add(segment, out records) == false || segment.End >= SegmentBytes)
                {
                    return true;
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                return false;
            }

            try
            {
                // Over the list, or over what was not finished
                var end = records.Count == 0 ? SegmentMagic.Length : records.Max(static item => item.Offset + RecordHeaderBytes + Math.Max(0L, item.Length) + RecordEndBytes);
                RandomAccess.SetLength(segment.Handle, end);
                _bytes += end - segment.End;
                segment.End = end;
                segment.Written = records;
                _writer = segment;
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                // Then it is only read, and a new one is begun
            }

            return true;
        }

        /// <summary>Puts a segment's records into the index; false for a file that is not one, which is deleted.</summary>
        private bool Add(Segment segment, out List<(PackKey Key, uint Offset, int Length)> records)
        {
            records = [];
            Span<byte> magic = stackalloc byte[SegmentMagic.Length];
            var length = RandomAccess.GetLength(segment.Handle);
            if (ReadFully(segment.Handle, magic, 0) == false || magic.SequenceEqual(SegmentMagic) == false)
            {
                segment.Handle.Dispose();
                File.Delete(segment.Path);
                return false;
            }

            if (TryReadList(segment.Handle, length, records) == false)
            {
                records.Clear();
                Walk(segment.Handle, length, records);
            }

            segment.End = length;
            _segments.Add(segment);
            _bytes += length;
            foreach (var (key, offset, size) in records)
            {
                if (size < 0)
                {
                    _index.Remove(key);
                }
                else
                {
                    _index[key] = new Location(segment, offset, size);
                }
            }

            return true;
        }

        private static bool TryReadList(SafeFileHandle handle, long length, List<(PackKey Key, uint Offset, int Length)> records)
        {
            Span<byte> end = stackalloc byte[ListEndBytes];
            if (length < SegmentMagic.Length + ListEndBytes
                || ReadFully(handle, end, length - ListEndBytes) == false
                || end[..8].SequenceEqual(ListMagic) == false)
            {
                return false;
            }

            var count = BinaryPrimitives.ReadInt32LittleEndian(end[8..]);
            var start = length - ListEndBytes - ((long)count * ListEntryBytes);
            if (count < 0 || start < SegmentMagic.Length)
            {
                return false;
            }

            var bytes = new byte[count * ListEntryBytes];
            if (ReadFully(handle, bytes, start) == false || Check(bytes) != BinaryPrimitives.ReadUInt32LittleEndian(end[12..]))
            {
                return false;
            }

            for (var at = 0; at < bytes.Length; at += ListEntryBytes)
            {
                var entry = bytes.AsSpan(at, ListEntryBytes);
                var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);
                var size = BinaryPrimitives.ReadInt32LittleEndian(entry[24..]);
                if (offset + (long)size > start)
                {
                    return false;
                }

                records.Add((new PackKey(new Guid(entry[..16]), BinaryPrimitives.ReadInt32LittleEndian(entry[16..])), offset, size));
            }

            return true;
        }

        private static void Walk(SafeFileHandle handle, long length, List<(PackKey Key, uint Offset, int Length)> records)
        {
            Span<byte> header = stackalloc byte[RecordHeaderBytes];
            Span<byte> end = stackalloc byte[RecordEndBytes];
            long offset = SegmentMagic.Length;
            while (offset + RecordHeaderBytes + RecordEndBytes <= length
                && ReadFully(handle, header, offset)
                && TryParseHeader(header, out var key, out var size, out var isRemoval)
                && offset + RecordHeaderBytes + size + RecordEndBytes <= length
                && ReadFully(handle, end, offset + RecordHeaderBytes + size)
                && IsEnd(end, size))
            {
                records.Add((key, (uint)offset, isRemoval ? -1 : size));
                offset += RecordHeaderBytes + size + RecordEndBytes;
            }
        }

        private static void WriteHeader(Span<byte> header, PackKey key, int length, bool isRemoval)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header, isRemoval ? RemovedMagic : RecordMagic);
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], key.Kind);
            key.Id.TryWriteBytes(header[8..]);
            BinaryPrimitives.WriteInt32LittleEndian(header[24..], length);
            BinaryPrimitives.WriteUInt32LittleEndian(header[28..], Check(header[..28]));
        }

        private static bool TryParseHeader(ReadOnlySpan<byte> header, out PackKey key, out int length, out bool isRemoval)
        {
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
            isRemoval = magic == RemovedMagic;
            length = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
            key = new PackKey(new Guid(header.Slice(8, 16)), BinaryPrimitives.ReadInt32LittleEndian(header[4..]));
            return (magic == RecordMagic || isRemoval)
                && length >= 0
                && BinaryPrimitives.ReadUInt32LittleEndian(header[28..]) == Check(header[..28]);
        }

        private static void WriteEnd(Span<byte> end, ReadOnlySpan<byte> record)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(end, EndMagic ^ (uint)record.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(end[4..], Crc(record));
        }

        private static bool IsEnd(ReadOnlySpan<byte> end, int length) => BinaryPrimitives.ReadUInt32LittleEndian(end) == (EndMagic ^ (uint)length);

        /// <summary>CRC-32C, with the processor's own instruction where it has one: a cut in the power can leave a hole in a record.</summary>
        internal static uint Crc(ReadOnlySpan<byte> bytes)
        {
            var crc = uint.MaxValue;
            var words = MemoryMarshal.Cast<byte, ulong>(bytes);
            foreach (var word in words)
            {
                crc = BitOperations.Crc32C(crc, word);
            }

            foreach (var rest in bytes[(words.Length * sizeof(ulong))..])
            {
                crc = BitOperations.Crc32C(crc, rest);
            }

            return ~crc;
        }

        /// <summary>FNV-1a over whole words: tells a header or a list from other bytes, no more than that.</summary>
        private static uint Check(ReadOnlySpan<byte> bytes)
        {
            var hash = 2166136261u;
            foreach (var word in MemoryMarshal.Cast<byte, uint>(bytes))
            {
                hash = (hash ^ word) * 16777619u;
                hash ^= hash >> 15;
            }

            return hash;
        }

        private static bool ReadFully(SafeFileHandle handle, Span<byte> destination, long offset)
        {
            while (destination.Length > 0)
            {
                var read = RandomAccess.Read(handle, destination, offset);
                if (read <= 0)
                {
                    return false;
                }

                destination = destination[read..];
                offset += read;
            }

            return true;
        }

        private static bool IsStorageFailure(Exception exception) =>
            exception is IOException or UnauthorizedAccessException or ObjectDisposedException or System.Security.SecurityException or NotSupportedException;
    }
}
