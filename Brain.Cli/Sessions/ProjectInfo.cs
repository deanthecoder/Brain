// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// either in source code form or as a compiled binary, for any purpose.
//
// If you modify the code, please retain this copyright header,
// and consider contributing back to the repository or letting us know
// about your modifications. Your contributions are valued!
//
// THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND.

using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Brain.Cli.Sessions;

internal record ProjectInfo(string Name, string Repository, string Folder, string Branch, string Commit, bool Dirty, int? Ahead)
{
    public static ProjectInfo Inspect(string cwd)
    {
        var directory = new DirectoryInfo(cwd);
        if (!directory.Exists)
            throw new DirectoryNotFoundException($"Project folder not found: {cwd}");

        string Git(params string[] args)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            var errors = process.StandardError.ReadToEndAsync();
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            errors.GetAwaiter().GetResult();
            return process.ExitCode == 0 ? text.Trim() : null;
        }

        var root = Git("rev-parse", "--show-toplevel");
        if (root == null)
            return new ProjectInfo(directory.Name, null, ".", null, null, false, null);
        return new ProjectInfo(new DirectoryInfo(root).Name, CleanRemote(Git("remote", "get-url", "origin")),
            Path.GetRelativePath(root, cwd).Replace('\\', '/'), Git("branch", "--show-current"),
            Git("rev-parse", "--verify", "HEAD"), !string.IsNullOrEmpty(Git("--no-optional-locks", "status", "--porcelain")),
            int.TryParse(Git("rev-list", "--count", "@{upstream}..HEAD"), out var count) ? count : null);
    }

    internal static string CleanRemote(string remote)
    {
        if (string.IsNullOrEmpty(remote))
            return null;
        remote = Regex.Replace(remote, @"^git@([^:]+):", "ssh://git@$1/");
        if (!Uri.TryCreate(remote, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "ssh" or "http"))
            return null;
        var clean = new UriBuilder(uri) { UserName = uri.Scheme == "ssh" ? "git" : "", Password = "", Query = "", Fragment = "" };
        return clean.Uri.AbsoluteUri.TrimEnd('/');
    }

    public bool Matches(ProjectInfo local)
    {
        static string Key(string remote)
        {
            var uri = new Uri(remote);
            return uri.Host + Regex.Replace(uri.AbsolutePath, @"\.git$", "");
        }
        if (Repository != null)
            return local.Repository != null && Key(Repository) == Key(local.Repository) && Folder == local.Folder;
        return Name.Equals(local.Name, StringComparison.OrdinalIgnoreCase) && Folder == local.Folder;
    }
}
