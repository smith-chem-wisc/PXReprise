using PXReprise.Bundle;

namespace PXReprise.Ingest.Sources;

/// <summary>
/// <c>AllDiaCoElutingModifiedForms.tsv</c>: the precursors of a DIA library search that are modified forms and probably their
/// unmodified form's signal, one row per precursor and run (MetaMorpheus #3017, from 1.1.17; PXR-R101).
/// </summary>
/// <remarks>A flag, by the user's ruling (PXReprise D144): no row, score or count changes because of it. The bundle keeps the file whole,
/// as a source, and the catalog serves it (<c>dia_co_eluting_forms</c>). A search that flagged nothing writes the header alone, which is
/// kept too; one by 1.1.16 writes no file, gives the bundle it always did, and was not assessed.</remarks>
public static class CoElutingForms
{
    /// <summary>The file's name, as MetaMorpheus writes it beside <c>AllDiaPrecursors.tsv</c>.</summary>
    public const string FileName = "AllDiaCoElutingModifiedForms.tsv";

    /// <summary>Its role among the bundle's sources.</summary>
    public const string Role = "dia_co_eluting_forms";

    /// <summary>The columns the catalog reads.</summary>
    public static readonly IReadOnlyList<string> Columns =
    [
        "File Name", "Full Sequence", "Precursor Charge", "Unmodified Full Sequence", "Unmodified Precursor Charge", "Apex Gap (min)",
        "Ms1 Correlation", "Unmodified Ms1 Correlation", "Ms1 Mass Error (ppm)", "Ms1 Mass Error Limit (ppm)",
    ];

    /// <summary>Copies the file into the bundle when the search wrote one.</summary>
    /// <returns>Whether there was one to copy.</returns>
    /// <exception cref="IngestException">It lacks a column, or names a run the dataset does not have.</exception>
    public static bool Keep(BundleWriter writer, string resultsDir, string datasetId, RunNameMap runNames)
    {
        var path = Path.Combine(resultsDir, FileName);
        if (!File.Exists(path)) return false;
        var (_, header, rows) = Dia.Open(path);
        if (Columns.Where(c => !header.Contains(c)).ToList() is { Count: > 0 } lacking)
            throw new IngestException($"{path} lacks {string.Join(", ", lacking.Select(c => $"`{c}`"))}, so its flags cannot be read.");
        var file = header.IndexOf(Columns[0]);
        if (rows.Select(r => r[file]).Distinct(StringComparer.Ordinal).FirstOrDefault(name => Dia.RunStem(runNames, name) is null) is { } unknown)
            throw new IngestException($"{path}: `File Name` '{unknown}' is not one of {datasetId}'s runs.");
        writer.AddSource(BundleWriter.PathText(path), Role, FileName);
        return true;
    }
}
