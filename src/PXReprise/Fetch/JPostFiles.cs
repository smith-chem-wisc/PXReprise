using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MzLibUtil;
using PXReprise.Census;
using UsefulProteomicsDatabases;

namespace PXReprise.Fetch;

/// <summary>
/// jPOST's files and records (decision 0159), in the types the MassIVE source reads, so a deposit jPOST hosts takes that path.
/// Measured on JPST003472 on 2026-12-26:
/// <list type="bullet">
/// <item>The record is ProteomeXchange's own XML. jPOST has no public record service.</item>
/// <item>The listing is one FTP LIST, which gives exact sizes (737 files in 2 s). jPOST's HTTPS index rounds them ("2G"), and
/// asking for each file's size took a minute.</item>
/// <item>The files come over HTTPS (<c>storage.jpostdb.org</c>), which has ranges and an ETag, so mzLib's downloader resumes a
/// broken transfer. jPOST gives no checksum: a file is checked by its size.</item>
/// </list>
/// </summary>
public sealed partial class JPostFiles : IMassiveFiles
{
    public const string FtpRoot = "ftp://ftp.jpostdb.org";
    public const string HttpsRoot = "https://storage.jpostdb.org";

    /// <summary>The PSI-MS term of a jPOST dataset identifier (JPST...).</summary>
    private const string JPostIdentifier = "MS:1002632";
    private const int MaxDepth = 32;

    /// <summary>ProteomeXchange's XML for an accession, or null when it has none; tests replace it.</summary>
    internal Func<string, CancellationToken, Task<string?>> Xml { get; init; } = async (accession, ct) =>
    {
        using var client = new PrideArchiveClient();
        return await new PrideProjectSearch(client).TryGetProteomeXchangeXmlAsync(accession, ct).ConfigureAwait(false);
    };

    /// <summary>One folder's FTP LIST; tests replace it.</summary>
    internal Func<Uri, CancellationToken, Task<string>> List { get; init; } = (folder, ct) => ListFolderAsync(folder, TimeSpan.FromMinutes(2), ct);

    /// <summary>The downloader, one per file; tests give it an offline handler.</summary>
    internal Func<PrideArchiveClient> Downloader { get; init; } = () => new PrideArchiveClient();

    public async Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct) =>
        await Xml(accession, ct).ConfigureAwait(false) is { } xml ? Record(xml) : null;

    public async Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct)
    {
        string jpst = JPostAccession().IsMatch(accession) ? accession.ToUpperInvariant()
            : (await TryGetDatasetAsync(accession, ct).ConfigureAwait(false))?.MassiveAccession
              ?? throw new MzLibException($"ProteomeXchange has no record of {accession}, so its jPOST accession is not known.");
        var files = new List<MassiveFile>();
        await CollectAsync(jpst, "", 0, files, ct).ConfigureAwait(false);
        return files.Count > 0 ? files : throw new MzLibException($"jPOST's listing of {jpst} names no file.");
    }

    public async Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct)
    {
        string target = Path.GetDirectoryName(MassiveFetch.StagedPath(file, dir))!;
        string url = HttpsRoot + file.DatasetRoot + "/" + Escaped(file.Path);
        var source = new PrideArchiveFile { FileName = file.FileName, PublicFileLocations = [new CvParam("", "", "HTTPS", url)] };
        using var client = Downloader();
        // The size only: jPOST gives no MD5, and with verifyMd5 false the row's empty one is never read.
        return await client.DownloadFileAsync(source, target, new PrideFileChecksum(file.FileName, "", file.SizeBytes!.Value),
            overwrite: false, verifyMd5: false, ct).ConfigureAwait(false);
    }

    private async Task CollectAsync(string jpst, string below, int depth, List<MassiveFile> files, CancellationToken ct)
    {
        if (depth > MaxDepth) throw new MzLibException($"jPOST's folders of {jpst} go deeper than {MaxDepth}: {below}");
        string text = await List(new Uri($"{FtpRoot}/{jpst}/{Escaped(below)}"), ct).ConfigureAwait(false);
        foreach (var (name, kind, size) in Entries(text, jpst))
        {
            if (kind == 'd') await CollectAsync(jpst, below + name + "/", depth + 1, files, ct).ConfigureAwait(false);
            else files.Add(new MassiveFile(jpst, "/" + jpst, below + name, size, isLink: kind == 'l'));
        }
    }

    /// <summary>A Unix-style FTP listing's entries. A line that cannot be read breaks the contract: skipping it would drop a file unseen.</summary>
    internal static IEnumerable<(string Name, char Kind, long Size)> Entries(string listing, string jpst)
    {
        foreach (string line in listing.Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0 && !l.StartsWith("total ", StringComparison.Ordinal)))
        {
            var m = ListLine().Match(line);
            if (!m.Success) throw new MzLibException($"jPOST's listing of {jpst} has a line that cannot be read: {line}");
            string name = m.Groups["name"].Value;
            char kind = m.Groups["kind"].Value[0];
            if (kind == 'l') name = name.Split(" -> ")[0];
            if (name is "." or "..") continue;
            yield return (name, kind, long.Parse(m.Groups["size"].Value, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>ProteomeXchange's XML as a dataset record, or null when it names no jPOST dataset.</summary>
    internal static MassiveDataset? Record(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (System.Xml.XmlException e) { throw new MzLibException("ProteomeXchange's dataset XML does not parse.", e); }
        IEnumerable<XElement> Named(string name) => doc.Descendants().Where(e => e.Name.LocalName == name);
        static List<CvParam> Terms(XElement e) => e.Descendants().Where(c => c.Name.LocalName == "cvParam")
            .Select(c => new CvParam((string?)c.Attribute("cvRef") ?? "", (string?)c.Attribute("accession") ?? "", (string?)c.Attribute("name") ?? "", (string?)c.Attribute("value") ?? "")).ToList();

        var identifiers = Named("DatasetIdentifier").SelectMany(Terms).ToList();
        if (identifiers.FirstOrDefault(t => t.Accession == JPostIdentifier)?.Value is not { Length: > 0 } jpst) return null;
        if (!JPostAccession().IsMatch(jpst)) throw new MzLibException($"ProteomeXchange gives '{jpst}' as a jPOST accession.");
        return new MassiveDataset
        {
            MassiveAccession = jpst,
            PxdAccession = identifiers.FirstOrDefault(t => t.Accession == "MS:1001919")?.Value,
            Title = (string?)Named("DatasetSummary").FirstOrDefault()?.Attribute("title"),
            Summary = Named("Description").FirstOrDefault()?.Value,
            Keywords = Named("KeywordList").SelectMany(Terms).Select(t => t.Value).Where(v => v.Length > 0).ToList(),
            Species = Named("Species").Select(Terms).Select(t => new MassiveSpecies(
                t.FirstOrDefault(x => x.Accession == "MS:1001467")?.Value, t.FirstOrDefault(x => x.Accession == "MS:1001469")?.Value, null)).ToList(),
            Instruments = Named("Instrument").SelectMany(Terms).ToList(),
            Modifications = Named("ModificationList").SelectMany(Terms).ToList(),
        };
    }

    /// <summary>
    /// One folder's LIST. .NET's FTP client is marked obsolete in favour of HttpClient, which has no FTP; it is used for this one
    /// request, since no HTTPS answer of jPOST's gives exact sizes in one. Its close reads the server's last reply, so a listing
    /// cut short throws and is never taken for a whole one. Every failure but a refusal (5xx) is unavailability.
    /// </summary>
    internal static async Task<string> ListFolderAsync(Uri folder, TimeSpan timeout, CancellationToken ct)
    {
#pragma warning disable SYSLIB0014
        var request = (FtpWebRequest)WebRequest.Create(folder);
#pragma warning restore SYSLIB0014
        request.Method = WebRequestMethods.Ftp.ListDirectoryDetails;
        request.KeepAlive = false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var abort = limit.Token.Register(request.Abort);
        try
        {
            using var response = (FtpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
            string text;
            using (var reader = new StreamReader(response.GetResponseStream()))
                text = await reader.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            return response.StatusCode == FtpStatusCode.ClosingData ? text
                : throw new HttpRequestException($"jPOST's FTP listing of {folder.AbsolutePath} ended with {(int)response.StatusCode}, not 226");
        }
        catch (Exception e) when (e is WebException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            ct.ThrowIfCancellationRequested();
            if (e is WebException { Response: FtpWebResponse { StatusCode: >= (FtpStatusCode)500 } refused })
                throw new MzLibException($"jPOST refused the FTP listing of {folder.AbsolutePath}: {refused.StatusDescription?.Trim()}", e);
            throw new HttpRequestException($"jPOST's FTP listing of {folder.AbsolutePath} failed: {e.Message}", e);
        }
    }

    private static string Escaped(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    [GeneratedRegex(@"^JPST\d{6,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JPostAccession();

    // -rw-r--r--    1 0        0        2235800328 Jun 17  2025 May242021_Testis_9_8M.raw
    [GeneratedRegex(@"^(?<kind>[-dl])\S{9,}\s+\d+\s+\S+\s+\S+\s+(?<size>\d+)\s+[A-Za-z]{3}\s+\d{1,2}\s+(?:\d{4}|\d{1,2}:\d{2})\s(?<name>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ListLine();
}
