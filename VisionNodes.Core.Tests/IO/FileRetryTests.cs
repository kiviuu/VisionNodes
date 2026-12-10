using OpenCvSharp;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Tests.IO;

/// <summary>A file held for a moment by another program (an antivirus scanning it) is waited for, not failed.</summary>
public sealed class FileRetryTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", "retry " + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Holds the file exclusively (like a scanner), and lets go after <paramref name="milliseconds"/>.</summary>
    private static Task HoldFor(string path, int milliseconds, ManualResetEventSlim held) => Task.Run(() =>
    {
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            held.Set();
            Thread.Sleep(milliseconds);
        }
    });

    [Fact]
    public async Task AnImageHeldForAMoment_IsReadAndWritten_AfterItIsFree()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // elsewhere FileShare.None is advisory: nothing is refused that could be retried
        }
        string path = Path.Combine(_folder, "fresh.png");
        using var image = new Mat(8, 8, MatType.CV_8UC1, Scalar.All(77));
        ImageFile.Save(image, path);

        using var held = new ManualResetEventSlim();
        Task holder = HoldFor(path, 200, held);
        held.Wait();
        using Mat loaded = ImageFile.Load(path); // would throw "being used by another process" at once without the retry
        Assert.Equal(77, loaded.At<byte>(0, 0));
        await holder;

        held.Reset();
        holder = HoldFor(path, 200, held);
        held.Wait();
        ImageFile.Save(image, path);
        await holder;
    }

    [Fact]
    public void OtherErrors_AreNotRetried()
    {
        Assert.Throws<FileNotFoundException>(() => FileRetry.Run(() => File.ReadAllBytes(Path.Combine(_folder, "missing.png"))));
        Assert.False(FileRetry.IsFileInUse(new IOException("disk full", unchecked((int)0x80070070))));
        Assert.True(FileRetry.IsFileInUse(new IOException("in use", unchecked((int)0x80070020))));
    }

    [Fact]
    public void AFileHeldForLonger_StillFails_WithTheSystemsMessage()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string path = Path.Combine(_folder, "locked.txt");
        File.WriteAllText(path, "x");
        using var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        IOException error = Assert.Throws<IOException>(() => FileRetry.Run(() => File.ReadAllBytes(path)));
        Assert.True(FileRetry.IsFileInUse(error));
    }
}
