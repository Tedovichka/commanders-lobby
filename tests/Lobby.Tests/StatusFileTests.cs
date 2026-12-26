using Lobby.Server;

namespace Lobby.Tests;

/// <summary>The status file of a game server, which removes it a moment before it puts the next one in its place.</summary>
public sealed class StatusFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lobby-tests", "status-" + Guid.NewGuid().ToString("N")[..8]);

    public StatusFileTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task TheTimeOfAStatusThatIsReplacedIsNeverOneOfNoFile()
    {
        string path = Path.Combine(_root, ReplayFolder.StatusFile);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Task writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                File.WriteAllText(path + ".new", "{\"state\":\"running\",\"logicFrame\":30,\"gameOver\":false,\"slots\":[]}");
                File.Delete(path);
                File.Move(path + ".new", path);
            }
        });
        int found = 0;
        int missing = 0;
        DateTime oldest = DateTime.UtcNow.AddMinutes(-1);
        while (!stop.IsCancellationRequested)
        {
            if (GameStatus.WrittenAt(path) is not { } written)
            {
                ++missing;
                continue;
            }
            Assert.True(written > oldest, $"a status of {written:O}");
            ++found;
        }
        await writer;
        // Both happened, or the test looked at nothing.
        Assert.True(found > 0 && missing > 0, $"{found} looks found the file and {missing} did not");
    }

    [Fact]
    public async Task AGameWhoseStatusIsBeingReplacedStillRuns()
    {
        string path = Path.Combine(_root, ReplayFolder.StatusFile);
        void Write()
        {
            File.WriteAllText(path + ".new", "{\"state\":\"running\",\"logicFrame\":30,\"gameOver\":false,\"slots\":[]}");
            File.Delete(path);
            File.Move(path + ".new", path);
        }
        Write();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Task writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                Write();
                Thread.Sleep(2);
            }
        });
        while (!stop.IsCancellationRequested)
            Assert.True(ReplayFolder.StillRunning(_root, TimeSpan.FromSeconds(30)));
        await writer;
        File.Delete(path);
        Assert.False(ReplayFolder.StillRunning(_root, TimeSpan.FromSeconds(30)));
    }
}
