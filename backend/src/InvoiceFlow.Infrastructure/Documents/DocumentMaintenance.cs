using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace InvoiceFlow.Infrastructure.Documents;

public sealed class DocumentMaintenance(LocalDocumentStorage storage, InvoiceFlowDbContext db, IWorkflowStore store)
{
    public async Task CleanAsync(DateTime cutoff, CancellationToken ct)
    {
        var originals = Expired(storage.OriginalDirectory, cutoff);
        var temporary = Expired(storage.TemporaryDirectory, cutoff);
        if (originals.Length == 0 && temporary.Length == 0)
            return;

        await using var transaction = await store.LockAsync(ct);
        var ids = originals.Select(path => Guid.ParseExact(Path.GetFileName(path), "N")).ToArray();
        var referenced = await db.DocumentFiles.Where(file => ids.Contains(file.Id)).Select(file => file.Id).ToListAsync(ct);
        foreach (var id in ids.Except(referenced))
            storage.Delete(storage.OriginalPath(id));

        foreach (var path in temporary)
        {
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                storage.Delete(path);
            }
            catch (IOException)
            {
                // A receiver still holds the file, or has already moved or removed it.
            }
        }

        await transaction.CommitAsync(ct);
    }

    private static string[] Expired(string directory, DateTime cutoff) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory)
            .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _)
                && File.GetLastWriteTimeUtc(path) < cutoff).ToArray() : [];
}
