// Code authored by Dean Edis (DeanTheCoder).
// Anyone is free to copy, modify, use, compile, or distribute this software,
// either in source code form or as a compiled binary, for any purpose.
//
// If you modify the code, please retain this copyright header,
// and consider contributing back to the repository or letting us know
// about your modifications. Your contributions are valued!
//
// THE SOFTWARE IS PROVIDED AS IS, WITHOUT WARRANTY OF ANY KIND.

using System.Security.Cryptography;
using System.Text.Json;
using Brain.Cli.Storage;
using DTC.Core.Extensions;
using Google.Apis.Download;
using Google.Apis.Drive.v3;
using Google.Apis.Upload;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace Brain.Cli.Sessions;

internal record SessionInfo(string Id, string Revision, string ThreadId, string Title, string Machine,
    DateTimeOffset SavedUtc, ProjectInfo Project, int Turns, int Images, int OmittedImages, long Bytes);

internal record Snapshot(SessionInfo Info, string[] History, string[] Media)
{
    public IEnumerable<string> Blocks() => History.Concat(Media);
}

/// <summary>
/// Only explicit session commands access this namespace. Publish the manifest last so a
/// failed upload cannot replace the previous working snapshot.
/// </summary>
internal sealed class SessionStorage : IDisposable
{
    private const string Prefix = "brain-session-v1-";
    private const string Head = Prefix + "head-";
    private readonly DirectoryInfo m_local;
    private readonly DriveService m_drive;
    private readonly Dictionary<string, string> m_files = new();
    private readonly List<Snapshot> m_snapshots = new();

    public SessionStorage(DirectoryInfo local, DriveService drive)
    {
        m_local = local;
        m_drive = drive;
        Refresh();
    }

    public IReadOnlyList<Snapshot> Snapshots => m_snapshots;

    public void Dispose() => m_drive?.Dispose();

    private void Refresh()
    {
        m_files.Clear();
        if (m_drive == null)
        {
            m_local.Create();
            foreach (var file in m_local.EnumerateFiles(Prefix + "*"))
                m_files[file.Name] = file.FullName;
        }
        else
        {
            var request = m_drive.Files.List();
            request.Spaces = "appDataFolder";
            request.Q = $"name contains '{Prefix}' and trashed = false";
            request.Fields = "nextPageToken,files(id,name)";
            request.PageSize = 1000;
            do
            {
                var page = request.Execute();
                foreach (var file in page.Files)
                    m_files.TryAdd(file.Name, file.Id);
                request.PageToken = page.NextPageToken;
            } while (request.PageToken != null);
        }

        m_snapshots.Clear();
        foreach (var name in m_files.Keys.Where(x => x.StartsWith(Head, StringComparison.Ordinal)))
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(Read(name), BrainJson.Options);
            if (snapshot?.Info == null || name != Head + snapshot.Info.Revision)
                throw new InvalidDataException("Invalid Brain session manifest.");
            m_snapshots.Add(snapshot);
        }
    }

    public string StoreBlock(byte[] bytes)
    {
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        Put(Prefix + hash, bytes);
        return hash;
    }

    public byte[] LoadBlock(string hash)
    {
        var bytes = Read(Prefix + hash);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != hash)
            throw new InvalidDataException("Corrupt Brain session block.");
        return bytes;
    }

    public void Publish(Snapshot snapshot, Snapshot previous)
    {
        Put(Head + snapshot.Info.Revision, JsonSerializer.SerializeToUtf8Bytes(snapshot, BrainJson.Options));
        m_snapshots.Add(snapshot);
        if (previous != null)
            Forget(previous);
    }

    public void Forget(Snapshot snapshot)
    {
        Delete(Head + snapshot.Info.Revision);
        Refresh();
        var retained = m_snapshots.SelectMany(s => s.Blocks()).ToHashSet();
        foreach (var hash in snapshot.Blocks().Distinct().Except(retained))
            Delete(Prefix + hash);
    }

    private byte[] Read(string name)
    {
        if (!m_files.TryGetValue(name, out var id))
            throw new InvalidDataException("Incomplete session. Refresh the list and retry.");
        if (m_drive == null)
            return File.ReadAllBytes(id);

        using var buffer = new MemoryStream();
        var result = m_drive.Files.Get(id).DownloadWithStatus(buffer);
        if (result.Status != DownloadStatus.Completed)
            throw result.Exception ?? new IOException("Session download failed.");
        return buffer.ToArray();
    }

    private void Put(string name, byte[] bytes)
    {
        if (m_files.ContainsKey(name))
            return;
        if (m_drive == null)
        {
            var file = m_local.GetFile(name);
            var temp = m_local.GetFile(Guid.NewGuid() + ".partial").FullName;
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file.FullName);
            m_files.Add(name, file.FullName);
            return;
        }

        using var data = new MemoryStream(bytes);
        var metadata = new DriveFile { Name = name, Parents = new[] { "appDataFolder" } };
        var request = m_drive.Files.Create(metadata, data, "application/octet-stream");
        request.Fields = "id";
        var result = request.Upload();
        if (result.Status != UploadStatus.Completed)
            throw result.Exception ?? new IOException("Session upload failed.");
        m_files.Add(name, request.ResponseBody.Id);
    }

    private void Delete(string name)
    {
        if (!m_files.Remove(name, out var id))
            return;
        if (m_drive == null)
            File.Delete(id);
        else
            m_drive.Files.Delete(id).Execute();
    }
}
