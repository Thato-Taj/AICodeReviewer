using System.Text;
using CodeReviewer.Api.Models;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Services;

/// <summary>A slice of a diff that fits inside one model call.</summary>
/// <param name="Path">File the slice belongs to.</param>
/// <param name="Text">Diff text, including the file header and hunk headers.</param>
/// <param name="Truncated">True when the slice had to be cut to fit the character budget.</param>
public sealed record DiffChunk(string Path, string Text, bool Truncated);

/// <summary>
/// Splits large unified diffs into model-sized chunks without breaking hunks apart.
/// </summary>
public sealed class DiffChunker
{
    /// <summary>Marker appended when a hunk had to be cut to fit the character budget.</summary>
    public const string TruncationMarker = "[diff truncated by reviewer]";
    private const int MinimumBudget = 200;
    private const string UnknownPath = "unknown";

    private readonly int _maxCharacters;

    public DiffChunker(IOptions<ReviewOptions> options)
        => _maxCharacters = Math.Max(options.Value.MaxDiffCharacters, MinimumBudget);

    /// <summary>Character budget applied to a single chunk.</summary>
    public int MaxCharacters => _maxCharacters;

    public IReadOnlyList<DiffChunk> Chunk(string unifiedDiff)
    {
        if (string.IsNullOrWhiteSpace(unifiedDiff))
        {
            return [];
        }

        var normalized = Normalize(unifiedDiff);
        var chunks = new List<DiffChunk>();

        foreach (var block in SplitFileBlocks(normalized))
        {
            AddBlockChunks(block, chunks);
        }

        return chunks;
    }

    /// <summary>
    /// Renders whole files as an "added file" unified diff so both input styles flow
    /// through the same chunking and line-number logic.
    /// </summary>
    public static string FormatFiles(IReadOnlyList<SourceFile> files)
    {
        var builder = new StringBuilder();

        foreach (var file in files)
        {
            var path = file.Path.TrimStart('/');
            var lines = Normalize(file.Content ?? string.Empty).Split('\n');

            if (lines.Length > 0 && lines[^1].Length == 0)
            {
                lines = lines[..^1];
            }

            builder.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append('\n');
            builder.Append("--- /dev/null\n");
            builder.Append("+++ b/").Append(path).Append('\n');
            builder.Append("@@ -0,0 +1,").Append(lines.Length).Append(" @@\n");

            foreach (var line in lines)
            {
                builder.Append('+').Append(line).Append('\n');
            }
        }

        return builder.ToString();
    }

    private void AddBlockChunks(FileBlock block, List<DiffChunk> chunks)
    {
        var header = block.HeaderText;

        if (block.Hunks.Count == 0)
        {
            // Text without hunk markers (or a binary/mode-only change): keep it as one chunk.
            var text = header.TrimEnd('\n');

            if (text.Length == 0)
            {
                return;
            }

            var oversized = text.Length > _maxCharacters;
            chunks.Add(new DiffChunk(
                block.Path,
                oversized ? Truncate(text, _maxCharacters) : text,
                oversized));
            return;
        }

        var current = new StringBuilder(header);

        void Flush()
        {
            if (current.Length <= header.Length)
            {
                return;
            }

            chunks.Add(new DiffChunk(block.Path, current.ToString().TrimEnd('\n'), false));
            current.Clear();
            current.Append(header);
        }

        foreach (var hunk in block.Hunks)
        {
            if (header.Length + hunk.Length > _maxCharacters)
            {
                Flush();
                var budget = Math.Max(_maxCharacters - header.Length - TruncationMarker.Length - 2, 1);
                var text = string.Concat(header, Truncate(hunk, budget));
                chunks.Add(new DiffChunk(block.Path, text.TrimEnd('\n'), true));
                continue;
            }

            if (current.Length + hunk.Length > _maxCharacters)
            {
                Flush();
            }

            current.Append(hunk);
        }

        Flush();
    }

    private static string Truncate(string hunk, int budget)
    {
        var length = Math.Min(budget, hunk.Length);
        return string.Concat(hunk.AsSpan(0, length), "\n", TruncationMarker);
    }

    private static List<FileBlock> SplitFileBlocks(string diff)
    {
        var blocks = new List<FileBlock>();
        FileBlock? current = null;

        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                current?.CloseHunk();
                if (current is not null)
                {
                    blocks.Add(current);
                }

                current = new FileBlock(ExtractPath(line));
                current.AddHeaderLine(line);
                continue;
            }

            current ??= new FileBlock(UnknownPath);

            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                current.StartHunk(line);
            }
            else if (current.InHunk)
            {
                current.AppendHunkLine(line);
            }
            else
            {
                current.AddHeaderLine(line);
            }
        }

        if (current is not null)
        {
            current.CloseHunk();
            blocks.Add(current);
        }

        return blocks;
    }

    private static string ExtractPath(string headerLine)
    {
        var index = headerLine.LastIndexOf(" b/", StringComparison.Ordinal);
        if (index >= 0)
        {
            return headerLine[(index + 3)..].Trim();
        }

        var parts = headerLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 ? parts[3].TrimStart('b', '/') : UnknownPath;
    }

    private static string Normalize(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private sealed class FileBlock(string path)
    {
        private readonly StringBuilder _header = new();

        public string Path { get; } = path;

        public List<string> Hunks { get; } = [];

        public StringBuilder? ActiveHunk { get; private set; }

        public bool InHunk => ActiveHunk is not null;

        public string HeaderText => _header.ToString();

        public void AddHeaderLine(string line) => _header.Append(line).Append('\n');

        public void StartHunk(string line)
        {
            CloseHunk();
            ActiveHunk = new StringBuilder();
            ActiveHunk.Append(line).Append('\n');
        }

        public void AppendHunkLine(string line) => ActiveHunk!.Append(line).Append('\n');

        public void CloseHunk()
        {
            if (ActiveHunk is null)
            {
                return;
            }

            Hunks.Add(ActiveHunk.ToString());
            ActiveHunk = null;
        }
    }
}
