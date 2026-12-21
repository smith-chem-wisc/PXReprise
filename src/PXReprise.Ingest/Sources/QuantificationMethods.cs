using PXReprise.Bundle;

namespace PXReprise.Ingest.Sources;

/// <summary>
/// <c>QuantificationMethods.md</c>: how a search made its quantities, in MetaMorpheus's own words, written beside the
/// quantification tables from the settings the search used (MetaMorpheus #3019; QuantProject 134, DATAREPO-M1). A search
/// that was asked to quantify and could not writes it too, saying why.
/// </summary>
/// <remarks>The bundle keeps it whole, as a source, and no row is read from it: the catalog serves its text as written
/// (<c>quantification_methods</c>). A search without it gives the bundle it always did, so no stored bundle changes.
/// Only a search made by a MetaMorpheus release that carries #3019 has one; 1.1.16 does not.</remarks>
public static class QuantificationMethods
{
    /// <summary>The file's name, as MetaMorpheus writes it in the search task's folder.</summary>
    public const string FileName = "QuantificationMethods.md";

    /// <summary>Its role among the bundle's sources.</summary>
    public const string Role = "quantification_methods";

    /// <summary>Copies the file into the bundle when the search wrote one.</summary>
    /// <param name="writer">The bundle being written.</param>
    /// <param name="resultsDir">The search task's folder, where the quantification tables are.</param>
    /// <returns>Whether there was one to copy.</returns>
    public static bool Keep(BundleWriter writer, string resultsDir)
    {
        var path = Path.Combine(resultsDir, FileName);
        if (!File.Exists(path)) return false;
        writer.AddSource(BundleWriter.PathText(path), Role, FileName);
        return true;
    }
}
