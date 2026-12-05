using System.Buffers;
using System.Security.Cryptography;

namespace AurorisNet.AppBlocks.Attachments;

/// <summary>
/// An upload read once, counting and hashing its bytes, so the store can write it from a stream instead of a byte array.
/// A seekable source, such as a form file ASP.NET has already buffered, is read again in place; any other source is copied to a
/// temporary file that is deleted when this is disposed. The size limit is applied while reading, so a source over it is never
/// read to its end. Dispose it once the store has filed it.
/// </summary>
public sealed class AttachmentUploadStream : IAsyncDisposable
{
    private const int BufferSize = 81920;
    private readonly long start;
    private readonly bool owned;

    private AttachmentUploadStream(string fileName, string contentType, Stream content, long start, long length, string sha256, bool owned)
    {
        FileName = fileName; ContentType = contentType; Content = content; this.start = start; Length = length; Sha256 = sha256; this.owned = owned;
    }

    public string FileName { get; }

    public string ContentType { get; }

    /// <summary>How many bytes the upload has.</summary>
    public long Length { get; }

    /// <summary>The lower-case hexadecimal SHA-256 of the bytes.</summary>
    public string Sha256 { get; }

    /// <summary>The bytes, from the position <see cref="Rewind"/> returns to.</summary>
    internal Stream Content { get; }

    /// <summary>
    /// Reads <paramref name="source"/> from its current position to its end, counting and hashing it. Null when it has more than
    /// <paramref name="maxBytes"/> bytes; no limit when that is null. The source stays the caller's to dispose.
    /// </summary>
    public static async Task<AttachmentUploadStream?> CreateAsync(string fileName, string contentType, Stream source, long? maxBytes = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(contentType);
        ArgumentNullException.ThrowIfNull(source);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        FileStream? spool = null;
        try
        {
            var start = source.CanSeek ? source.Position : 0;
            if (!source.CanSeek)
                spool = new FileStream(Path.Combine(Path.GetTempPath(), "appblocks-upload-" + Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, BufferSize, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            long length = 0;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), ct)) > 0)
            {
                length += read;
                if (length > maxBytes) return null;
                hash.AppendData(buffer, 0, read);
                if (spool is not null) await spool.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            if (spool is not null) await spool.FlushAsync(ct);
            var upload = new AttachmentUploadStream(fileName, contentType, spool ?? source, spool is null ? start : 0, length,
                Convert.ToHexStringLower(hash.GetHashAndReset()), spool is not null);
            spool = null;
            return upload;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (spool is not null) await spool.DisposeAsync();
        }
    }

    /// <summary>Puts the stream back at the first byte of the upload.</summary>
    internal void Rewind() => Content.Position = start;

    /// <summary>Copies the upload's bytes to <paramref name="destination"/> from its first byte.</summary>
    internal async Task CopyToAsync(Stream destination, CancellationToken ct)
    {
        Rewind();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var left = Length;
            while (left > 0)
            {
                var read = await Content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(BufferSize, left)), ct);
                if (read == 0) throw new EndOfStreamException("The upload ended before the length it was counted at.");
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                left -= read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>The upload's bytes in one array, for a database whose stream parameters the store does not use.</summary>
    internal async Task<byte[]> ReadAllBytesAsync(CancellationToken ct)
    {
        if (Length > Array.MaxLength) throw new InvalidOperationException("The upload is too large to send to this database in one piece.");
        Rewind();
        var bytes = new byte[Length];
        await Content.ReadExactlyAsync(bytes, ct);
        return bytes;
    }

    public ValueTask DisposeAsync() => owned ? Content.DisposeAsync() : ValueTask.CompletedTask;
}

/// <summary>
/// A file opened for download by <see cref="AttachmentStore.OpenReadAsync"/>: its details and a stream of its bytes. Where the
/// database streams them, the stream reads from an open reader and connection, which disposing this closes, so dispose it when
/// the response has been written.
/// </summary>
public sealed class AttachmentDownload : IAsyncDisposable
{
    private readonly IAsyncDisposable[] owned;
    private int disposed;

    internal AttachmentDownload(long id, string fileName, string contentType, long size, string sha256, Stream content, params IAsyncDisposable[] owned)
    {
        Id = id; FileName = fileName; ContentType = contentType; Size = size; Sha256 = sha256; Content = content; this.owned = owned;
    }

    public long Id { get; }

    public string FileName { get; }

    public string ContentType { get; }

    /// <summary>The stored length, which the stream has.</summary>
    public long Size { get; }

    public string Sha256 { get; }

    /// <summary>The bytes, read once from the start. A response that disposes it leaves the rest to <see cref="DisposeAsync"/>.</summary>
    public Stream Content { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { await Content.DisposeAsync(); }
        catch (ObjectDisposedException) { }
        // The reader, then its command, then the connection.
        foreach (var item in owned) await item.DisposeAsync();
    }
}
