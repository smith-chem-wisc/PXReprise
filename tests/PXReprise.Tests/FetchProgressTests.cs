using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NUnit.Framework;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// The fetch gives up on a file only when its bytes stop moving, downloaded or read. On 2026-12-31 the check of PXD059303's
/// files, all on disk already, was cut off again and again: only a download's <c>.partial</c> counted as progress.
/// </summary>
[TestFixture]
public class FetchProgressTests
{
    private static readonly TimeSpan Stall = TimeSpan.FromMilliseconds(600), Poll = TimeSpan.FromMilliseconds(40), Grace = TimeSpan.FromMilliseconds(100);

    private static PrideArchiveFile F(string name, long size) => new() { FileName = name, FileSizeBytes = size };

    private static string Md5(byte[] b) => Convert.ToHexStringLower(MD5.HashData(b));

    private static byte[] OnDisk(string dir, string name, int size = 1000)
    {
        Directory.CreateDirectory(dir);
        var bytes = RandomNumberGenerator.GetBytes(size);
        File.WriteAllBytes(Path.Combine(dir, name), bytes);
        return bytes;
    }

    /// <summary>PRIDE, counting what it is asked for. A file on disk takes it <see cref="CheckTakes"/> to check, in silence, as mzLib's check does.</summary>
    private sealed class Pride(byte[] served) : IPrideFiles
    {
        public int Asked;
        public TimeSpan CheckTakes;
        public List<PrideArchiveFile> Files { get; } = new();

        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => Task.FromResult(Files);
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => Task.FromResult(Files.Select(f => f.FileName).ToList());

        public async Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            string p = Path.Combine(dir, f.FileName);
            if (File.Exists(p)) await Task.Delay(CheckTakes, ct);
            else await File.WriteAllBytesAsync(p, served, ct);
            return p;
        }
    }

    private static Task<(string Path, double Seconds, int Attempts)> Get(IPrideFiles pride, string dir, string md5, List<string> log,
        Func<string, Action<long>, CancellationToken, FileRead>? read = null, int attempts = 2, Action<string, FileRead>? onRead = null) =>
        FetchStage.DownloadWithRetry(pride, F("a.raw", 1000), dir, attempts, TimeSpan.Zero, CancellationToken.None, Stall, log.Add, Poll, Grace, md5,
            verify: true, aspera: null, PrideHttps.Ftp, asperaDownload: null, onRead, read);

    [Test]
    public async Task AFileOnDiskIsNotMistakenForAStalledDownloadWhileItIsChecked()
    {
        string dir = TestSupport.TempDir();
        var bytes = OnDisk(dir, "a.raw");
        var pride = new Pride(bytes) { CheckTakes = Stall * 3 };
        var log = new List<string>();
        var (_, _, attempts) = await FetchStage.DownloadWithRetry(pride, F("a.raw", 1000), dir, 2, TimeSpan.Zero, CancellationToken.None,
            stallAfter: Stall, log: log.Add, poll: Poll, abandonGrace: Grace, expectedChecksum: Md5(bytes), verify: true);
        Assert.That(attempts, Is.EqualTo(1));
        Assert.That(log, Is.Empty, "no retry");
    }

    [Test]
    public async Task ACheckThatTakesFarLongerThanTheLimitIsLeftAloneWhileItsBytesMove()
    {
        string dir = TestSupport.TempDir();
        var bytes = OnDisk(dir, "a.raw");
        var pride = new Pride(bytes);
        var log = new List<string>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (_, _, attempts) = await Get(pride, dir, Md5(bytes), log, (path, progress, ct) =>
        {
            for (int i = 1; i <= 30; i++) { Thread.Sleep(50); ct.ThrowIfCancellationRequested(); progress(i); }
            return Integrity.Read(path);
        });
        Assert.That(sw.Elapsed, Is.GreaterThan(Stall * 2), "the check outlasted the limit");
        Assert.That((attempts, pride.Asked), Is.EqualTo((1, 0)), "one attempt, and nothing downloaded");
        Assert.That(log, Is.Empty);
    }

    [Test]
    public async Task ACheckThatReadsNothingIsGivenUpAtTheLimitAndTheFileIsKept()
    {
        string dir = TestSupport.TempDir();
        var bytes = OnDisk(dir, "a.raw");
        var pride = new Pride(bytes);
        var log = new List<string>();
        int reads = 0;
        var (path, _, attempts) = await Get(pride, dir, Md5(bytes), log, (p, progress, ct) =>
        {
            if (Interlocked.Increment(ref reads) > 1) return Integrity.Read(p, progress, ct);
            progress(7);
            ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20));   // a tiny file, and a disk that never answers
            throw new OperationCanceledException(ct);
        });
        Assert.That((attempts, pride.Asked), Is.EqualTo((2, 0)), "read again, never downloaded again");
        Assert.That(log.Single(), Does.Contain("TimeoutException: a.raw: the check of the file on disk read nothing for").And.Contain("(7 bytes read)"));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes), "a stuck read says nothing against the file");
    }

    [Test]
    public async Task ADamagedFileOnDiskIsReplacedByPridesInTheSameAttempt()
    {
        string dir = TestSupport.TempDir();
        OnDisk(dir, "a.raw");
        var good = RandomNumberGenerator.GetBytes(1000);
        var pride = new Pride(good);
        var log = new List<string>();
        var (path, _, attempts) = await Get(pride, dir, Md5(good), log);
        Assert.That((attempts, pride.Asked), Is.EqualTo((1, 1)));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(good));
        Assert.That(log[0], Does.StartWith("a.raw on disk is not PRIDE's file (md5 ").And.EndWith("deleted, downloading again"));
        Assert.That(log[1], Does.Contain("arrived over ftp.pride HTTPS (attempt 1)"));
    }

    [Test]
    public async Task TheCheckOfAFileOnDiskSuppliesTheSha256TheRecordsCarry()
    {
        string dir = TestSupport.TempDir(), spectra = Path.Combine(dir, "02_fetch", "spectra");
        var bytes = OnDisk(spectra, "a.raw");
        var pride = new Pride(bytes) { Files = { F("a.raw", 1000) } };
        var progress = new List<(int, int)>();
        var r = new FetchRequest("PXD000001", Path.Combine(dir, "02_fetch"), Pick.All, 60, 5000, ".raw", 1, 2, TimeSpan.Zero, TimeSpan.Zero, dir,
            Sha1Source: (a, ct) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["a.raw"] = Md5(bytes) }),
            OnProgress: (n, of) => progress.Add((n, of)));
        var manifest = await FetchStage.RunAsync(r, pride, CancellationToken.None);
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var outputs = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "02_fetch", "provenance.json")))!["outputs"]!.AsArray();
        Assert.That(manifest["files"]![0]!["sha256"]!.GetValue<string>(), Is.EqualTo(sha));
        Assert.That(outputs.Single(o => o!["path"]!.GetValue<string>().EndsWith("a.raw", StringComparison.Ordinal))!["sha256"]!.GetValue<string>(), Is.EqualTo(sha));
        Assert.That(progress, Is.EqualTo(new[] { (1, 1) }));
    }

    [Test]
    public void ASha256IsReusedOnlyWhileTheFileIsAsItWasRead()
    {
        string dir = TestSupport.TempDir(), path = Path.Combine(dir, "a.raw");
        OnDisk(dir, "a.raw");
        var reads = new Dictionary<string, FileRead> { [path] = Integrity.Read(path) with { Sha256 = "taken by the check" } };
        Assert.That(FetchStage.Sha256Of(path, reads), Is.EqualTo("taken by the check"), "not read again");
        var now = OnDisk(dir, "a.raw", 1001);
        Assert.That(FetchStage.Sha256Of(path, reads), Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(now))), "changed since, so read again");
    }
}
