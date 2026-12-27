using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using MzLibUtil;
using PXReprise.Batch;
using PXReprise.Config;
using PXReprise.Discovery;
using PXReprise.Fetch;
using UsefulProteomicsDatabases;

namespace PXReprise.Tests;

/// <summary>
/// jPOST as a source (decision 0159): its FTP listing and ProteomeXchange's record are read into the types the MassIVE path
/// takes, its files come over HTTPS, and every record of the fetch, the screen and the delivery names jPOST, never MassIVE.
/// </summary>
public class JPostTests
{
    private const string Acc = "PXD058684", Jpst = "JPST003472";
    private static readonly IReadOnlyDictionary<string, Profile> Profiles = ProfileLoader.LoadDirectory(TestSupport.ProfilesDir);

    /// <summary>ProteomeXchange's XML for PXD058684 (2026-12-26), shortened.</summary>
    private static string Xml(string jpst = Jpst) => $"""
        <ProteomeXchangeDataset id="{Acc}">
          <DatasetSummary announceDate="2025-06-17" hostingRepository="jPOST" title="Mouse multi-organ protein changes"><Description>Kidneys digested with trypsin</Description></DatasetSummary>
          <DatasetIdentifierList>
            <DatasetIdentifier><cvParam accession="MS:1001919" cvRef="MS" name="ProteomeXchange accession number" value="{Acc}"/></DatasetIdentifier>
            <DatasetIdentifier><cvParam accession="MS:1002632" cvRef="MS" name="jPOST dataset identifier" value="{jpst}"/></DatasetIdentifier>
          </DatasetIdentifierList>
          <SpeciesList><Species><cvParam cvRef="MS" accession="MS:1001469" name="taxonomy: scientific name" value="Mus musculus (Mouse)"/><cvParam cvRef="MS" accession="MS:1001467" name="taxonomy: NCBI TaxID" value="10090"/></Species></SpeciesList>
          <InstrumentList><Instrument id="Instrument_1"><cvParam cvRef="MS" accession="MS:1003028" name="Orbitrap Exploris 480"/></Instrument></InstrumentList>
          <ModificationList><cvParam cvRef="MOD" accession="MOD:01060" name="S-carboxamidomethyl-L-cysteine"/></ModificationList>
          <KeywordList><cvParam cvRef="MS" accession="MS:1001925" name="submitter keyword" value="ageing, mouse organs"/></KeywordList>
        </ProteomeXchangeDataset>
        """;

    private static string Line(string name, long size, char kind = '-') => $"{kind}rw-r--r--    1 0        0        {size} Jun 17  2025 {name}\r\n";

    private static JPostFiles Files(Func<string, string> list, string? xml = "") => new()
    {
        Xml = (_, _) => Task.FromResult(xml == "" ? Xml() : xml),
        List = (folder, _) => Task.FromResult(list(folder.AbsoluteUri)),
    };

    // ---- the record ----

    [Test]
    public async Task TheRecordIsProteomeXchanges()
    {
        var d = (await Files(_ => "").TryGetDatasetAsync(Acc, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((d.MassiveAccession, d.PxdAccession, d.Title), Is.EqualTo((Jpst, Acc, "Mouse multi-organ protein changes")));
            Assert.That(d.Summary, Is.EqualTo("Kidneys digested with trypsin"));
            Assert.That(d.Species.Single(), Is.EqualTo(new MassiveSpecies("10090", "Mus musculus (Mouse)", null!)));
            Assert.That(d.Instruments.Single().Name, Is.EqualTo("Orbitrap Exploris 480"));
            Assert.That(d.Modifications.Single().Accession, Is.EqualTo("MOD:01060"));
            Assert.That(d.Keywords, Is.EqualTo(new[] { "ageing, mouse organs" }));
        });
    }

    [Test]
    public async Task ARecordThatNamesNoJPostDatasetIsNone()
    {
        Assert.That(JPostFiles.Record(Xml().Replace("MS:1002632", "MS:1002487")), Is.Null);
        Assert.That(await Files(_ => "", xml: null).TryGetDatasetAsync(Acc, CancellationToken.None), Is.Null);
        Assert.Throws<MzLibException>(() => JPostFiles.Record("not xml"));
        Assert.Throws<MzLibException>(() => JPostFiles.Record(Xml("../elsewhere")), "the accession becomes a path");
    }

    // ---- the listing ----

    [Test]
    public async Task TheListingGivesExactSizesFoldersIncluded()
    {
        var asked = new List<string>();
        var files = await Files(folder =>
        {
            asked.Add(folder);
            return folder.EndsWith("/set%202/", StringComparison.Ordinal) ? Line("b c.raw", 7)
                : "total 3\r\n" + Line(".", 1, 'd') + Line("a.raw", 2239052364) + Line("set 2", 4096, 'd') + Line("latest -> a.raw", 5, 'l');
        }).ListFilesAsync(Acc, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(asked, Is.EqualTo(new[] { $"ftp://ftp.jpostdb.org/{Jpst}/", $"ftp://ftp.jpostdb.org/{Jpst}/set%202/" }));
            Assert.That(files.Select(f => (f.Path, f.SizeBytes, f.IsLink)), Is.EqualTo(new[] { ("a.raw", (long?)2239052364, false), ("set 2/b c.raw", 7, false), ("latest", null, true) }));
            Assert.That(files.Select(f => f.DatasetAccession), Is.All.EqualTo(Jpst));
        });
    }

    [Test]
    public async Task ItsOwnAccessionNeedsNoRecord()
    {
        var files = Files(_ => Line("a.raw", 3), xml: null);
        Assert.That((await files.ListFilesAsync("jpst003472", CancellationToken.None)).Single().DatasetRoot, Is.EqualTo("/" + Jpst));
        Assert.ThrowsAsync<MzLibException>(() => files.ListFilesAsync(Acc, CancellationToken.None), "ProteomeXchange does not know it");
    }

    [TestCase("", TestName = "AnEmptyListing")]
    [TestCase("something else\r\n", TestName = "AnUnreadableLine")]
    public void AListingThatCannotBeTrustedThrows(string listing) =>
        Assert.ThrowsAsync<MzLibException>(() => Files(_ => listing).ListFilesAsync(Acc, CancellationToken.None));

    [Test]
    public void FoldersWithoutEndAreRefused() =>
        Assert.ThrowsAsync<MzLibException>(() => Files(_ => Line("again", 1, 'd')).ListFilesAsync(Acc, CancellationToken.None));

    /// <summary>A one-connection FTP server on this machine: it answers the listing's commands, sends <paramref name="body"/>, and ends with <paramref name="last"/>.</summary>
    private static async Task<string> FromServer(string body, string last, string? refuse = null, TimeSpan? timeout = null, CancellationToken ct = default, bool hang = false)
    {
        var control = new TcpListener(IPAddress.Loopback, 0);
        control.Start();
        int port = ((IPEndPoint)control.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await control.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            using var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
            TcpListener? data = null;
            await writer.WriteLineAsync("220 ready");
            while (await reader.ReadLineAsync() is { } command)
            {
                string verb = command.Split(' ')[0].ToUpperInvariant();
                if (verb is "EPSV" or "PASV")
                {
                    data = new TcpListener(IPAddress.Loopback, 0);
                    data.Start();
                    int p = ((IPEndPoint)data.LocalEndpoint).Port;
                    await writer.WriteLineAsync(verb == "EPSV" ? $"229 Entering Extended Passive Mode (|||{p}|)" : $"227 Entering Passive Mode (127,0,0,1,{p / 256},{p % 256})");
                }
                else if (verb == "LIST")
                {
                    if (hang) { await Task.Delay(TimeSpan.FromSeconds(3)); return; }
                    if (refuse is not null) { await writer.WriteLineAsync(refuse); continue; }
                    await writer.WriteLineAsync("150 here it comes");
                    using (var sent = await data!.AcceptTcpClientAsync())
                        await sent.GetStream().WriteAsync(Encoding.ASCII.GetBytes(body));
                    data.Stop();
                    await writer.WriteLineAsync(last);
                }
                else await writer.WriteLineAsync(verb switch { "USER" => "331 name ok", "PASS" => "230 in", "PWD" => "257 \"/\"", "QUIT" => "221 bye", "OPTS" => "200 ok", "TYPE" => "200 ok", _ => "250 ok" });
            }
        }, CancellationToken.None);
        try { return await JPostFiles.ListFolderAsync(new Uri($"ftp://127.0.0.1:{port}/{Jpst}/"), timeout ?? TimeSpan.FromSeconds(20), ct); }
        finally { control.Stop(); }
    }

    [Test]
    public async Task AFoldersListIsReadWhole() =>
        Assert.That(await FromServer(Line("a.raw", 5) + Line("b.raw", 6), "226 done"), Is.EqualTo(Line("a.raw", 5) + Line("b.raw", 6)));

    [Test]
    public void AListingCutShortIsUnavailabilityNeverAShorterListing() =>
        Assert.ThrowsAsync<HttpRequestException>(() => FromServer(Line("a.raw", 5), "426 connection closed; transfer aborted"));

    [Test]
    public void AFolderTheServerRefusesIsNotAnOutage() =>
        Assert.ThrowsAsync<MzLibException>(() => FromServer("", "", refuse: "550 no such folder"));

    [Test]
    public void ASilentServerTimesOutAsUnavailabilityAndACallersCancelIsACancel()
    {
        Assert.ThrowsAsync<HttpRequestException>(() => FromServer("", "", hang: true, timeout: TimeSpan.FromMilliseconds(500)));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        Assert.CatchAsync<OperationCanceledException>(() => FromServer("", "", hang: true, ct: cancel.Token));
    }

    // ---- the download ----

    private sealed class Store(byte[] content) : HttpMessageHandler
    {
        public readonly List<string> Asked = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
            response.Headers.ETag = new EntityTagHeaderValue("\"68503f13-85753a4c\"");
            return Task.FromResult(response);
        }
    }

    [Test]
    public async Task AFileComesOverHttpsToItsPathBelowTheDataset()
    {
        string dir = TestSupport.TempDir();
        var store = new Store(new byte[] { 1, 2, 3 });
        var files = new JPostFiles { Downloader = () => new PrideArchiveClient(new HttpClient(store)) };
        var file = new MassiveFile(Jpst, "/" + Jpst, "set 2/b #1.raw", 3);
        string path = await files.DownloadAsync(file, dir, CancellationToken.None);
        Assert.That(store.Asked, Is.EqualTo(new[] { $"https://storage.jpostdb.org/{Jpst}/set%202/b%20%231.raw" }));
        Assert.That(path, Is.EqualTo(MassiveFetch.StagedPath(file, dir)));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    // ---- the fetch and the batch ----

    /// <summary>jPOST offline: real listing and record code, and downloads of the listed size.</summary>
    private sealed class FakeJPost : IMassiveFiles
    {
        private readonly JPostFiles _real = Files(_ => Line("kidney_old.raw", 65) + Line("kidney_old.mzML", 90) + Line("kidney_young.raw", 64) + Line("all.pdResult", 900));
        public readonly List<string> Asked = new(), Downloaded = new();
        public Task<MassiveDataset?> TryGetDatasetAsync(string accession, CancellationToken ct) { Asked.Add(accession); return _real.TryGetDatasetAsync(accession, ct); }
        public Task<IReadOnlyList<MassiveFile>> ListFilesAsync(string accession, CancellationToken ct) { Asked.Add(accession); return _real.ListFilesAsync(accession, ct); }
        public Task<string> DownloadAsync(MassiveFile file, string dir, CancellationToken ct)
        {
            string p = MassiveFetch.StagedPath(file, dir);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[file.SizeBytes!.Value]);
            lock (Downloaded) Downloaded.Add(file.Path);
            return Task.FromResult(p);
        }
    }

    private static void SaysJPostAndNeverMassive(string text) => Assert.That(text, Does.Contain("jPOST").And.Not.Contain("massive").IgnoreCase);

    [Test]
    public async Task FetchRepositoryJPostWritesJPostsNames()
    {
        string root = TestSupport.TempDir(), outDir = Path.Combine(root, "run", Acc, "02_fetch");
        string machine = TestSupport.WriteFile(root, "machine.toml", $"work_root = '{root}'\n[metamorpheus]\n\"1.1.16\" = 'C:/nowhere/CMD.exe'\n");
        var output = new StringWriter();
        var jpost = new FakeJPost();
        int exit = await Program.RunAsync(new[] { "fetch", Acc, "--repository", "jpost", "--out", outDir, "--machine", machine }, output, CancellationToken.None, massiveFiles: () => jpost);
        Assert.That(exit, Is.EqualTo(0), output.ToString());
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "fetch_manifest.json")))!;
        string provenance = File.ReadAllText(Path.Combine(outDir, "provenance.json"));
        Assert.Multiple(() =>
        {
            Assert.That((string?)JsonNode.Parse(output.ToString())!["data"]!["repository"], Is.EqualTo("jPOST"));
            Assert.That(((string?)manifest["repository"], (string?)manifest["jpost_accession"]), Is.EqualTo(("jPOST", Jpst)));
            Assert.That(((string?)manifest["files"]![0]!["jpost_path"], (long?)manifest["files"]![0]!["jpost_size_bytes"]), Is.EqualTo(("kidney_old.raw", (long?)65)));
            Assert.That(jpost.Downloaded, Is.EquivalentTo(new[] { "kidney_old.raw", "kidney_young.raw" }), "the mzML is the same run, and the rest is no run");
            Assert.That(provenance, Does.Contain("jPOST gives no checksum"));
            SaysJPostAndNeverMassive(manifest.ToJsonString());
            SaysJPostAndNeverMassive(provenance);
        });
    }

    [Test]
    public async Task WithNoFilesGivenTheVerbAsksJPostItself()
    {
        string root = TestSupport.TempDir();
        string machine = TestSupport.WriteFile(root, "machine.toml", $"work_root = '{root}'\n[metamorpheus]\n\"1.1.16\" = 'C:/nowhere/CMD.exe'\n");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var output = new StringWriter();
        Assert.That(await Program.RunAsync(new[] { "fetch", Acc, "--repository", "jpost", "--out", Path.Combine(root, "02_fetch"), "--machine", machine }, output, cancelled.Token), Is.EqualTo(1));
        Assert.That(output.ToString(), Does.Contain("cancel").IgnoreCase);
    }

    private sealed class NoPride : IPrideFiles
    {
        public Task<List<PrideArchiveFile>> ListFilesAsync(string a, CancellationToken ct) => throw new InvalidOperationException("PRIDE was asked");
        public Task<List<string>> ListFtpNamesAsync(string a, CancellationToken ct) => throw new InvalidOperationException("PRIDE was asked");
        public Task<string> DownloadAsync(PrideArchiveFile f, string dir, CancellationToken ct) => throw new InvalidOperationException("PRIDE was asked");
    }

    private const string Sheet = "source name\tcharacteristics[organism]\tcomment[cleavage agent details]\tcomment[label]\tcomment[data file]\n"
        + "s1\tMus musculus\tNT=Trypsin;AC=MS:1001251\tlabel free sample\tkidney_young.raw\ns2\tMus musculus\tNT=Trypsin;AC=MS:1001251\tlabel free sample\tkidney_old.raw\n";

    private static (BatchRunner Runner, FakeJPost JPost, string Dir) Runner(bool sheet)
    {
        string dir = TestSupport.TempDir();
        if (sheet) PlaceSheet(dir);
        var question = QuestionLoader.Load(TestSupport.WriteFile(dir, "question.toml",
            "question = \"q\"\nprofiles = [\"label-free-dda-uniprot@1\"]\n[discover]\nkeywords = [\"kidney\"]\norganisms = [\"Mus musculus (mouse)\"]\n"
            + "[batch]\nrun_root = \"runs\"\nstate_dir = \"state\"\nqueue = \"queue.json\"\n[designs]\ndir = \"designs\"\n"));
        var machine = Machine.Load(TestSupport.WriteFile(dir, "machine.toml", $"work_root = '{dir}'\nmin_free_gb = 0\n[metamorpheus]\n\"1.1.13\" = 'C:/nowhere/CMD.exe'\n"));
        var (jpost, search) = (new FakeJPost(), new FakeSearch());
        search.ProteomeXchange[Acc] = FakeSearch.PxXml(Acc, "jPOST");
        return (new BatchRunner(question, Profiles, machine, new NoPride(), search, "2026-12-26")
        {
            JPost = jpost,
            ProteomeRetrieveForTest = (id, directory) => { string p = Path.Combine(directory, $"{id}_reviewed.xml"); File.WriteAllText(p, "<uniprot/>"); return p; },
        }, jpost, dir);
    }

    private static void PlaceSheet(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "designs"));
        File.WriteAllText(Path.Combine(dir, "designs", Acc + ".sdrf.tsv"), Sheet);
    }

    private static Task<Profile?> Probe(BatchRunner r) => r.ProbeAsync(new QueueEntry(Acc, "t", "mouse"), CancellationToken.None);
    private static JsonNode State(BatchRunner r) => r.State()["datasets"]![Acc]!;

    [Test]
    public async Task WithoutADesignSdrfItWaitsBeforeJPostIsAskedAndTheSdrfGivesItAnotherLook()
    {
        var (runner, jpost, dir) = Runner(sheet: false);
        Assert.That(await Probe(runner), Is.Null);
        Assert.That(((string?)State(runner)["status"], (string?)State(runner)["hosting_repository"]), Is.EqualTo(("waiting_jpost_sdrf", "jPOST")));
        Assert.That(jpost.Asked, Is.Empty);
        Assert.That(runner.Settled(Acc), Is.EqualTo("waiting_jpost_sdrf"));
        PlaceSheet(dir);
        Assert.That(runner.Settled(Acc), Is.Empty);
    }

    [Test]
    public void ADepositAnEarlierReleaseSettledForItsHostGetsALook()
    {
        var (runner, _, _) = Runner(sheet: true);
        Assert.That(runner.Settled(Acc, new JsonObject { ["status"] = BatchRunner.OtherRepositoryStatus, ["hosting_repository"] = "jPOST" }), Is.Empty);
    }

    [Test]
    public async Task ItIsScreenedAndFetchedFromJPostUnderItsOwnName()
    {
        var (runner, jpost, dir) = Runner(sheet: true);
        Assert.That(await Probe(runner), Is.Null, "the probe file is zeros, which QC cannot read");
        string log = File.ReadAllText(Path.Combine(dir, "state", "batch.log")), run = Path.Combine(dir, "runs", Acc);
        Assert.Multiple(() =>
        {
            Assert.That((string?)State(runner)["status"], Is.EqualTo("skipped_acquisition"), log);
            Assert.That(jpost.Downloaded, Is.Not.Empty.And.All.EndsWith(".raw"));
            Assert.That(log, Does.Contain($"hosted by jPOST ({Jpst}); 2 raw file(s)").And.Contain("arrived from jPOST's HTTPS file store"));
            Assert.That((string?)JsonNode.Parse(File.ReadAllText(Path.Combine(run, "02_fetch", "fetch_manifest.json")))!["repository"], Is.EqualTo("jPOST"));
            string record = File.ReadAllText(Directory.GetFiles(Path.Combine(run, "01_experiment"), "*.json").Single());
            Assert.That(record, Does.Contain("jpost_record_text").And.Not.Contain("massive_record").And.Not.Contain("pride_record"));
            Assert.That(log, Does.Not.Contain("MassIVE"));
        });
    }

    [Test]
    public void ItsSpeciesAndChemistryAreFiledUnderJPost()
    {
        var record = JPostFiles.Record(Xml())!;
        Assert.That(BatchRunner.MassiveOrganismPark(record, "mouse", 10090, "jPOST"), Is.Null);
        Assert.That(BatchRunner.MassiveOrganismPark(record, "human", 9606, "jPOST"), Does.StartWith("jPOST's record names Mus musculus (Mouse) (taxon 10090)"));
        var chemistry = RepositoryChemistry.From(record, "jpost");
        Assert.That((chemistry.PtmSource, chemistry.QuantificationSource), Is.EqualTo(("jpost_declared_modifications", "jpost_dataset_record")));
    }

    [Test]
    public void TheManifestEntryNamesJPostAsTheSource()
    {
        string dir = TestSupport.TempDir(), run = Path.Combine(dir, "runs", Acc);
        foreach (string f in new[] { "02b_qc", "02_fetch", "04_search" }) Directory.CreateDirectory(Path.Combine(run, f));
        File.WriteAllText(Path.Combine(run, "02b_qc", "qc_report.json"), """{"a.raw":{"pass":true,"fail_reasons":[]}}""");
        File.WriteAllText(Path.Combine(run, "04_search", "provenance.json"), """{"tools":{"MetaMorpheus":{"release":"1.1.13"}}}""");
        File.WriteAllText(Path.Combine(run, "02_fetch", "fetch_manifest.json"), $$"""{"repository":"jPOST","jpost_accession":"{{Jpst}}","files":[{"name":"a.raw"}]}""");
        string manifest = TestSupport.WriteFile(dir, "manifest.yaml", "manifest_version: 1\ndatasets:\n");
        ManifestEntry.Append(manifest, new QueueEntry(Acc, "t", "mouse"), Profiles["label-free-dda@12"], run, null, dir);
        Assert.That(File.ReadAllText(manifest), Does.Contain($"jPOST ({Jpst}) is the source of truth"));
    }

    // The listing and the record only: the raw files are 2 GB each.
    [Test, Category("ExternalService")]
    public async Task LiveJPostListsPxd058684() =>
        await ExternalServiceTestHelper.RunAsync("jPOST", async () =>
        {
            var jpost = new JPostFiles();
            var record = await jpost.TryGetDatasetAsync(Acc, CancellationToken.None);
            var raws = MassiveFetch.Runs(await jpost.ListFilesAsync(Acc, CancellationToken.None), ".raw").Fetchable;
            Assert.That(record!.Species.Select(s => s.TaxId), Is.EqualTo(new[] { "10090" }));
            Assert.That(raws.Count(f => f.FileName.Contains("Kidneys")), Is.EqualTo(45));
            Assert.That(raws.Single(f => f.FileName.StartsWith("April162021_Kidneys_1_3M", StringComparison.Ordinal)).SizeBytes, Is.EqualTo(2239052364));
        });
}
