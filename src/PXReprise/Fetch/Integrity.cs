using System.Security.Cryptography;
using System.Text.Json;

namespace PXReprise.Fetch;

/// <summary>What one whole read of a file found (<see cref="Integrity.Read"/>), with the size and write time it had then.</summary>
internal sealed record FileRead(string Sha1, string Md5, string Sha256, long? ErrorAt, long Bytes, DateTime WrittenUtc)
{
    /// <summary>True while the file at <paramref name="path"/> still has the size and write time it was read with.</summary>
    internal bool StillDescribes(string path) =>
        new FileInfo(path) is { Exists: true } now && now.Length == Bytes && now.LastWriteTimeUtc == WrittenUtc;
}

/// <summary>
/// Whether a downloaded raw file is the file PRIDE holds (2026-10-08). EBI's storage layer can write its own error
/// response INTO a file it is serving, over HTTPS and Aspera alike: about 200 bytes reading
/// <c>&lt;Error&gt;&lt;Code&gt;ConnectionClosedException...</c> in place of data, the file keeping exactly PRIDE's size.
/// In one night 13 of about 40 PXD012307 transfers carried it, two of them files the batch had fetched over HTTPS and
/// was about to search. A size check cannot see it; PRIDE's checksum can, and so can the error text itself.
/// </summary>
public static class Integrity
{
    /// <summary>The start of EBI's storage error response. A Thermo .raw file has no reason to hold it.</summary>
    public static readonly byte[] EbiErrorMarker = "<Error><Code>"u8.ToArray();

    /// <summary>The file's SHA-1 and MD5 (lower-case hex) and the offset of the first EBI error marker, or null. One pass.</summary>
    public static (string Sha1, string Md5, long? ErrorAt) Check(string path)
    {
        var h = Read(path);
        return (h.Sha1, h.Md5, h.ErrorAt);
    }

    /// <summary>
    /// Everything the fetch needs from a file's bytes, in one pass: the checksums PRIDE may list, the SHA-256 the manifest
    /// and the provenance record, and the offset of the first EBI error marker. <paramref name="progress"/> is given the
    /// bytes read so far, so a long read can be told from a stuck one.
    /// </summary>
    internal static FileRead Read(string path, Action<long>? progress = null, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        var (bytes, written) = (info.Length, info.LastWriteTimeUtc);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        var buf = new byte[1 << 22];
        int keep = EbiErrorMarker.Length - 1, carried = 0;
        long consumed = 0;   // bytes of the file before buf[0]
        long? errorAt = null;
        int n;
        long read = 0;
        while ((n = s.Read(buf, carried, buf.Length - carried)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(read += n);
            sha1.AppendData(buf, carried, n);
            md5.AppendData(buf, carried, n);
            sha256.AppendData(buf, carried, n);
            int len = carried + n;
            if (errorAt is null)
            {
                int i = buf.AsSpan(0, len).IndexOf(EbiErrorMarker);
                if (i >= 0) errorAt = consumed + i;
            }
            // Keep the tail so a marker split across two reads is still found.
            int tail = Math.Min(keep, len);
            Array.Copy(buf, len - tail, buf, 0, tail);
            consumed += len - tail;
            carried = tail;
        }
        return new FileRead(Convert.ToHexStringLower(sha1.GetHashAndReset()), Convert.ToHexStringLower(md5.GetHashAndReset()),
            Convert.ToHexStringLower(sha256.GetHashAndReset()), errorAt, bytes, written);
    }

    /// <summary>
    /// Why the file is not PRIDE's, or null when it is. <paramref name="expected"/> is PRIDE's SHA-1 (40 hex) or MD5 (32
    /// hex), or null when PRIDE gave neither; the error-marker scan runs either way.
    /// </summary>
    public static string? Problem(string path, string? expected) => Problem(Read(path), expected);

    /// <summary><see cref="Problem(string, string?)"/> for a file already read.</summary>
    internal static string? Problem(FileRead file, string? expected)
    {
        if (file.ErrorAt is long at) return $"EBI error response inside the file at byte {at:N0} (sha1 {file.Sha1})";
        if (string.IsNullOrEmpty(expected)) return null;
        string got = expected.Length == 32 ? file.Md5 : file.Sha1, kind = expected.Length == 32 ? "md5" : "sha1";
        return got.Equals(expected, StringComparison.OrdinalIgnoreCase) ? null : $"{kind} {got}, PRIDE lists {expected.ToLowerInvariant()}";
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>
    /// PRIDE's checksum for each file of a project: the MD5 from <c>files/checksum/{accession}</c>, read through mzLib
    /// (#1427), so the download can be checked by mzLib's checksum overload (v0.4.34, pride PXR-W6; pride measured an MD5
    /// for 2,707 of 2,707 files); else the SHA-1 in the v3 <c>files/all</c> list (the list mzLib reads leaves it empty,
    /// pride 007), which this engine checks itself. Empty when PRIDE cannot be reached or gives neither: the error-marker
    /// scan still runs.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> PrideChecksumsAsync(string accession, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var client = new UsefulProteomicsDatabases.PrideArchiveClient();
            foreach (var (name, row) in await client.GetFileChecksumsAsync(accession, ct).ConfigureAwait(false))
                if (row.Md5 is { Length: 32 } m5) map[name] = m5.ToLowerInvariant();
        }
        catch (Exception e) when (e is HttpRequestException or MzLibUtil.MzLibException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { }
        try
        {
            foreach (var (name, sha) in await PrideSha1sAsync(accession, ct).ConfigureAwait(false))
                map.TryAdd(name, sha);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { }
        return map;
    }

    /// <summary>
    /// The SHA-1 PRIDE's v3 <c>files/all</c> list gives each file (40 hex digits, lower case; a file it gives none for is
    /// absent). Throws <see cref="HttpRequestException"/> when PRIDE does not answer with the list, so a caller that needs
    /// the SHA-1 (a question's file replacement, v0.4.39) can tell an outage from a missing checksum.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> PrideSha1sAsync(string accession, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string acc = Uri.EscapeDataString(accession);
        using var r = await Http.GetAsync($"https://www.ebi.ac.uk/pride/ws/archive/v3/projects/{acc}/files/all", ct).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        foreach (var f in doc.RootElement.EnumerateArray())
            if (f.TryGetProperty("fileName", out var name) && f.TryGetProperty("checksum", out var c)
                && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: 40 } sha)
                map.TryAdd(name.GetString()!, sha.ToLowerInvariant());
        return map;
    }
}
