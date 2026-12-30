// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// either in source code form or as a compiled binary, for any purpose.
//
// If you modify the code, please retain this copyright header,
// and consider contributing back to the repository or letting us know
// about your modifications. Your contributions are valued!
//
// THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND.

using System.Text.Json;
using Brain.Cli.Storage;
using Brain.Cli.Syncing;
using DTC.Core.Extensions;

namespace Brain.Cli.Sessions;

internal static class SessionCommands
{
    private record Link(string Id, string Revision, string ThreadId);

    public static int Run(BrainStore store, string[] args, bool offline, bool json)
    {
        try
        {
            var title = BrainApp.RemoveOption(args, out args, "--title");
            var thread = BrainApp.RemoveOption(args, out args, "--thread");
            var destination = BrainApp.RemoveOption(args, out args, "--to");
            var messagesOnly = BrainApp.RemoveFlag(args, out args, "--messages-only");
            var command = args.FirstOrDefault()?.ToLowerInvariant();
            if (command is not ("save" or "restore" or "list" or "forget" or "status")
                || args.Length != (command is "restore" or "forget" ? 2 : 1)
                || command != "save" && (title != null || thread != null || messagesOnly)
                || command != "restore" && destination != null)
                throw new BrainUsageException("Use brain session save [--thread <id>] [--title <name>] [--messages-only], list, status, restore <id> [--to <folder>], or forget <id>.");

            var home = new DirectoryInfo(Environment.GetEnvironmentVariable("CODEX_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"));
            var folder = store.Home.GetDir("sessions");
            var links = folder.GetDir(offline ? "offline-links" : "links");
            links.Create();
            using var storage = new SessionStorage(folder.GetDir("offline"),
                offline ? null : new GoogleDriveSync(store).CreateService());
            var list = storage.Snapshots.OrderByDescending(x => x.Info.SavedUtc).ToArray();
            if (command is "list" or "status")
            {
                if (command == "status")
                {
                    var current = Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
                    var link = Guid.TryParse(current, out _) ? ReadLink(links, current) : null;
                    var state = link == null ? "not saved" : list.Any(x => x.Info.Revision == link.Revision)
                        ? "latest saved revision" : "remote changed or removed";
                    if (json)
                        Print(new { offline, threadId = current, session = link?.Id, state, count = list.Length });
                    else
                        Console.WriteLine($"{list.Length} saved sessions. Current thread: {state}.");
                    return 0;
                }
                if (json)
                    Print(list.Select(s => s.Info));
                else
                {
                    Console.WriteLine(offline ? "Offline sessions" : "Google Drive sessions");
                    foreach (var s in list.Select(x => x.Info))
                        Console.WriteLine($"{s.Id}  {s.Project.Name}  {s.Title}  {s.Machine}  {s.SavedUtc:u}  {s.Bytes:N0} bytes");
                }
                return 0;
            }

            var archive = new SessionArchive(storage);
            if (command == "save")
            {
                var source = new Rollout(home, thread ?? Environment.GetEnvironmentVariable("CODEX_THREAD_ID")
                    ?? Environment.GetEnvironmentVariable("CODEX_SESSION_ID"));
                var project = ProjectInfo.Inspect(source.Cwd);
                var link = ReadLink(links, source.Id);
                var previous = list.FirstOrDefault(s => s.Info.Revision == link?.Revision);
                var diverged = link != null && previous == null && list.Any(s => s.Info.Id == link.Id);
                if (string.IsNullOrWhiteSpace(title))
                {
                    using var server = new CodexServer(home);
                    title = server.Title(source.Id) ?? previous?.Info.Title ?? project.Name;
                }
                var info = new SessionInfo(previous?.Info.Id ?? Guid.NewGuid().ToString("N")[..12],
                    Guid.NewGuid().ToString("N"), source.Id, title, Environment.MachineName, DateTimeOffset.UtcNow,
                    project, 0, 0, 0, 0);
                var snapshot = archive.Pack(info, source.CompletedHistory(messagesOnly));
                storage.Publish(snapshot, previous);
                WriteLink(links, snapshot.Info, source.Id);
                if (json)
                    Print(new { saved = snapshot.Info, offline, diverged, messagesOnly });
                else
                {
                    Console.WriteLine($"Saved {snapshot.Info.Id} ({title}) to {(offline ? "local storage" : "Google Drive")}, {snapshot.Info.Bytes:N0} bytes, {snapshot.Info.OmittedImages} omitted images.");
                    if (diverged)
                        Console.WriteLine("The remote session changed. Saved your copy separately.");
                    if (project.Dirty || project.Ahead > 0)
                        Console.WriteLine("Local changes or unpushed commits are not included.");
                }
                return 0;
            }

            var matches = list.Where(s => s.Info.Id == args[1] || s.Info.Revision == args[1]).ToArray();
            if (matches.Length != 1)
                throw new BrainUsageException("No unique session found. Use the exact ID or revision from brain session list --json.");
            var selected = matches[0];
            if (command == "forget")
            {
                storage.Forget(selected);
                if (json)
                    Print(new { forgotten = selected.Info.Id, offline });
                else
                    Console.WriteLine($"Forgot session {selected.Info.Id}.");
                return 0;
            }

            return Restore(home, links, archive, selected, destination, json);
        }
        catch (Exception ex)
        {
            if (json)
                Console.Error.WriteLine(JsonSerializer.Serialize(new { error = ex.Message }));
            else
                Console.Error.WriteLine(ex.Message);
            return ex is BrainUsageException ? 2 : 1;
        }
    }

    private static int Restore(DirectoryInfo home, DirectoryInfo links, SessionArchive archive, Snapshot snapshot,
        string destination, bool json)
    {
        var info = snapshot.Info;
        var project = info.Project;
        using var server = new CodexServer(home);
        var projects = server.Projects().ToArray();
        var cwd = destination == null ? FindProject(project, projects.Select(x => x.Path)) : Path.GetFullPath(destination);
        var local = ProjectInfo.Inspect(cwd);
        if (project.Repository != null && !project.Matches(local))
            throw new BrainUsageException($"Expected {project.Repository}, subfolder {project.Folder}. Check --to.");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var projectId = projects.FirstOrDefault(x => x.Path.Equals(cwd, comparison)).Id;
        var existing = links.EnumerateFiles("*.json").Select(f => ReadLink(links, Path.GetFileNameWithoutExtension(f.Name)))
            .FirstOrDefault(l => l.Revision == info.Revision && home.GetDir("sessions").Exists &&
                home.GetDir("sessions").EnumerateFiles($"rollout-*-{l.ThreadId}.jsonl*", SearchOption.AllDirectories).Any());
        var id = existing?.ThreadId;
        if (id == null)
        {
            var now = DateTime.Now;
            var stagingId = Guid.NewGuid().ToString();
            var folder = home.GetDir("sessions").GetDir(now.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture));
            folder.Create();
            var path = folder.GetFile($"rollout-{now:yyyy-MM-ddTHH-mm-ss}-{stagingId}.jsonl").FullName;
            var temp = folder.GetFile(stagingId + ".partial").FullName;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew))
                    archive.Unpack(snapshot, stream, stagingId, cwd);
                projectId ??= server.RegisterProject(cwd);
                File.Move(temp, path);
                id = server.Import(stagingId, cwd, info.Title, projectId);
                WriteLink(links, info, id);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        var mismatch = local.Commit != project.Commit;
        if (json)
            Print(new { session = info, threadId = id, cwd, projectId, alreadyPresent = existing != null, local, commitMismatch = mismatch });
        else
        {
            Console.WriteLine($"{(existing != null ? "Already present" : "Restored")} {info.Title} in {cwd}. Codex thread {id}");
            if (mismatch || project.Dirty || local.Dirty)
                Console.WriteLine("The checkout may differ from the saved project. No Git files were changed.");
        }
        return 0;
    }

    private static string FindProject(ProjectInfo project, IEnumerable<string> paths)
    {
        if (project.Matches(ProjectInfo.Inspect(Environment.CurrentDirectory)))
            return Environment.CurrentDirectory;
        var matches = paths.Where(Directory.Exists).Where(p => project.Matches(ProjectInfo.Inspect(p))).Distinct().ToArray();
        if (matches.Length == 1)
            return matches[0];
        throw new BrainUsageException($"Select the checkout of {project.Repository ?? project.Name} with --to <folder>. Clone it first if missing.");
    }

    private static Link ReadLink(DirectoryInfo links, string threadId)
    {
        var file = links.GetFile(threadId + ".json");
        return file.Exists ? JsonSerializer.Deserialize<Link>(File.ReadAllBytes(file.FullName)) : null;
    }

    private static void WriteLink(DirectoryInfo links, SessionInfo info, string threadId)
    {
        var link = new Link(info.Id, info.Revision, threadId);
        File.WriteAllBytes(links.GetFile(threadId + ".json").FullName, JsonSerializer.SerializeToUtf8Bytes(link));
    }

    private static void Print(object result) => Console.WriteLine(JsonSerializer.Serialize(result, BrainJson.Options));
}
