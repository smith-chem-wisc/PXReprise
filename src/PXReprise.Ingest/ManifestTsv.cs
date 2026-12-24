using System.Security.Cryptography;
using System.Text;
using PXReprise.Bundle;

namespace PXReprise.Ingest;

/// <summary>A tab-separated file the manifest names, read for a build: a header row, then rows whose cells are taken verbatim.</summary>
/// <remarks>No quoting and no trimming, so a sentence reaches the catalog exactly as written. A UTF-8 byte-order mark is ignored and CRLF
/// reads as LF; the sha256 is of the bytes as stored.</remarks>
internal static class ManifestTsv
{
    /// <summary>One data row: where it is, for a message, and its cells by column (null when empty or left out of the header).</summary>
    internal sealed record Row(string Where, int Line, Func<string, string?> Cell);

    /// <param name="what">What the file is, with its article ("a census").</param>
    /// <param name="table">The catalog table its columns belong to.</param>
    /// <exception cref="ManifestException">The file is not UTF-8, has no header, names an unknown column or one twice, lacks a required
    /// column, or has a row of the wrong width or with a required cell empty.</exception>
    internal static (string Sha256, List<Row> Rows) Read(string path, string what, string table, IReadOnlyList<string> columns, IReadOnlyList<string> required)
    {
        var bytes = File.ReadAllBytes(path);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new ManifestException($"{path} is not UTF-8 text");
        }
        if (text.StartsWith((char)0xFEFF)) text = text[1..];

        var lines = text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();
        var header = lines.FindIndex(l => l.Length > 0);
        if (header < 0)
            throw new ManifestException($"{path} is empty; {what} starts with a header row naming its columns: {string.Join(", ", columns)}");

        var names = lines[header].Split('\t');
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var c = 0; c < names.Length; c++)
        {
            if (!columns.Contains(names[c]))
                throw new ManifestException(
                    $"{path}:{header + 1}: column {PyFormat.Repr(names[c])} is not a {table} column. The columns are {string.Join(", ", columns)}.");
            if (!at.TryAdd(names[c], c))
                throw new ManifestException($"{path}:{header + 1}: column {PyFormat.Repr(names[c])} appears twice");
        }
        var missing = required.Where(r => !at.ContainsKey(r)).ToList();
        if (missing.Count > 0)
            throw new ManifestException($"{path}:{header + 1}: the header lacks the required column(s) {string.Join(", ", missing)}");

        var rows = new List<Row>();
        for (var i = header + 1; i < lines.Count; i++)
        {
            if (lines[i].Length == 0) continue;
            var where = $"{path}:{i + 1}";
            var cells = lines[i].Split('\t');
            if (cells.Length != names.Length)
                throw new ManifestException($"{where}: {cells.Length} cell(s) where the header names {names.Length}");
            string? Cell(string column) => at.TryGetValue(column, out var c) && cells[c].Length > 0 ? cells[c] : null;
            foreach (var r in required)
                if (Cell(r) is null)
                    throw new ManifestException($"{where}: {r} is empty, and every row must give one");
            rows.Add(new Row(where, i + 1, Cell));
        }
        return (sha, rows);
    }
}
