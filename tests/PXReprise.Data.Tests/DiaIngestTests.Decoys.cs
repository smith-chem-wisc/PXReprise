using System.Text.Json.Nodes;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Data.Tests;

/// <summary>G178: from MetaMorpheus #3028 (after 1.1.16) the DIA task's three tables also list the decoys that pass, labelled
/// <c>D</c>, while results.txt's headline still counts targets and contaminants only (dia 016). The decoys are kept, as a DDA
/// search's decoy PSMs and decoy protein groups are, and nothing counted as an identification moves.</summary>
public partial class DiaIngestTests
{
    /// <summary>The fixture's first precursor, <c>HQTHGSLLR</c>, reversed as a library decoy is: all but its last residue.</summary>
    private const string DecoySequence = "LLSGHTQHR";

    private IngestResult? _decoys;

    /// <summary>The fixture as a MetaMorpheus with #3028 writes it: one decoy precursor that passes, in both runs, its decoy
    /// peptide and a decoy protein group. The search's own counts (results.txt, provenance) are the fixture's, unchanged.</summary>
    private IngestResult WithDecoys() => _decoys ??= Ingest(Build(f =>
    {
        void Decoy(List<string> header, string[] cells, IReadOnlyDictionary<string, string> set)
        {
            foreach (var (column, value) in set) cells[header.IndexOf(column)] = value;
        }
        foreach (var run in new[] { Old1, Old2 })
            CopyFirst(f.Precursors, (header, cells) => Decoy(header, cells, new Dictionary<string, string>
            {
                ["File Name"] = run + ".raw", ["Full Sequence"] = DecoySequence, ["Base Sequence"] = DecoySequence,
                ["Protein Accession"] = "DECOY_P98160", ["Decoy/Contaminant/Target"] = "D", ["Score"] = "0.1",
                ["QValue_Precursor_Run"] = "0.009", ["QValue_Precursor_Global"] = "0.009",
            }));
        CopyFirst(Path.Combine(f.Results, Dia.PeptideFile), (header, cells) => Decoy(header, cells, new Dictionary<string, string>
        {
            ["Full Sequence"] = DecoySequence, ["Base Sequence"] = DecoySequence, ["Protein Accession"] = "DECOY_P98160",
            ["Decoy/Contaminant/Target"] = "D", ["QValue_Peptide_Global"] = "0.009",
        }));
        CopyFirst(f.ProteinGroups, (header, cells) => Decoy(header, cells, new Dictionary<string, string>
        {
            ["Protein Accession"] = "DECOY_P55072", ["Gene"] = "", ["Protein Decoy/Contaminant/Target"] = "D", ["Protein QValue"] = "0.009",
        }));
    }));

    [Test]
    public void TheSearchsCountsLeaveItsDecoysOut()
    {
        var decoys = WithDecoys();
        var checks = decoys.Checks.ToDictionary(c => (string)c["name"]!, c => c);
        Assert.Multiple(() =>
        {
            Assert.That(decoys.Mismatches, Is.Empty, "results.txt counts no decoy, and neither does the check");
            Assert.That(checks["dia_precursors"]["observed"], Is.EqualTo(31.0));
            Assert.That(checks[$"dia_precursors_run:{Old1}"]["observed"], Is.EqualTo(16.0));
            Assert.That(checks[$"dia_precursors_run:{Old2}"]["observed"], Is.EqualTo(16.0));
            Assert.That((long)DiaNotes(decoys)["decoy_precursors"]!, Is.EqualTo(1L));
            Assert.That(DiaNotes(_ok).AsObject().ContainsKey("decoy_precursors"), Is.False, "a search with none keeps its notes");
        });
    }

    [Test]
    public void ADecoyIsKeptWithItsQuantityAndSaysSo()
    {
        var decoys = WithDecoys();
        var rows = Table(decoys, "precursors").Where(p => (string)p["full_sequence"]! == DecoySequence).ToList();
        var ids = rows.Select(p => (string)p["precursor_id"]!).ToHashSet(StringComparer.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(p => (string)p["target_decoy"]!), Is.EqualTo(new[] { "decoy", "decoy" }), "one row per run");
            Assert.That(decoys.RowCounts["precursors"], Is.EqualTo(_ok.RowCounts["precursors"] + 2));
            Assert.That(Table(decoys, "quant_values").Count(q => ids.Contains((string)q["feature_id"]!)), Is.EqualTo(2),
                "kept, as a DDA search's decoy protein groups keep theirs");
            Assert.That(Table(decoys, "protein_groups").Single(g => (string)g["target_decoy"]! == "decoy")["protein_group_id"], Is.Not.Null);
        });
    }

    /// <summary>Every 1% view, count and check of the catalog is what it is without the decoys.</summary>
    [Test]
    public void NothingCountedAsAnIdentificationMoves()
    {
        var with = Catalog(false, BundleRef.Load(WithDecoys().BundlePath));
        var without = Catalog(false, DiaBundle);
        string[] same =
        [
            "SELECT count(*) FROM precursors_1pct",
            "SELECT n_precursors_1pct FROM dataset_overview",
            "SELECT n_peptidoforms_1pct FROM dataset_overview",
            "SELECT n_protein_groups_1pct FROM dataset_overview",
            "SELECT count(*) FROM peptidoforms_1pct",
            "SELECT count(*) FROM protein_groups_1pct",
            "SELECT count(*) FROM protein_datasets WHERE protein_accession NOT LIKE 'DECOY%'",
            "SELECT count(*) FROM peptide_index",
            "SELECT count(*) FROM protein_index WHERE n_datasets_1pct > 0",
        ];
        Assert.Multiple(() =>
        {
            foreach (var sql in same) Assert.That(One(with, sql), Is.EqualTo(One(without, sql)), sql);
            Assert.That(One(with, "SELECT count(*) FROM precursors WHERE target_decoy = 'decoy'"), Is.EqualTo(2L));
            // A decoy accession is a protein of the searched database with no accepted evidence, as a DDA search's are
            // (protein_index says so: about half of it is decoys).
            Assert.That(Rows(with, "SELECT protein_accession, n_protein_groups, n_peptidoforms FROM protein_datasets WHERE protein_accession LIKE 'DECOY%' ORDER BY 1")
                .Select(r => ((string)r[0]!, Convert.ToInt64(r[1]), Convert.ToInt64(r[2]))),
                Is.EqualTo(new[] { ("DECOY_P55072", 0L, 0L), ("DECOY_P98160", 0L, 0L) }));
            Assert.That(Rows(with, "SELECT ok FROM catalog_checks WHERE NOT ok"), Is.Empty);
        });
    }
}
