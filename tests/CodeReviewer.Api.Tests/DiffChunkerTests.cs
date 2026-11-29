using CodeReviewer.Api.Models;
using CodeReviewer.Api.Services;
using Microsoft.Extensions.Options;

namespace CodeReviewer.Api.Tests;

public sealed class DiffChunkerTests
{
    private static DiffChunker CreateChunker(int maxCharacters = 400)
        => new(Options.Create(new ReviewOptions { MaxDiffCharacters = maxCharacters }));

    private const string TwoFileDiff = """
        diff --git a/src/A.cs b/src/A.cs
        index 1111111..2222222 100644
        --- a/src/A.cs
        +++ b/src/A.cs
        @@ -1,3 +1,3 @@
         public class A
         {
        -    public int Value => 1;
        +    public int Value => 2;
        diff --git a/src/B.cs b/src/B.cs
        index 3333333..4444444 100644
        --- a/src/B.cs
        +++ b/src/B.cs
        @@ -1,3 +1,4 @@
         public class B
         {
        +    public int Value => 3;
        }
        """;

    [Fact]
    public void Chunk_EmptyDiff_ReturnsNoChunks()
    {
        var chunks = CreateChunker().Chunk("   \n\t\n ");

        Assert.Empty(chunks);
    }

    [Fact]
    public void Chunk_TwoFiles_ProducesChunkPerFileWithPaths()
    {
        var chunks = CreateChunker().Chunk(TwoFileDiff);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("src/A.cs", chunks[0].Path);
        Assert.Equal("src/B.cs", chunks[1].Path);
        Assert.All(chunks, chunk => Assert.False(chunk.Truncated));
        Assert.Contains("+    public int Value => 2;", chunks[0].Text, StringComparison.Ordinal);
        Assert.Contains("+++ b/src/B.cs", chunks[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_OversizedHunk_TruncatesAndFlags()
    {
        var body = string.Join('\n', Enumerable.Range(0, 500).Select(index => $"+line {index} padding padding"));
        var diff = $"""
            diff --git a/big.txt b/big.txt
            --- a/big.txt
            +++ b/big.txt
            @@ -1,1 +1,500 @@
            {body}
            """;

        var chunk = Assert.Single(CreateChunker(400).Chunk(diff));

        Assert.True(chunk.Truncated);
        Assert.Contains(DiffChunker.TruncationMarker, chunk.Text, StringComparison.Ordinal);
        Assert.True(chunk.Text.Length <= 400, $"Chunk was {chunk.Text.Length} characters.");
    }

    [Fact]
    public void Chunk_TextWithoutGitHeaders_ReturnsSingleUnknownChunk()
    {
        var chunk = Assert.Single(CreateChunker().Chunk("var x = 1;\nvar y = 2;"));

        Assert.Equal("unknown", chunk.Path);
        Assert.Contains("var y = 2;", chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_CrLfDiff_NormalizesLineEndings()
    {
        var diff = TwoFileDiff.Replace("\n", "\r\n", StringComparison.Ordinal);

        var chunks = CreateChunker().Chunk(diff);

        Assert.All(chunks, chunk => Assert.DoesNotContain('\r', chunk.Text));
    }

    [Fact]
    public void FormatFiles_RendersAddedFileDiffThatChunksCleanly()
    {
        var diff = DiffChunker.FormatFiles([new SourceFile("src/New.cs", "var x = 1;\r\nvar y = 2;")]);

        Assert.Contains("diff --git a/src/New.cs b/src/New.cs", diff, StringComparison.Ordinal);
        Assert.Contains("+++ b/src/New.cs", diff, StringComparison.Ordinal);
        Assert.Contains("+var y = 2;", diff, StringComparison.Ordinal);

        var chunk = Assert.Single(CreateChunker().Chunk(diff));
        Assert.Equal("src/New.cs", chunk.Path);
        Assert.Contains("+var x = 1;", chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_ManyHunksInOneFile_SplitsWhenBudgetExceeded()
    {
        var hunk = string.Join('\n', Enumerable.Repeat("+short line", 20));
        var diff = $"""
            diff --git a/src/C.cs b/src/C.cs
            --- a/src/C.cs
            +++ b/src/C.cs
            @@ -1,1 +1,20 @@
            {hunk}
            @@ -100,1 +100,20 @@
            {hunk}
            """;

        var chunks = CreateChunker(400).Chunk(diff);

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.Equal("src/C.cs", chunk.Path));
        Assert.Contains("@@ -1,1 +1,20 @@", chunks[0].Text, StringComparison.Ordinal);
        Assert.Contains("@@ -100,1 +100,20 @@", chunks[1].Text, StringComparison.Ordinal);
    }
}
