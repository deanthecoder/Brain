// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// either in source code form or as a compiled binary, for any purpose.
//
// If you modify the code, please retain this copyright header,
// and consider contributing back to the repository or letting us know
// about your modifications. Your contributions are valued!
//
// THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND.

using System.Text;
using System.Text.Json;
using Brain.Cli.Sessions;
using DTC.Core;
using DTC.Core.Extensions;
using ZstdSharp;

namespace Brain.Tests;

[TestFixture]
public class SessionTests
{
    private static SessionInfo NewInfo() => new("session", Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString(),
        "Title", "Machine", DateTimeOffset.UtcNow, null, 0, 0, 0, 0);

    private static string Header(string id) => JsonSerializer.Serialize(new
    {
        ordinal = 0, type = "session_meta", payload = new { id, cwd = "/original", base_instructions = "sourceInstructions" }
    });

    private static string Message(string text) => JsonSerializer.Serialize(new
    {
        type = "response_item", payload = new { type = "message", role = "user", text }
    });

    private static string Unpack(SessionArchive archive, Snapshot snapshot)
    {
        using var buffer = new MemoryStream();
        archive.Unpack(snapshot, buffer, "restored", "/target");
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    [Test]
    public void GivenDuplicateImagesOverBudgetCheckMostRecentlyReferencedImagesSurvive()
    {
        using var temp = new TempDirectory();
        using var store = new SessionStorage(new DirectoryInfo(temp.FullName), null);
        var archive = new SessionArchive(store, 6);
        var info = NewInfo();
        var snapshot = archive.Pack(info, new[]
        {
            Header(info.ThreadId), Message("data:image/png;base64,AAAA"), Message("data:image/png;base64,BBBB"),
            Message("data:image/png;base64,AAAA"), Message("data:image/jpeg;base64,CCCC")
        });
        var result = Unpack(archive, snapshot);
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Info.Images, Is.EqualTo(2));
            Assert.That(snapshot.Info.OmittedImages, Is.EqualTo(1));
            Assert.That(result.Split("base64,AAAA"), Has.Length.EqualTo(3));
            Assert.That(result, Does.Not.Contain("base64,BBBB"));
            Assert.That(result, Does.Contain("data:image/jpeg;base64,CCCC"));
            Assert.That(result, Does.Contain("data:image/png;base64,iVBOR"));
            Assert.That(result, Does.Contain("/target"));
        });
    }

    [Test]
    public void GivenUpdatedSnapshotCheckUnchangedBlocksSurviveReplacementAndForget()
    {
        using var temp = new TempDirectory();
        var dir = new DirectoryInfo(temp.FullName);
        using var store = new SessionStorage(dir, null);
        var archive = new SessionArchive(store);
        var info = NewInfo();
        var lines = new[] { Header(info.ThreadId), Message(new string('x', 4 * 1024 * 1024) + "£"), Message("history") };
        var first = archive.Pack(info, lines);
        store.Publish(first, null);
        var second = archive.Pack(info with { Revision = "second" }, lines.Append(Message("more")));
        store.Publish(second, first);
        using var reopened = new SessionStorage(dir, null);
        var actual = reopened.Snapshots.Single();
        Assert.Multiple(() =>
        {
            Assert.That(actual.History[0], Is.EqualTo(first.History[0]));
            Assert.That(actual.Info.Revision, Is.EqualTo("second"));
            Assert.That(Unpack(new SessionArchive(reopened), actual), Does.Contain("more").And.Contain("history").And.Contain("£"));
        });
        reopened.Forget(actual);
        Assert.That(dir.EnumerateFiles(), Is.Empty);
    }

    [Test]
    public void GivenCorruptCompressedBlockCheckRestoreFails()
    {
        using var temp = new TempDirectory();
        var dir = new DirectoryInfo(temp.FullName);
        using var store = new SessionStorage(dir, null);
        var archive = new SessionArchive(store);
        var info = NewInfo();
        var snapshot = archive.Pack(info, new[] { Header(info.ThreadId) });
        File.WriteAllText(dir.EnumerateFiles().Single().FullName, "corrupt");
        Assert.Throws<InvalidDataException>(() => Unpack(archive, snapshot));
    }

    [Test]
    public void GivenPaginatedForkCheckCompressedParentBoundaryAndIncompleteTurn()
    {
        using var temp = new TempDirectory();
        var home = new DirectoryInfo(temp.FullName);
        var parent = Guid.NewGuid().ToString();
        var child = Guid.NewGuid().ToString();
        var archive = home.CreateSubdirectory("archived_sessions");
        var active = home.CreateSubdirectory("sessions");
        var text = string.Join("\n", Header(parent),
            """{"ordinal":3,"type":"response_item","payload":{"type":"message","role":"user","text":"earlier"}}""",
            """{"ordinal":6,"type":"event_msg","payload":{"type":"task_complete"}}""",
            """{"ordinal":7,"type":"response_item","payload":{"type":"message","text":"afterFork"}}""");
        using var encoder = new Compressor();
        File.WriteAllBytes(archive.GetFile($"rollout-test-{parent}.jsonl.zst").FullName, encoder.Wrap(Encoding.UTF8.GetBytes(text)).ToArray());
        var path = active.GetFile($"rollout-test-{child}.jsonl").FullName;
        File.WriteAllLines(path, new[]
        {
            JsonSerializer.Serialize(new { type = "session_meta", ordinal = 7, payload = new
            {
                id = child, cwd = "/original", history_base = new { thread_id = parent, end_ordinal_exclusive = 7 }
            }}),
            Message("second"),
            """{"type":"response_item","payload":{"type":"message","role":"developer","text":"sourceInstructions"}}""",
            """{"type":"response_item","payload":{"type":"function_call_output","output":"sensitive"}}""",
            """{"type":"event_msg","payload":{"type":"task_complete"}}""",
            Message("save in progress")
        });
        var result = string.Join("\n", new Rollout(home, child).CompletedHistory(true));
        Assert.Multiple(() =>
        {
            Assert.That(result, Does.Contain("earlier").And.Contain("second"));
            Assert.That(result, Does.Not.Contain("afterFork").And.Not.Contain("save in progress"));
            Assert.That(result, Does.Not.Contain("sourceInstructions").And.Not.Contain("sensitive").And.Not.Contain("history_base"));
            Assert.That(File.ReadAllText(path), Does.Contain("save in progress"));
        });
    }

    [TestCase("https://user:secret@github.com/owner/project.git?token=secret", "https://github.com/owner/project.git")]
    [TestCase("git@github.com:owner/project.git", "ssh://git@github.com/owner/project.git")]
    [TestCase("file:///user/private", null)]
    public void GivenOriginCheckPortableRepositoryAddress(string remote, string expected) =>
        Assert.That(ProjectInfo.CleanRemote(remote), Is.EqualTo(expected));
}
