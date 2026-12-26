using Oak.Application;
using System.Text.Json;
using Xunit;

public sealed class AssistantHistoryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "oak-history-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Remove the isolated history store.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>Create history scoped to the test identity.</summary>
    private AssistantHistory History(string project = "project", string endpoint = "https://example.invalid/v1") =>
        new(root, project, endpoint);

    /// <summary>Construct a conversation entry for persistence.</summary>
    private static AssistantTurn Turn(string prompt = "prompt", string answer = "answer") =>
        new(prompt, answer, ["timeline.split_clip"], 1);

    /// <summary>Restore turns in order and list active threads first.</summary>
    [Fact]
    public void AppendsTurnsAndListsThreadsNewestFirst()
    {
        var history = History();
        var first = history.Append(null, Turn("first prompt", "first answer"));
        var updated = history.Append(first.Id, Turn("second prompt", "second answer"));
        Thread.Sleep(20);
        var second = history.Append(null, Turn("other prompt", "other answer"));

        var threads = history.List();
        Assert.Equal([second.Id, first.Id], threads.Select(thread => thread.Id).ToArray());
        Assert.Equal(first.Id, updated.Id);
        Assert.Equal("first prompt", updated.Title);
        Assert.Equal(["first prompt", "second prompt"], updated.Turns.Select(turn => turn.Prompt).ToArray());
        Assert.Equal("second answer", threads.Single(thread => thread.Id == first.Id).Turns[^1].Answer);
        Assert.Equal(["timeline.split_clip"], updated.Turns[0].Tools);
        Assert.Equal(1, updated.Turns[0].Grants);
        Assert.True(updated.Updated >= first.Updated);
    }

    /// <summary>Protect manual titles from delayed checkpoints.</summary>
    [Fact]
    public void CheckpointsPreserveCustomTitleAndRejectStaleWriters()
    {
        var store = History();
        var draft = Turn("请帮我做《演唱会》的预告片", "") with { Pending = "a" };
        var thread = store.Append(null, draft);
        Assert.Equal("《演唱会》预告片", thread.Title);
        store.Rename(thread.Id, "开场剪辑");
        var partial = draft with { Answer = "剪辑中", Tools = Enumerable.Repeat("preview_frame", 1200).ToArray() };
        store.Checkpoint(thread.Id, "a", partial);
        var saved = Assert.Single(History().List());
        Assert.Equal("开场剪辑", saved.Title);
        Assert.Equal(1200, saved.Turns.Single().Tools.Length);
        Assert.Throws<ArgumentException>(() => store.Rename(thread.Id, " "));
        store.Checkpoint(thread.Id, "a", partial with { Pending = null, Answer = "完成" });
        Assert.Throws<IOException>(() => store.Checkpoint(thread.Id, "a", partial));
        Assert.Equal("完成", History().List().Single().Turns.Single().Answer);
    }

    /// <summary>Keep service and project identities out of history files.</summary>
    [Fact]
    public void IsolatesProjectsAndEndpointsWithoutPersistingTheirKeys()
    {
        History("private-project", "https://example.invalid/private-endpoint").Append(null, Turn());
        History("other-project", "https://example.invalid/private-endpoint").Append(null, Turn("other project"));
        History("private-project", "https://other.invalid/v1").Append(null, Turn("other endpoint"));

        Assert.Equal("prompt", Assert.Single(History("private-project", "https://example.invalid/private-endpoint").List()).Title);
        Assert.Equal("other project", Assert.Single(History("other-project", "https://example.invalid/private-endpoint").List()).Title);
        Assert.Equal("other endpoint", Assert.Single(History("private-project", "https://other.invalid/v1").List()).Title);
        foreach (string file in Directory.GetFiles(root, "*.json", SearchOption.AllDirectories))
        {
            string json = File.ReadAllText(file);
            Assert.DoesNotContain("private-project", json);
            Assert.DoesNotContain("private-endpoint", json);
        }
    }

    /// <summary>Avoid destroying unreadable conversations.</summary>
    [Fact]
    public void IgnoresCorruptEntriesAndRefusesToOverwriteThem()
    {
        var history = History();
        var thread = history.Append(null, Turn());
        string file = Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
        File.WriteAllText(file, "{broken");

        Assert.Empty(history.List());
        Assert.ThrowsAny<JsonException>(() => history.Append(thread.Id, Turn("next")));
    }

    /// <summary>Treat conversation IDs as opaque data during file operations.</summary>
    [Fact]
    public void HashesIdsForLookupAndDeletion()
    {
        var history = History();
        string outside = Path.Combine(root, "outside.txt");
        Directory.CreateDirectory(root);
        File.WriteAllText(outside, "keep");

        Assert.Throws<KeyNotFoundException>(() => history.Append("../outside", Turn()));
        history.Delete("../outside");
        Assert.Equal("keep", File.ReadAllText(outside));

        var thread = history.Append(null, Turn());
        Assert.Equal(thread.Id, Assert.Single(history.List()).Id);
        history.Delete(thread.Id);
        Assert.Empty(history.List());
        Assert.Equal("keep", File.ReadAllText(outside));
    }

    /// <summary>Verify atomic and private history replacement.</summary>
    [Fact]
    public void WritesAtomicallyWithOwnerOnlyPermissions()
    {
        var history = History();
        var thread = history.Append(null, Turn());
        history.Append(thread.Id, Turn("next"));

        string file = Assert.Single(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
        Assert.Equal(2, Assert.Single(history.List()).Turns.Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            string directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(directory));
        }
    }

    /// <summary>Apply the storage budget to encoded text.</summary>
    [Fact]
    public void EnforcesUtf8ByteLimitsAndValidText()
    {
        var history = History();
        string tooLong = new string('a', 1024 * 1024) + "é";
        Assert.Throws<ArgumentException>(() => history.Append(null, Turn(tooLong)));
        Assert.Throws<ArgumentException>(() => history.Append(null, Turn("\ud800")));
        Assert.Empty(history.List());
    }
}
