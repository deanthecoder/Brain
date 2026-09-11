// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// either in source code form or as a compiled binary, for any purpose.
//
// If you modify the code, please retain this copyright header,
// and consider contributing back to the repository or letting us know
// about your modifications. Your contributions are valued!
//
// THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND.

using Brain.Cli;
using Brain.Cli.Storage;
using Brain.Cli.Syncing;
using DTC.Core;
using System.Text.Json;

namespace Brain.Tests;

[TestFixture]
public sealed class BrainAppTests
{
    [Test]
    public void GivenHomeOptionCheckStorageIsCreatedThere()
    {
        using var home = new TempDirectory();

        var result = new BrainApp().Run(["--home", home.FullName, "add", "@Erica remembers PLAT-123"]);
        var store = new BrainStore(home);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(store.LoadPeople(), Is.EquivalentTo(new[] { "Erica" }));
            Assert.That(store.LoadEntries().Single().References, Is.EqualTo(new[] { "PLAT-123" }));
        });
    }

    [Test]
    public void GivenSingleDashHomeSwitchCheckStorageIsCreatedThere()
    {
        using var home = new TempDirectory();

        var result = new BrainApp().Run(["-home", home.FullName, "add", "A remembered thought"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(new BrainStore(home).LoadEntries(), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void GivenUnrecognisedSingleWordCheckNothingIsRemembered()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);

        var result = new BrainApp(store).Run(["peopel"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(2));
            Assert.That(store.LoadEntries(), Is.Empty);
        });
    }

    [Test]
    public void GivenQuotedMultiWordThoughtCheckItIsRemembered()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);

        var result = new BrainApp(store).Run(["this is a test"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(store.LoadEntries().Single().Text, Is.EqualTo("this is a test"));
        });
    }

    [Test]
    public void GivenDueConnectedDriveCheckCapturePullsThenPushes()
    {
        using var home = new TempDirectory();
        var synchroniser = new TestSynchroniser();
        var app = new BrainApp(new BrainStore(home), _ => synchroniser);

        var result = app.Run(["A remembered thought"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(synchroniser.PullCount, Is.EqualTo(1));
            Assert.That(synchroniser.PushCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void GivenDueAutomaticSyncCheckFeedbackIsShownOnce()
    {
        using var home = new TempDirectory();
        var app = new BrainApp(new BrainStore(home), _ => new TestSynchroniser());

        var error = RunError(app, ["A remembered thought"]);

        Assert.That(error, Is.EqualTo("Syncing with Google Drive..." + Environment.NewLine));
    }

    [Test]
    public void GivenReadOnlyCommandWithoutDuePullCheckSyncFeedbackIsNotShown()
    {
        using var home = new TempDirectory();
        var app = new BrainApp(new BrainStore(home), _ => new TestSynchroniser { IsPullDue = false });

        var error = RunError(app, ["recent"]);

        Assert.That(error, Is.Empty);
    }

    [Test]
    public void GivenOfflineFlagCheckAutomaticSyncIsSkipped()
    {
        using var home = new TempDirectory();
        var synchroniser = new TestSynchroniser();
        var app = new BrainApp(new BrainStore(home), _ => synchroniser);

        var result = app.Run(["--offline", "A remembered thought"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(synchroniser.PullCount, Is.Zero);
            Assert.That(synchroniser.PushCount, Is.Zero);
        });
    }

    [Test]
    public void GivenOfflineHelpCheckNothingIsRemembered()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);

        var result = new BrainApp(store).Run(["--offline", "--help"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(store.LoadEntries(), Is.Empty);
        });
    }

    [Test]
    public void GivenDriveConnectArgumentCheckUsageFails()
    {
        using var home = new TempDirectory();

        var result = new BrainApp(new BrainStore(home)).Run(["drive", "connect", "credentials.json"]);

        Assert.That(result, Is.EqualTo(2));
    }

    [Test]
    public void GivenRecentlyPulledConnectedDriveCheckRecallDoesNotPullAgain()
    {
        using var home = new TempDirectory();
        var synchroniser = new TestSynchroniser { IsPullDue = false };
        var app = new BrainApp(new BrainStore(home), _ => synchroniser);

        var result = app.Run(["recall", "anything"]);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(1));
            Assert.That(synchroniser.PullCount, Is.Zero);
        });
    }

    [Test]
    public void GivenTodoThoughtCheckTodosCollatesIt()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);
        store.Append(new Brain.Cli.Models.BrainEntry(
            "legacy-entry",
            DateTimeOffset.UtcNow.AddDays(-1),
            "An old todo",
            null,
            null,
            ["todo"],
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>()));
        var app = new BrainApp(store);

        var output = RunText(app, ["Buy", "flowers", "#todo"]);
        var todos = store.LoadEntries().Where(x => x.IsTodo).ToArray();
        var todoJson = RunJson(app, ["todos", "--json"]);
        var peopleJson = RunJson(app, ["people", "--json"]);

        Assert.Multiple(() =>
        {
            Assert.That(todos, Has.Length.EqualTo(1));
            Assert.That(todos[0].People, Is.Empty);
            Assert.That(output, Does.Contain("Tags:").And.Contain("#todo"));
            Assert.That(output, Does.Not.Contain("People: todo"));
            Assert.That(output, Does.Not.Contain("Todo: yes"));
            Assert.That(todoJson[0].GetProperty("people").GetArrayLength(), Is.Zero);
            Assert.That(peopleJson.GetArrayLength(), Is.Zero);
        });
    }

    [Test]
    public void GivenRecentEntriesCheckMostRecentIsShownLast()
    {
        using var home = new TempDirectory();
        var store = StoreMatchingEntries(home, 3);
        var app = new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false });

        var results = RunJson(app, ["recent", "2", "--json"]);

        Assert.That(results.EnumerateArray().Select(x => x.GetProperty("id").GetString()),
            Is.EqualTo(new[] { "entry-1", "entry-2" }));
    }

    [Test]
    public void GivenHashtaggedThoughtCheckCleanAndOriginalTextAreStored()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);

        var result = new BrainApp(store).Run(["Renew", "the", "domain", "#Admin", "#todo"]);
        var entry = store.LoadEntries().Single();

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Zero);
            Assert.That(entry.Text, Is.EqualTo("Renew the domain"));
            Assert.That(entry.OriginalText, Is.EqualTo("Renew the domain #Admin #todo"));
            Assert.That(entry.Tags, Is.EqualTo(new[] { "admin", "todo" }));
            Assert.That(entry.IsTodo, Is.True);
        });
    }

    [Test]
    public void GivenDuplicateThoughtCheckExistingEntryIsKeptAndSecondPushIsSkipped()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);
        var synchroniser = new TestSynchroniser();
        var app = new BrainApp(store, _ => synchroniser);

        var firstResult = app.Run(["A remembered thought"]);
        var secondResult = app.Run(["a REMEMBERED thought"]);

        Assert.Multiple(() =>
        {
            Assert.That(firstResult, Is.Zero);
            Assert.That(secondResult, Is.Zero);
            Assert.That(store.LoadEntries(), Has.Count.EqualTo(1));
            Assert.That(synchroniser.PushCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void GivenSameTextWithDifferentTagsCheckBothEntriesAreRemembered()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);
        var app = new BrainApp(store);

        app.Run(["A remembered thought #home"]);
        app.Run(["A remembered thought #work"]);

        Assert.That(store.LoadEntries(), Has.Count.EqualTo(2));
    }

    [Test]
    public void GivenInterspersedTagsCheckRecallPreservesTheirCapturedOrder()
    {
        using var home = new TempDirectory();
        var app = new BrainApp(new BrainStore(home), _ => new TestSynchroniser { IsPullDue = false });

        app.Run(["#todo", "Ensure", "#Brain", "does", "foo"]);

        var output = RunText(app, ["recall", "Ensure"]);

        Assert.That(output, Does.Contain("#todo Ensure #Brain does foo"));
    }

    [Test]
    public void GivenRecallWithoutCountCheckAllMatchesAreReturned()
    {
        using var home = new TempDirectory();
        var store = StoreMatchingEntries(home, 25);

        var results = RunJson(new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false }), ["recall", "matching", "--json"]);

        Assert.That(results.GetArrayLength(), Is.EqualTo(25));
    }

    [Test]
    public void GivenRecallCountCheckMatchesAreLimited()
    {
        using var home = new TempDirectory();
        var store = StoreMatchingEntries(home, 5);

        var results = RunJson(new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false }), ["recall", "matching", "-count", "3", "--json"]);

        Assert.That(results.GetArrayLength(), Is.EqualTo(3));
    }

    [Test]
    public void GivenMultipleRecallArgumentsCheckTheyAreAnded()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);
        store.Append(Entry("both", "Plan the new project todo"));
        store.Append(Entry("phrase", "Plan the new project"));
        store.Append(Entry("todo-only", "An unrelated todo"));

        var results = RunJson(
            new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false }),
            ["recall", "new project", "todo", "--json"]);

        Assert.That(results.EnumerateArray().Select(x => x.GetProperty("entry").GetProperty("id").GetString()),
            Is.EqualTo(new[] { "both" }));
    }

    [Test]
    public void GivenMultipleForgetIdsCheckAllEntriesAreForgotten()
    {
        using var home = new TempDirectory();
        var store = StoreMatchingEntries(home, 3);
        var app = new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false });

        var results = RunJson(app, ["forget", "entry-0", "entry-2", "--json"]);

        Assert.Multiple(() =>
        {
            Assert.That(store.LoadEntries().Select(x => x.Id), Is.EqualTo(new[] { "entry-1" }));
            Assert.That(results.EnumerateArray().Select(x => x.GetProperty("id").GetString()),
                Is.EqualTo(new[] { "entry-0", "entry-2" }));
            Assert.That(results.EnumerateArray().Select(x => x.GetProperty("forgotten").GetBoolean()),
                Is.All.True);
        });
    }

    [Test]
    public void GivenReplacementContentCheckOldEntryIsForgottenAndNewEntryIsReturned()
    {
        using var home = new TempDirectory();
        var store = StoreMatchingEntries(home, 1);
        var app = new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false });

        var result = RunJson(app, ["replace", "entry-0", "This", "is", "the", "new", "content", "#updated", "--json"]);
        var replacement = store.LoadEntries().Single();

        Assert.Multiple(() =>
        {
            Assert.That(result.GetProperty("replacedId").GetString(), Is.EqualTo("entry-0"));
            Assert.That(result.GetProperty("entry").GetProperty("id").GetString(), Is.EqualTo(replacement.Id));
            Assert.That(replacement.Id, Is.Not.EqualTo("entry-0"));
            Assert.That(replacement.Text, Is.EqualTo("This is the new content"));
            Assert.That(replacement.Tags, Is.EqualTo(new[] { "updated" }));
            Assert.That(store.GetSyncFiles().Select(x => x.Name), Does.Contain("forgotten-entry-0.json"));
        });
    }

    [Test]
    public void GivenTagsCheckTableUsesColumnsWithoutHashPrefixes()
    {
        var tags = Enumerable.Range(1, 12)
            .Select(x => new BrainApp.TagSummary($"tag{x:00}", x))
            .ToArray();

        var lines = BrainApp.FormatTagTable(tags);

        Assert.Multiple(() =>
        {
            Assert.That(lines, Has.Count.LessThan(tags.Length));
            Assert.That(lines, Has.All.Length.LessThanOrEqualTo(80));
            Assert.That(lines, Has.All.Not.Contains("#"));
            Assert.That(lines.Any(x => x.Contains("     ")), Is.True);
            Assert.That(string.Join(' ', lines), Does.Contain("tag01 (1)").And.Contain("tag12 (12)"));
        });
    }

    [Test]
    public void GivenStatsJsonCheckExactCountsAndBytesAreReturned()
    {
        using var home = new TempDirectory();
        var store = new BrainStore(home);
        store.Append(new Brain.Cli.Models.BrainEntry(
            "entry-1",
            DateTimeOffset.UtcNow,
            "A todo",
            null,
            null,
            ["Erica"],
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            IsTodo: true,
            Tags: ["todo"]));

        var stats = RunJson(new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false }), ["stats", "--json"]);

        Assert.Multiple(() =>
        {
            Assert.That(stats.GetProperty("rememberedCount").GetInt32(), Is.EqualTo(1));
            Assert.That(stats.GetProperty("todoCount").GetInt32(), Is.EqualTo(1));
            Assert.That(stats.GetProperty("peopleCount").GetInt32(), Is.EqualTo(1));
            Assert.That(stats.GetProperty("tagCount").GetInt32(), Is.EqualTo(1));
            Assert.That(stats.GetProperty("attachments").GetProperty("fileCount").GetInt32(), Is.Zero);
            Assert.That(stats.GetProperty("total").GetProperty("bytes").GetInt64(), Is.GreaterThan(0));
        });
    }

    [Test]
    public void GivenAttachedFileCheckItCanBeExtractedAfterSourceIsDeleted()
    {
        using var home = new TempDirectory();
        var sourcePath = Path.Combine(home.FullName, "developer logo.png");
        File.WriteAllText(sourcePath, "logo bytes");
        var store = new BrainStore(home);
        var app = new BrainApp(store, _ => new TestSynchroniser { IsPullDue = false });

        var added = RunJson(app, ["add", $"My developer logo @file:\"{sourcePath}\"", "--json"]);
        File.Delete(sourcePath);
        var output = Path.Combine(home.FullName, "output");
        var extracted = RunJson(app, ["extract", added.GetProperty("id").GetString(), "--to", output, "--json"]);
        var extractedPath = extracted[0].GetProperty("path").GetString();

        Assert.Multiple(() =>
        {
            Assert.That(added.GetProperty("text").GetString(), Is.EqualTo("My developer logo"));
            Assert.That(added.GetProperty("attachments").GetArrayLength(), Is.EqualTo(1));
            Assert.That(extractedPath, Is.EqualTo(Path.Combine(output, "developer logo.png")));
            Assert.That(File.ReadAllText(extractedPath), Is.EqualTo("logo bytes"));
        });
    }

    private static BrainStore StoreMatchingEntries(DirectoryInfo home, int count)
    {
        var store = new BrainStore(home);
        for (var index = 0; index < count; index++)
        {
            store.Append(new Brain.Cli.Models.BrainEntry(
                $"entry-{index}",
                DateTimeOffset.UtcNow.AddSeconds(index),
                $"A matching thought {index}",
                null,
                null,
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>()));
        }

        return store;
    }

    private static Brain.Cli.Models.BrainEntry Entry(string id, string text) => new(
        id,
        DateTimeOffset.UtcNow,
        text,
        null,
        null,
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>());

    private static JsonElement RunJson(BrainApp app, string[] args)
    {
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.That(app.Run(args), Is.Zero);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        using var document = JsonDocument.Parse(output.ToString());
        return document.RootElement.Clone();
    }

    private static string RunText(BrainApp app, string[] args)
    {
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.That(app.Run(args), Is.Zero);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        return output.ToString();
    }

    private static string RunError(BrainApp app, string[] args)
    {
        var originalError = Console.Error;
        using var output = new StringWriter();
        try
        {
            Console.SetError(output);
            Assert.That(app.Run(args), Is.Zero);
        }
        finally
        {
            Console.SetError(originalError);
        }

        return output.ToString();
    }

    private sealed class TestSynchroniser : IBrainSynchroniser
    {
        public bool CanSynchroniseAutomatically => true;

        public bool IsPullDue { get; set; } = true;

        public int PullCount { get; private set; }

        public int PushCount { get; private set; }

        public DriveSyncResult Pull()
        {
            PullCount++;
            return new DriveSyncResult(0, 0);
        }

        public DriveSyncResult Push()
        {
            PushCount++;
            return new DriveSyncResult(0, 0);
        }

        public DriveSyncResult Sync()
        {
            Pull();
            Push();
            return new DriveSyncResult(0, 0);
        }
    }
}
