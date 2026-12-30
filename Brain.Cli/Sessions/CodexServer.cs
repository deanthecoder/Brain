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
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Brain.Cli.Sessions;

/// <summary>
/// One short-lived local app-server connection. No model turn is started.
/// </summary>
internal sealed class CodexServer : IDisposable
{
    private readonly Process m_process;
    private int m_id;

    public CodexServer(DirectoryInfo home)
    {
        var bundled = Environment.GetEnvironmentVariable("CODEX_APP_RUNTIME_CLI_PATH");
        var start = new ProcessStartInfo(File.Exists(bundled) ? bundled : "codex", "app-server --stdio")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["CODEX_HOME"] = home.FullName;
        start.Environment.Remove("CODEX_THREAD_ID");
        start.Environment.Remove("CODEX_SESSION_ID");
        m_process = Process.Start(start);
        m_process.BeginErrorReadLine();
        try
        {
            Call("initialize", new
            {
                clientInfo = new { name = "brain", version = "1.0" },
                capabilities = new { experimentalApi = true }
            });
            Send(new { method = "initialized" });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        m_process.StandardInput.Close();
        if (!m_process.WaitForExit(3000))
            m_process.Kill(entireProcessTree: true);
        m_process.Dispose();
    }

    private void Send(object message) => m_process.StandardInput.WriteLine(JsonSerializer.Serialize(message));

    private JsonNode Call(string method, object parameters)
    {
        var id = ++m_id;
        Send(new { id, method, @params = parameters });
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (true)
        {
            var line = m_process.StandardOutput.ReadLineAsync(timer.Token).AsTask().GetAwaiter().GetResult();
            if (line == null)
                throw new IOException($"Codex exited during {method}.");
            var message = JsonNode.Parse(line);
            if (message["method"] != null)
            {
                if (message["id"] != null)
                    throw new IOException($"Unexpected Codex request: {message["method"]}.");
                continue;
            }
            if ((int?)message["id"] != id)
                continue;
            if (message["error"] != null)
                throw new IOException($"Codex {method} failed: {message["error"]["message"]}");
            return message["result"];
        }
    }

    public string Title(string id) => (string)Call("thread/read", new { threadId = id })["thread"]["name"];

    public IEnumerable<(string Id, string Path)> Projects()
    {
        string cursor = null;
        do
        {
            var page = Call("project/list", new { cursor });
            foreach (var project in page["data"].AsArray())
            foreach (var root in project["roots"].AsArray())
                yield return ((string)project["id"], (string)root["path"]);
            cursor = (string)page["nextCursor"];
        } while (cursor != null);
    }

    public string RegisterProject(string cwd)
    {
        var project = Call("project/create", new
        {
            name = new DirectoryInfo(cwd).Name,
            roots = new[] { new { path = cwd } },
            idempotencyKey = Guid.NewGuid().ToString()
        });
        return (string)project["project"]["id"];
    }

    public string Import(string stagingId, string cwd, string title, string projectId)
    {
        var result = Call("thread/fork", new
        {
            threadId = stagingId, cwd, runtimeWorkspaceRoots = new[] { cwd }, excludeTurns = true
        });
        var threadId = (string)result["thread"]["id"];
        if (!Guid.TryParse(threadId, out _) || threadId == stagingId)
            throw new InvalidDataException("Codex returned an invalid fork.");
        // Paginated history needs its parent. Keep the imported snapshot out of the active sidebar.
        Call("thread/archive", new { threadId = stagingId });
        Call("thread/name/set", new { threadId, name = title });
        if (projectId != null)
            Call("thread/metadata/update", new { threadId, projectId });
        var turns = Call("thread/turns/list", new { threadId, limit = 1 });
        if (turns["data"].AsArray().Count == 0)
            throw new InvalidDataException("Codex did not return the imported history.");
        return threadId;
    }
}
