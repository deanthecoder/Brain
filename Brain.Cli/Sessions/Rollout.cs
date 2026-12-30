// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// either in source code form or as a compiled binary, for any purpose.
//
// If you modify the code, please retain this copyright header,
// and consider contributing back to the repository or letting us know
// about your modifications. Your contributions are valued!
//
// THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DTC.Core.Extensions;
using ZstdSharp;

namespace Brain.Cli.Sessions;

/// <summary>
/// Reads Codex's local rollout format without editing it. A paginated fork stores only
/// the tail of its history. Its parent ordinal is exclusive and includes the header.
/// </summary>
internal sealed class Rollout
{
    private readonly DirectoryInfo m_home;
    private readonly FileInfo m_file;
    private readonly JsonObject m_header;

    public string Cwd => (string)m_header["cwd"];
    public string Id => (string)m_header["id"];

    public Rollout(DirectoryInfo home, string id)
    {
        m_home = home;
        if (!Guid.TryParseExact(id, "D", out _))
            throw new BrainUsageException("Run in Codex or supply --thread <Codex thread ID>.");

        m_file = new[] { home.GetDir("sessions"), home.GetDir("archived_sessions") }
            .Where(folder => folder.Exists)
            .SelectMany(folder => folder.EnumerateFiles($"rollout-*-{id}.jsonl*", SearchOption.AllDirectories))
            .FirstOrDefault(f => f.Name.EndsWith(".jsonl") || f.Name.EndsWith(".jsonl.zst"))
            ?? throw new IOException($"No local Codex rollout found for {id}.");
        m_header = JsonNode.Parse(Lines().First())?["payload"]?.AsObject();
        if (m_header == null || Id != id || string.IsNullOrWhiteSpace(Cwd))
            throw new InvalidDataException("Invalid Codex session header.");
    }

    private IEnumerable<string> Lines()
    {
        using var file = m_file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var decompressed = m_file.Extension == ".zst" ? new DecompressionStream(file) : null;
        using var reader = new StreamReader((Stream)decompressed ?? file);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    private IEnumerable<string> History(HashSet<string> seen, int? limit = null)
    {
        if (!seen.Add(Id))
            throw new InvalidDataException("Circular Codex fork history.");
        var parentRef = m_header["history_base"];
        if ((parentRef?["end_ordinal_exclusive"] ?? m_header["forked_from_ordinal_exclusive"]) is JsonValue ordinal)
        {
            var parent = new Rollout(m_home, (string)(parentRef?["thread_id"] ?? m_header["forked_from_id"]));
            foreach (var line in parent.History(seen, ordinal.GetValue<int>()))
                yield return line;
        }

        var next = (int?)m_header.Parent?["ordinal"] + 1 ?? 1;
        foreach (var line in Lines().Skip(1))
        {
            if (limit.HasValue)
            {
                var ordinalValue = (int?)JsonNode.Parse(line)?["ordinal"] ?? next;
                if (ordinalValue >= limit)
                    break;
                next = ordinalValue + 1;
            }
            yield return line;
        }
        if (limit.HasValue && next < limit)
            throw new InvalidDataException("Missing parent history in Codex fork.");
    }

    public IEnumerable<string> CompletedHistory(bool messagesOnly)
    {
        // The command may itself be inside an unfinished turn. Freeze the boundary
        // before uploading anything so the remote snapshot can be resumed immediately.
        var last = 0;
        var index = 0;
        foreach (var line in History(new HashSet<string>()))
        {
            index++;
            if (line.AsSpan(0, Math.Min(256, line.Length)).Contains("\"task_complete\"", StringComparison.Ordinal)
                && JsonNode.Parse(line)?["payload"]?["type"]?.GetValue<string>() == "task_complete")
                last = index;
        }
        if (last == 0)
            throw new InvalidDataException("No completed Codex turn yet. Save after the first response finishes.");

        var header = JsonNode.Parse(Lines().First()).AsObject();
        var meta = header["payload"].AsObject();
        foreach (var field in new[] { "forked_from_id", "forked_from_ordinal_exclusive", "history_base", "base_instructions",
                     "dynamic_tools", "git", "developer_instructions", "environment" })
            meta.Remove(field);
        yield return header.ToJsonString();

        foreach (var line in History(new HashSet<string>()).Take(last))
        {
            var row = JsonNode.Parse(line).AsObject();
            var item = row["payload"].AsObject();
            var type = (string)item["type"];
            switch ((string)row["type"])
            {
                case "event_msg":
                    if (type is "thread_settings_applied" or "token_count" or "agent_reasoning" or "agent_reasoning_raw_content")
                        continue;
                    var kind = (string)item["item"]?["type"];
                    if (kind == "Reasoning" || messagesOnly && type is not ("task_started" or "task_complete" or "user_message" or "agent_message")
                        && kind is not ("UserMessage" or "AgentMessage"))
                        continue;
                    break;
                case "response_item":
                    if (type is "reasoning" or "additional_tools" || (string)item["role"] is "developer" or "system"
                        || messagesOnly && type != "message")
                        continue;
                    item.Remove("encrypted_content");
                    item.Remove("encrypted_function_args");
                    item.Remove("internal_chat_message_metadata_passthrough");
                    break;
                case "turn_context":
                    // Policies and absolute workspace roots belong to the destination.
                    item.Remove("developer_instructions");
                    item.Remove("user_instructions");
                    item.Remove("permission_profile");
                    item.Remove("active_permission_profile");
                    item["approval_policy"] = "on-request";
                    item["sandbox_policy"] = new JsonObject { ["type"] = "read-only" };
                    break;
                case "compacted" when !messagesOnly:
                    item.Remove("replacement_history");
                    break;
                default:
                    continue;
            }
            // Keep '+' intact in base64 data. Avoid saving common credentials echoed by tools.
            yield return Secrets.Replace(row.ToJsonString(JsonOptions), "[redacted]");
        }
    }

    internal static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex Secrets = new(
        @"(?:GOCSPX-|gh[pousr]_|github_pat_|sk-(?:proj-)?|ya29\.)[a-zA-Z0-9_.-]{16,}|(?i:Bearer )[\w.-]{20,}");
}
