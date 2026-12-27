namespace PXReprise.Fetch;

/// <summary>
/// A repository beside PRIDE that deposits are fetched from (decisions 0150 and 0159). Each takes one path
/// (<see cref="MassiveFetch"/>, and the batch's screen); this holds what differs, so a fact read from one repository is
/// never filed under another's name.
/// </summary>
/// <param name="Name">Its name as ProteomeXchange's <c>hostingRepository</c> gives it, and in every record.</param>
/// <param name="Key">The word its statuses, record sources and manifest fields begin with, and <c>fetch --repository</c>'s value.</param>
/// <param name="Server">Where its files come from, for the log.</param>
/// <param name="SizeCheck">How a downloaded file is checked, for the provenance; none of them gives a checksum.</param>
public sealed record RepositoryHost(string Name, string Key, string Server, string SizeCheck)
{
    public static readonly RepositoryHost Massive = new("MassIVE", "massive", "MassIVE's FTP server",
        "mzLib checked each one against the size MassIVE's listing gives, the server's SIZE (and MDTM, before resuming a download) and the bytes written");

    public static readonly RepositoryHost JPost = new("jPOST", "jpost", "jPOST's HTTPS file store",
        "mzLib checked each one against the size jPOST's FTP listing gives and the length its HTTPS file store announced (and the store's ETag, before resuming a download)");

    private static readonly RepositoryHost[] All = [Massive, JPost];

    /// <summary>The repository ProteomeXchange or a state entry names, or null when the engine does not fetch from it this way.</summary>
    public static RepositoryHost? Named(string? name) => All.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The question has no design SDRF for a deposit it hosts.</summary>
    public string DesignStatus => $"waiting_{Key}_sdrf";

    /// <summary>A deposit it hosts holds no single-file <c>.raw</c> run.</summary>
    public string FormatStatus => $"waiting_{Key}_format";

    /// <summary>The word for its dataset record, which facts read from that record are filed under.</summary>
    public string RecordWord => Key + "_record";

    /// <summary>The manifest's and the provenance's field for its own accession.</summary>
    public string AccessionField => Key + "_accession";
}
