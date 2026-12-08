using System.Globalization;
using System.Text.Json.Nodes;
using PXReprise.Bundle;
using PXReprise.Catalog;
using PXReprise.Ingest;
using PXReprise.Ingest.Sources;

namespace PXReprise.Data.Tests;

/// <summary>Schema 0.0.19 (G160): a DIA search that says what each quantity is. MetaMorpheus #3009 fills the kind, floor and MS1 columns
/// that 1.1.16 leaves blank, in the words these tests write into the 1.1.16 table.</summary>
public partial class DiaIngestTests
{
    /// <summary>Fills a table as #3009 does: every quantity a <c>Value</c> with a floor of 0, and an MS1 quantity beside it. Then makes
    /// <paramref name="edit"/>'s changes to each row, by its place in the file.</summary>
    private static void FillKinds(Folder f, Action<int, Action<string, string>>? edit = null)
    {
        var at = 0;
        EditRows(f.Precursors, (header, cells) =>
        {
            void Set(string column, string value) => cells[header.IndexOf(column)] = value;
            Set("Quantity State", "Value");
            Set("Quantity Floor", "0");
            Set("MS1 Quantity", (1000.5 + at).ToString(CultureInfo.InvariantCulture));
            Set("MS1 Quantity State", "Value");
            Set("MS1 Quantity Floor", "0");
            edit?.Invoke(at, Set);
            at++;
            return cells;
        });
    }

    private static void EachKind(Folder f) => FillKinds(f, (row, set) =>
    {
        switch (row)
        {
            case 0:
                set("Precursor Quantity", "");
                set("Quantity State", "BelowFloor");
                set("Quantity Floor", "2.5");
                break;
            case 1:
                set("Precursor Quantity", "");
                set("Quantity State", "NotLooked");
                break;
            case 2:
                set("MS1 Quantity", "");
                set("MS1 Quantity State", "BelowFloor");
                set("MS1 Quantity Floor", "1.5");
                break;
            case 3:
                set("MS1 Quantity", "");
                set("MS1 Quantity State", "NotLooked");
                break;
        }
    });

    private static List<string> DefinitionIds(IngestResult result) => Table(result, "definitions").Select(d => (string)d["definition_id"]!).ToList();

    private static JsonNode DiaNotes(IngestResult result) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(result.BundlePath, BundleWriter.ManifestName)))!["dia"]!;

    private static readonly string[] KindColumns = ["quantity_kind", "quantity_floor", "ms1_quantity", "ms1_quantity_kind", "ms1_quantity_floor"];

    [Test]
    public void EachQuantitysKindIsOnItsPrecursorsRow()
    {
        var result = Ingest(Build(EachKind));
        var precursors = Table(result, "precursors");
        object?[] Kinds(int row) => KindColumns.Select(c => precursors[row][c]).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(Kinds(0), Is.EqualTo(new object?[] { "BelowFloor", 2.5, 1000.5, "Value", null }));
            Assert.That(Kinds(1), Is.EqualTo(new object?[] { "NotLooked", null, 1001.5, "Value", null }), "a floor of 0 is one that is not known");
            Assert.That(Kinds(2), Is.EqualTo(new object?[] { "Value", null, null, "BelowFloor", 1.5 }));
            Assert.That(Kinds(3), Is.EqualTo(new object?[] { "Value", null, null, "NotLooked", null }));
            Assert.That(Kinds(4), Is.EqualTo(new object?[] { "Value", null, 1004.5, "Value", null }));

            Assert.That(result.RowCounts["precursors"], Is.EqualTo(32));
            Assert.That(result.RowCounts["quant_values"], Is.EqualTo(30), "a Value has a row, and nothing else does");
            Assert.That(Table(result, "quant_values").Select(q => q["definition_id"]).Distinct(), Is.EqualTo(new[] { Dia.QuantityDefinitionId }),
                "the MS1 quantity is never among them, so no sum over a DIA dataset's quantities can mix the two");
            Assert.That(Codes(result), Does.Not.Contain("dia_quantity_kinds_absent"));
            Assert.That(DefinitionIds(result), Does.Contain(Dia.KindDefinitionId).And.Contain(Dia.Ms1DefinitionId));
            Assert.That(DiaNotes(result)["quantity_kinds"]!.ToJsonString(), Is.EqualTo("""{"BelowFloor":1,"NotLooked":1,"Value":30}"""));
            Assert.That(DiaNotes(result)["ms1_quantity_kinds"]!.ToJsonString(), Is.EqualTo("""{"BelowFloor":1,"NotLooked":1,"Value":30}"""));
            Assert.That(result.Mismatches, Is.Empty);
        });
    }

    /// <summary>What a 1.1.16 search wrote is stored as it was: nothing is made up for the columns it left blank.</summary>
    [Test]
    public void ASearchThatWroteNoKindsHasNone()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Table(_ok, "precursors").SelectMany(p => KindColumns.Select(c => p[c])), Is.All.Null);
            Assert.That(DefinitionIds(_ok), Does.Not.Contain(Dia.KindDefinitionId).And.Not.Contain(Dia.Ms1DefinitionId));
            Assert.That((string)DiaNotes(_ok)["quantity_kinds"]!, Does.StartWith("none in the file"));
            Assert.That(DiaNotes(_ok).AsObject().ContainsKey("ms1_quantity_kinds"), Is.False);
        });
    }

    /// <summary>QuantProject's v3.38: in a file that carries kinds, a filled quantity with no kind is a <c>Value</c>. The file's kinds are
    /// known only once it is read, so the row that shows them may come last.</summary>
    [Test]
    public void AFilledQuantityWithNoKindIsAValueInAFileThatCarriesKinds()
    {
        var result = Ingest(Build(f => FillKinds(f, (row, set) =>
        {
            if (row < 31) set("Quantity State", "");
            set("MS1 Quantity", "");
            set("MS1 Quantity State", "");
            set("MS1 Quantity Floor", "");
        })));
        Assert.Multiple(() =>
        {
            Assert.That(Table(result, "precursors").Select(p => p["quantity_kind"]), Is.All.EqualTo("Value"));
            Assert.That(Table(result, "precursors").Select(p => p["ms1_quantity_kind"]), Is.All.Null, "the MS1 columns are read on their own");
            Assert.That(DefinitionIds(result), Does.Contain(Dia.KindDefinitionId).And.Not.Contain(Dia.Ms1DefinitionId));
        });
    }

    [TestCase("Quantity State", "Imputed", "`Quantity State` is 'Imputed', which is not a kind")]
    [TestCase("Quantity State", "BelowFloor", "`Quantity State` is BelowFloor and `Precursor Quantity` is '")]
    [TestCase("Precursor Quantity", "", "`Quantity State` is Value and `Precursor Quantity` is ''")]
    [TestCase("Quantity Floor", "-1", "`Quantity Floor` is '-1'")]
    [TestCase("Quantity Floor", "low", "`Quantity Floor` is 'low'")]
    [TestCase("MS1 Quantity", "0", "`MS1 Quantity` is '0'. A filled DIA quantity must be finite and above 0")]
    [TestCase("MS1 Quantity", "", "`MS1 Quantity State` is Value and `MS1 Quantity` is ''")]
    public void AQuantityThatDoesNotFitItsKindIsRefused(string column, string value, string message)
    {
        var folder = Build(f => FillKinds(f, (row, set) => { if (row == 2) set(column, value); }));
        var e = Assert.Throws<IngestException>(() => Ingest(folder));
        // The table's note and header are lines 1 and 2, so its third row is line 5.
        Assert.That(e!.Message, Does.Contain(message).And.Contain("line 5:"));
    }

    [Test]
    public void ARowWithNeitherAQuantityNorAKindIsRefusedInAFileThatCarriesKinds()
    {
        var folder = Build(f => FillKinds(f, (row, set) =>
        {
            if (row != 2) return;
            set("Precursor Quantity", "");
            set("Quantity State", "");
        }));
        var e = Assert.Throws<IngestException>(() => Ingest(folder));
        Assert.That(e!.Message, Does.Contain("line 5: `Precursor Quantity` and `Quantity State` are both blank"));
    }

    /// <summary>The catalog serves the kinds, and its check lets the two engine names of one precursor differ: one measured, one not.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void TheCatalogServesEachKind(bool folder)
    {
        var bundle = BundleRef.Load(Ingest(Build(EachKind)).BundlePath);
        var catalog = Catalog(folder, bundle);
        Assert.That(Rows(catalog, "SELECT quantity_kind, count(*) FROM precursors GROUP BY 1 ORDER BY 1").Select(r => ((string)r[0]!, (long)r[1]!)),
            Is.EqualTo(new[] { ("BelowFloor", 1L), ("NotLooked", 1L), ("Value", 30L) }));
        Assert.That(One(catalog, "SELECT count(quantity_kind) > 0 FROM precursors_1pct"), Is.EqualTo(true));

        // UNIMOD:35 under two of the search's names, in one run: one precursor, measured under the first and not under the second.
        var named = BundleRef.Load(Ingest(Build(f =>
        {
            SetFirst(f.Precursors, "Full Sequence", "M[Common Variable:Oxidation on M]AAAK");
            SetFirst(f.Precursors, "Base Sequence", "MAAAK");
            CopyFirst(f.Precursors, (header, cells) => cells[header.IndexOf("Full Sequence")] = "M[UniProt:Methionine (R)-sulfoxide on M]AAAK");
            FillKinds(f, (row, set) =>
            {
                if (row != 1) return;
                set("Precursor Quantity", "");
                set("Quantity State", "NotLooked");
            });
        })).BundlePath);
        Assert.That(() => Catalog(folder, named), Throws.Nothing);
    }
}
