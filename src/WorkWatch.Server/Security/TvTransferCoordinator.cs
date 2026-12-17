using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;

namespace WorkWatch.Server.Security;

/// <summary>
/// Short-lived PC-to-TV transfer queue. Files are stored under a private server
/// data directory with generated filenames; original filenames are display-only.
/// Queue metadata is intentionally in-memory for this first transfer milestone.
/// </summary>
public sealed class TvTransferCoordinator
{
    public const long MaximumFileBytes = 100L * 1024 * 1024;
    private readonly string _root;
    private readonly ConcurrentDictionary<string, Transfer> _transfers = new();

    public TvTransferCoordinator(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public async Task<TransferInfo> AddAsync(string deviceId, IFormFile file, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 128)
            throw new ArgumentException("A valid device is required.");
        if (file.Length <= 0 || file.Length > MaximumFileBytes)
            throw new ArgumentException("Files must be between 1 byte and 100 MB.");

        var id = Guid.NewGuid().ToString("N");
        var storedName = id + ".bin";
        var path = Path.Combine(_root, storedName);
        var displayName = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 180)
            displayName = "received-file";

        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await file.CopyToAsync(output, cancellationToken);
            }

            var info = new TransferInfo(id, deviceId, displayName, file.Length,
                Path.GetExtension(displayName).ToLowerInvariant(), DateTimeOffset.UtcNow);
            _transfers[id] = new Transfer(info, path);
            return info;
        }
        catch
        {
            try { File.Delete(path); } catch { }
            throw;
        }
    }

    public IReadOnlyList<TransferInfo> GetPending(string deviceId) =>
        _transfers.Values
            .Where(item => item.Info.DeviceId == deviceId)
            .Select(item => item.Info)
            .OrderBy(item => item.CreatedUtc)
            .ToArray();

    public (TransferInfo Info, Stream Content)? OpenRead(string deviceId, string transferId)
    {
        if (!_transfers.TryGetValue(transferId, out var transfer) ||
            !string.Equals(transfer.Info.DeviceId, deviceId, StringComparison.Ordinal))
            return null;

        try
        {
            return (transfer.Info, new FileStream(transfer.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (FileNotFoundException)
        {
            _transfers.TryRemove(transferId, out _);
            return null;
        }
    }

    public bool Complete(string deviceId, string transferId)
    {
        if (!_transfers.TryGetValue(transferId, out var transfer) ||
            !string.Equals(transfer.Info.DeviceId, deviceId, StringComparison.Ordinal))
            return false;
        if (!_transfers.TryRemove(transferId, out transfer))
            return false;
        try { File.Delete(transfer.Path); } catch { }
        return true;
    }

    private sealed record Transfer(TransferInfo Info, string Path);
    public sealed record TransferInfo(
        string Id,
        string DeviceId,
        string FileName,
        long SizeBytes,
        string Extension,
        DateTimeOffset CreatedUtc);
}
