using DinoSplicer.Api.Services;

using FluentAssertions;

namespace DinoSplicer.Api.Tests.Services;

public class SystemFileSystemTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "dinosplicer-fs-tests", Guid.NewGuid().ToString("N"));
    private readonly SystemFileSystem _fileSystem = new();

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task CreateDirectoryIfNotExistsAsync_NewAndExistingDirectory_ReturnsExpectedCreationFlag()
    {
        string directory = Path.Combine(_tempRoot, "nested", "dir");

        bool firstCreated = await _fileSystem.CreateDirectoryIfNotExistsAsync(directory);
        bool secondCreated = await _fileSystem.CreateDirectoryIfNotExistsAsync(directory);

        firstCreated.Should().BeTrue();
        secondCreated.Should().BeFalse();
        Directory.Exists(directory).Should().BeTrue();
    }

    [Fact]
    public async Task CopyFileAsync_ConcurrentReadersFromSameSource_AllCopiesSucceedWithIdenticalBytes()
    {
        Directory.CreateDirectory(_tempRoot);
        string sourcePath = Path.Combine(_tempRoot, "source.bin");
        byte[] payload = Enumerable.Range(0, 65_536).Select(i => (byte)(i % 251)).ToArray();
        await File.WriteAllBytesAsync(sourcePath, payload);

        const int concurrentCopies = 16;
        using ManualResetEventSlim gate = new(false);

        Task<string>[] tasks = Enumerable.Range(0, concurrentCopies).Select(i => Task.Run(async () =>
        {
            string destination = Path.Combine(_tempRoot, $"copy_{i}.bin");
            gate.Wait();
            await _fileSystem.CopyFileAsync(sourcePath, destination);
            return destination;
        })).ToArray();

        gate.Set();
        string[] destinations = await Task.WhenAll(tasks);

        foreach (string destination in destinations)
        {
            (await _fileSystem.FileExistsAsync(destination)).Should().BeTrue();
            (await _fileSystem.GetFileLengthAsync(destination)).Should().Be(payload.Length);
            (await File.ReadAllBytesAsync(destination)).Should().Equal(payload);
        }
    }

    [Fact]
    public async Task DeleteFileIfExistsAsync_ConcurrentDeletesAndMissingParent_SucceedsWithoutThrowing()
    {
        string subdir = Path.Combine(_tempRoot, "deletable");
        Directory.CreateDirectory(subdir);
        string filePath = Path.Combine(subdir, "clip.mp4");
        await File.WriteAllBytesAsync(filePath, [1, 2, 3, 4]);

        using ManualResetEventSlim gate = new(false);
        Task[] tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            gate.Wait();
            await _fileSystem.DeleteFileIfExistsAsync(filePath);
        })).ToArray();

        gate.Set();
        await Task.WhenAll(tasks);

        File.Exists(filePath).Should().BeFalse();

        Func<Task> deleteInMissingParent = () => _fileSystem.DeleteFileIfExistsAsync(Path.Combine(_tempRoot, "nonexistent", "file.mp4"));
        await deleteInMissingParent.Should().NotThrowAsync();
    }

    [Fact]
    public async Task DeleteDirectoryRecursiveAsync_ConcurrentDeletesOnSameDirectory_SucceedsWithoutThrowing()
    {
        string targetDir = Path.Combine(_tempRoot, "job-dir");
        Directory.CreateDirectory(targetDir);
        for (int i = 0; i < 8; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(targetDir, $"segment_{i:D3}.mp4"), [1, 2, 3]);
        }

        using ManualResetEventSlim gate = new(false);
        Task[] tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            gate.Wait();
            await _fileSystem.DeleteDirectoryRecursiveAsync(targetDir);
        })).ToArray();

        gate.Set();
        await Task.WhenAll(tasks);

        Directory.Exists(targetDir).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteDirectoryIfEmptyAsync_EmptyNonEmptyAndMissing_HandlesEachCaseSafely()
    {
        string emptyDir = Path.Combine(_tempRoot, "empty");
        string nonEmptyDir = Path.Combine(_tempRoot, "non-empty");
        string missingDir = Path.Combine(_tempRoot, "missing");
        Directory.CreateDirectory(emptyDir);
        Directory.CreateDirectory(nonEmptyDir);
        await File.WriteAllBytesAsync(Path.Combine(nonEmptyDir, "keep.txt"), [42]);

        await _fileSystem.DeleteDirectoryIfEmptyAsync(emptyDir);
        await _fileSystem.DeleteDirectoryIfEmptyAsync(nonEmptyDir);
        await _fileSystem.DeleteDirectoryIfEmptyAsync(missingDir);

        Directory.Exists(emptyDir).Should().BeFalse();
        Directory.Exists(nonEmptyDir).Should().BeTrue();
    }

    [Fact]
    public async Task DirectoryHasEntriesAndEnumerateFiles_ExistingAndMissingDirectories_ReturnsExpectedResults()
    {
        string missingDir = Path.Combine(_tempRoot, "does-not-exist");
        (await _fileSystem.DirectoryHasEntriesAsync(missingDir)).Should().BeFalse();
        (await _fileSystem.EnumerateFilesAsync(missingDir, "*")).Should().BeEmpty();

        string populatedDir = Path.Combine(_tempRoot, "populated");
        Directory.CreateDirectory(populatedDir);
        (await _fileSystem.DirectoryHasEntriesAsync(populatedDir)).Should().BeFalse();

        string matchFile = Path.Combine(populatedDir, "passlog-0.log");
        string otherFile = Path.Combine(populatedDir, "video.mp4");
        await File.WriteAllBytesAsync(matchFile, [1]);
        await File.WriteAllBytesAsync(otherFile, [2]);

        (await _fileSystem.DirectoryHasEntriesAsync(populatedDir)).Should().BeTrue();
        IReadOnlyList<string> matches = await _fileSystem.EnumerateFilesAsync(populatedDir, "passlog*");
        matches.Should().ContainSingle().Which.Should().Be(matchFile);
    }
}
