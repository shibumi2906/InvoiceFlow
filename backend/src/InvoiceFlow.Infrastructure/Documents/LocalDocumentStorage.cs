using System.Security.Cryptography;
using System.Text;
using InvoiceFlow.Application.Invoicing;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using UglyToad.PdfPig;

namespace InvoiceFlow.Infrastructure.Documents;

public sealed class LocalDocumentStorage(string root, ILogger<LocalDocumentStorage> logger) : IDocumentStorage
{
    public const int MaxFileBytes = 20 * 1024 * 1024;
    public const int MaxRequestBytes = 21 * 1024 * 1024;
    private const long MaxPixels = 25_000_000;
    private const int MaxPages = 20;

    internal string TemporaryDirectory => Path.Combine(root, "staging");
    internal string OriginalDirectory => Path.Combine(root, "originals");

    public async Task<IStagedDocument> StageAsync(Stream source, string name, CancellationToken ct)
    {
        var safeName = SafeName(name);
        var id = Guid.NewGuid();
        var temporary = Path.Combine(TemporaryDirectory, id.ToString("N"));
        FileStream? stream = null;
        var readingSource = false;
        try
        {
            Directory.CreateDirectory(TemporaryDirectory);
            stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            while (true)
            {
                readingSource = true;
                var count = await source.ReadAsync(buffer, ct);
                readingSource = false;
                if (count == 0)
                    break;
                if (stream.Length + count > MaxFileBytes)
                    throw new WorkflowException(WorkflowFailure.TooLarge, "file_too_large", "The file exceeds 20 MiB.");

                hash.AppendData(buffer.AsSpan(0, count));
                await stream.WriteAsync(buffer.AsMemory(0, count), ct);
            }

            var size = stream.Length;
            var mime = Validate(stream, ct);
            stream.Flush(flushToDisk: true);
            return new Staged(this, stream, temporary, new(id, safeName, mime, size, Convert.ToHexString(hash.GetHashAndReset())));
        }
        catch (Exception exception)
        {
            if (stream is not null)
            {
                await stream.DisposeAsync();
                Delete(temporary);
            }

            if (!readingSource && exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Could not stage a document ({ErrorType}).", exception.GetType().Name);
                throw Unavailable();
            }

            throw;
        }
    }

    public Stream Open(DocumentFile file)
    {
        try
        {
            return new FileStream(OriginalPath(file.Id), FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Original {FileId} could not be opened ({ErrorType}).", file.Id, exception.GetType().Name);
            throw Unavailable();
        }
    }

    internal string OriginalPath(Guid id) => Path.Combine(OriginalDirectory, id.ToString("N"));

    private void LogPublishFailure(Guid id, Exception exception) =>
        logger.LogWarning("Original {FileId} could not be published ({ErrorType}).", id, exception.GetType().Name);

    internal void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Document storage cleanup failed ({ErrorType}).", exception.GetType().Name);
        }
    }

    private static string SafeName(string name)
    {
        var basename = name.Replace('\\', '/').Split('/')[^1];
        var safe = string.Concat(basename.EnumerateRunes()
            .Where(rune => !Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
            .Take(255).Select(rune => rune.ToString())).Trim();
        if (safe.Length == 0 || safe is "." or "..")
            throw new WorkflowException(WorkflowFailure.Invalid, "invalid_request", "A filename is required.");

        return safe;
    }

    private static string Validate(FileStream stream, CancellationToken ct)
    {
        stream.Position = 0;
        Span<byte> signature = stackalloc byte[8];
        var read = stream.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        if (read >= 5 && signature[..5].SequenceEqual("%PDF-"u8))
        {
            ValidatePdf(stream, ct);
            return "application/pdf";
        }

        var jpeg = read >= 3 && signature[0] == 0xff && signature[1] == 0xd8 && signature[2] == 0xff;
        var png = read == 8 && signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        if (jpeg || png)
        {
            ValidateImage(stream, jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png);
            return jpeg ? "image/jpeg" : "image/png";
        }

        throw new WorkflowException(WorkflowFailure.Unsupported, "unsupported_file_type", "Use a PDF, JPEG or PNG document.");
    }

    private static void ValidatePdf(Stream stream, CancellationToken ct)
    {
        try
        {
            using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
            if (document.NumberOfPages == 0)
                throw Unreadable();
            if (document.NumberOfPages > MaxPages)
                throw LimitExceeded("PDF documents can contain at most 20 pages.");

            for (var page = 1; page <= document.NumberOfPages; page++)
            {
                ct.ThrowIfCancellationRequested();
                _ = document.GetPage(page);
            }
        }
        catch (Exception exception) when (exception is not (WorkflowException or OperationCanceledException or OutOfMemoryException))
        {
            throw Unreadable();
        }
    }

    private static void ValidateImage(Stream stream, SKEncodedImageFormat expected)
    {
        using var input = new SKManagedStream(stream, disposeManagedStream: false);
        using var codec = SKCodec.Create(input);
        if (codec is null || codec.EncodedFormat != expected || codec.Info.Width <= 0 || codec.Info.Height <= 0)
            throw Unreadable();

        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels)
            throw LimitExceeded("Images can contain at most 25 million pixels.");

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw Unreadable();
    }

    private static WorkflowException Unreadable() =>
        new(WorkflowFailure.Validation, "file_unreadable", "The document cannot be read.");

    private static WorkflowException LimitExceeded(string message) =>
        new(WorkflowFailure.Validation, "file_limit_exceeded", message);

    private static WorkflowException Unavailable() =>
        new(WorkflowFailure.Unavailable, "file_unavailable", "Document storage is unavailable.");

    private sealed class Staged(LocalDocumentStorage storage, FileStream stream, string temporary, DocumentFile file)
        : IStagedDocument
    {
        public DocumentFile File { get; } = file;

        public void Publish()
        {
            try
            {
                Directory.CreateDirectory(storage.OriginalDirectory);
                stream.Dispose();
                System.IO.File.Move(temporary, storage.OriginalPath(File.Id));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                storage.LogPublishFailure(File.Id, exception);
                throw Unavailable();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stream.DisposeAsync();
            storage.Delete(temporary);
        }
    }
}
