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
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ZstdSharp;

namespace Brain.Cli.Sessions;

/// <summary>
/// Store a stable stream of tokenised history separately from the rolling window of
/// images. Eviction never changes the hashes of older history blocks.
/// </summary>
internal sealed class SessionArchive
{
    private const int BlockSize = 4 * 1024 * 1024;
    private const string Placeholder = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private static readonly Regex Image = new(@"data:image/([a-zA-Z0-9.+-]+);base64,([A-Za-z0-9+/]+=*)");
    private static readonly Regex Reference = new(@"brain-image-v1:([a-zA-Z0-9.+-]+):([A-F0-9]{64})");
    private readonly SessionStorage m_storage;
    private readonly int m_imageLimit;

    public SessionArchive(SessionStorage storage, int imageLimit = 50_000_000)
    {
        m_storage = storage;
        m_imageLimit = imageLimit;
    }

    public Snapshot Pack(SessionInfo info, IEnumerable<string> lines)
    {
        var images = new Dictionary<string, byte[]>();
        var order = new LinkedList<string>();
        var nodes = new Dictionary<string, LinkedListNode<string>>();
        var seen = new HashSet<string>();
        var imageBytes = 0;
        var turns = 0;

        string Extract(Match match)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(match.Groups[2].Value);
            }
            catch (FormatException)
            {
                return match.Value;
            }
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            seen.Add(hash);
            if (bytes.Length > m_imageLimit)
                return $"brain-image-v1:{match.Groups[1].Value}:{hash}";
            if (nodes.Remove(hash, out var existing))
                order.Remove(existing);
            else
                imageBytes += bytes.Length;
            images[hash] = bytes;
            nodes[hash] = order.AddLast(hash);
            while (imageBytes > m_imageLimit)
            {
                var oldest = order.First.Value;
                order.RemoveFirst();
                nodes.Remove(oldest);
                imageBytes -= images[oldest].Length;
                images.Remove(oldest);
            }
            return $"brain-image-v1:{match.Groups[1].Value}:{hash}";
        }

        using var history = new BlockWriter(m_storage);
        using (var writer = new StreamWriter(history, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" })
        {
            foreach (var line in lines)
            {
                if (line.AsSpan(0, Math.Min(256, line.Length)).Contains("\"type\":\"task_complete\"", StringComparison.Ordinal))
                    turns++;
                var escaped = line.Replace("brain-image-v1:", @"brain-image-v1\u003A");
                writer.WriteLine(Image.Replace(escaped, Extract));
            }
        }
        history.Flush();
        using var media = new BlockWriter(m_storage);
        using (var writer = new BinaryWriter(media, Encoding.UTF8, true))
        {
            foreach (var key in order)
            {
                writer.Write(images[key].Length);
                writer.Write(images[key]);
            }
        }
        media.Flush();
        return new Snapshot(info with
        {
            Turns = turns, Images = images.Count, OmittedImages = seen.Count - images.Count,
            Bytes = history.StoredBytes + media.StoredBytes
        }, history.Hashes.ToArray(), media.Hashes.ToArray());
    }

    public void Unpack(Snapshot snapshot, Stream output, string stagingId, string cwd)
    {
        var images = new Dictionary<string, string>();
        using var media = new MemoryStream();
        foreach (var hash in snapshot.Media)
        {
            media.Write(Decompress(hash));
            if (media.Length > m_imageLimit + (long)snapshot.Info.Images * sizeof(int))
                throw new InvalidDataException("Unexpected session media length.");
        }
        media.Position = 0;
        using var binary = new BinaryReader(media);
        while (media.Position < media.Length)
        {
            var length = binary.ReadInt32();
            if (length < 0 || length > media.Length - media.Position)
                throw new InvalidDataException("Invalid session image.");
            var bytes = binary.ReadBytes(length);
            images.Add(Convert.ToHexString(SHA256.HashData(bytes)), Convert.ToBase64String(bytes));
        }

        using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        var first = true;
        var ordinal = 0;
        foreach (var line in ReadLines(snapshot.History))
        {
            var expanded = Reference.Replace(line, m => images.TryGetValue(m.Groups[2].Value, out var data)
                ? $"data:image/{m.Groups[1].Value};base64,{data}" : Placeholder);
            var row = JsonNode.Parse(expanded).AsObject();
            if (row.ContainsKey("ordinal"))
                row["ordinal"] = ordinal++;
            var payload = row["payload"].AsObject();
            if (first)
            {
                if ((string)row["type"] != "session_meta" || (string)payload["id"] != snapshot.Info.ThreadId)
                    throw new InvalidDataException("Invalid session header.");
                payload["id"] = stagingId;
                payload["session_id"] = stagingId;
                payload["runtime_workspace_roots"] = new JsonArray(cwd);
                first = false;
            }
            if (payload.ContainsKey("thread_id"))
                payload["thread_id"] = stagingId;
            if (payload.ContainsKey("cwd"))
                payload["cwd"] = cwd;
            writer.WriteLine(row.ToJsonString(Rollout.JsonOptions));
        }
        if (first || images.Count != snapshot.Info.Images)
            throw new InvalidDataException("Incomplete session.");
    }

    private byte[] Decompress(string hash)
    {
        using var decoder = new Decompressor();
        return decoder.Unwrap(m_storage.LoadBlock(hash), BlockSize).ToArray();
    }

    private IEnumerable<string> ReadLines(IEnumerable<string> hashes)
    {
        using var buffer = new MemoryStream();
        foreach (var hash in hashes)
        {
            var block = Decompress(hash);
            var start = 0;
            int end;
            while ((end = Array.IndexOf(block, (byte)'\n', start)) >= 0)
            {
                buffer.Write(block, start, end - start);
                yield return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                buffer.SetLength(0);
                start = end + 1;
            }
            buffer.Write(block, start, block.Length - start);
        }
        if (buffer.Length > 0)
            throw new InvalidDataException("Truncated session block.");
    }

    private sealed class BlockWriter(SessionStorage storage) : Stream
    {
        private readonly byte[] m_block = new byte[BlockSize];
        private int m_length;
        public List<string> Hashes { get; } = new();
        public long StoredBytes { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                var size = Math.Min(count, BlockSize - m_length);
                Buffer.BlockCopy(buffer, offset, m_block, m_length, size);
                m_length += size;
                count -= size;
                offset += size;
                if (m_length == BlockSize)
                    Flush();
            }
        }

        public override void Flush()
        {
            if (m_length == 0)
                return;
            using var encoder = new Compressor(3);
            var bytes = encoder.Wrap(m_block.AsSpan(0, m_length)).ToArray();
            Hashes.Add(storage.StoreBlock(bytes));
            StoredBytes += bytes.Length;
            m_length = 0;
        }

        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
