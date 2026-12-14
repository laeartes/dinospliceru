namespace DinoSplicer.Api.Services;

public class SystemFileSystem : IFileSystem
{
    public Task<bool> CreateDirectoryIfNotExistsAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (Directory.Exists(directoryPath))
            {
                return false;
            }

            Directory.CreateDirectory(directoryPath);
            return true;
        }, cancellationToken);
    }

    public Task<long> GetFileLengthAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => new FileInfo(filePath).Length, cancellationToken);
    }

    public async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        await using FileStream source = new(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true
        );
        await using FileStream destination = new(
            destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true
        );
        await source.CopyToAsync(destination, cancellationToken);
    }

    public Task DeleteFileIfExistsAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }, cancellationToken);
    }

    public Task DeleteDirectoryRecursiveAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }
        }, cancellationToken);
    }

    public Task DeleteDirectoryIfEmptyAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (Directory.Exists(directoryPath) && !Directory.EnumerateFileSystemEntries(directoryPath).Any())
            {
                Directory.Delete(directoryPath, recursive: false);
            }
        }, cancellationToken);
    }

    public Task<bool> FileExistsAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => File.Exists(filePath), cancellationToken);
    }

    public Task<bool> DirectoryHasEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Directory.Exists(directoryPath) && Directory.EnumerateFileSystemEntries(directoryPath).Any(), cancellationToken);
    }

    public Task<IReadOnlyList<string>> EnumerateFilesAsync(string directoryPath, string searchPattern, CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<string>>(() =>
            Directory.Exists(directoryPath) ? [.. Directory.EnumerateFiles(directoryPath, searchPattern)] : [],
            cancellationToken);
    }
}
