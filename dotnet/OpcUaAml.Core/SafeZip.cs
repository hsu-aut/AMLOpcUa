// Archives from elsewhere (workbooks, .amlx containers, Descriptors): a zip may
// unpack to far more than it holds. Each entry is held to a size and, above a
// megabyte, to a ratio of unpacked to packed that real files do not reach
// (deflate reaches about 1000:1 on blanks; XML packs to 10:1 to 50:1). The size
// an entry declares is checked first and the bytes read are counted too, as the
// declaration may lie.

using System.IO.Compression;

namespace OpcUaAml;

public static class SafeZip
{
    /// <summary>Unpacked to packed above which an entry is taken for a bomb.</summary>
    public const double MaxRatio = 200;

    /// <summary>Entries below this are not held to the ratio: small files may pack well.</summary>
    public const long RatioFrom = 1024 * 1024;

    /// <summary>Checks every entry of <paramref name="bytes"/>; <see cref="InvalidDataException"/> for one too large or packed too tightly.</summary>
    public static void Check(byte[] bytes, long maxEntry, long maxTotal)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        Check(zip, maxEntry, maxTotal);
    }

    /// <summary>Checks the file at <paramref name="path"/> as <see cref="Check(byte[], long, long)"/> does.</summary>
    public static void Check(string path, long maxEntry, long maxTotal)
    {
        using var zip = ZipFile.OpenRead(path);
        Check(zip, maxEntry, maxTotal);
    }

    public static void Check(ZipArchive zip, long maxEntry, long maxTotal)
    {
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            Check(entry, maxEntry);
            total += entry.Length;
            if (total > maxTotal)
                throw new InvalidDataException($"The archive would unpack to more than {maxTotal / (1024 * 1024)} MB; it is not read.");
        }
    }

    public static void Check(ZipArchiveEntry entry, long maxEntry)
    {
        if (entry.Length > maxEntry)
            throw new InvalidDataException($"'{entry.FullName}' would unpack to {entry.Length / (1024 * 1024)} MB, more than {maxEntry / (1024 * 1024)} MB; it is not read.");
        if (entry.Length > RatioFrom && entry.Length > MaxRatio * Math.Max(1, entry.CompressedLength))
            throw new InvalidDataException($"'{entry.FullName}' would unpack to {entry.Length / Math.Max(1, entry.CompressedLength)} times its packed size; it is not read.");
    }

    /// <summary>The entry's content, checked, and cut off with <see cref="InvalidDataException"/> past <paramref name="maxEntry"/> bytes.</summary>
    public static Stream Open(ZipArchiveEntry entry, long maxEntry)
    {
        Check(entry, maxEntry);
        return new Limited(entry.Open(), maxEntry, entry.FullName);
    }

    /// <summary>A stream read up to <paramref name="max"/> bytes; one more is an <see cref="InvalidDataException"/>.</summary>
    public static Stream Limit(Stream inner, long max, string name) => new Limited(inner, max, name);

    private sealed class Limited(Stream inner, long max, string name) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            Count(n);
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            var n = inner.Read(buffer);
            Count(n);
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Count(n);
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Count(int n)
        {
            _read += n;
            if (_read > max) throw new InvalidDataException($"'{name}' unpacks to more than {max / (1024 * 1024)} MB; it is not read.");
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
