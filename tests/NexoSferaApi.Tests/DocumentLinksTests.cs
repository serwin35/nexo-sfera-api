using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>Links nexo keeps on a document, read for <c>GET /api/documents/{id}</c> (no Nexo needed).</summary>
public sealed class DocumentLinksTests
{
    private static Dokument Doc(int id, string symbol) => new() { Id = id, Symbol = symbol };

    [Fact]
    public void Production_rw_lists_its_pw_once_per_relation()
    {
        var rw = Doc(10, "RW");
        var pw = Doc(11, "PW");
        rw.DokumentyPowiazane.Add(pw);
        rw.DokumentyPowiazane.Add(pw);
        rw.DokumentyRealizujace.Add(pw);

        var links = DocumentLinks.Read(rw);

        Assert.Equal(
            new[] { (11, "PW", DocumentLinks.RealizedBy), (11, "PW", DocumentLinks.Related) },
            links.Select(l => (l.Id, l.Symbol!, l.RelationType!)).ToArray());
    }

    [Fact]
    public void Associated_documents_are_listed_from_both_ends()
    {
        var rw = Doc(20, "RW");
        var pw = Doc(21, "PW");
        var association = new Skojarzenie { GlownyDokument = pw, SkojarzonyDokument = rw };
        pw.SkojarzeniaWKtorychGlowny.Add(association);
        rw.SkojarzeniaWKtorychSkojarzony.Add(association);

        var fromPw = Assert.Single(DocumentLinks.Read(pw));
        var fromRw = Assert.Single(DocumentLinks.Read(rw));

        Assert.Equal((20, DocumentLinks.Associates), (fromPw.Id, fromPw.RelationType));
        Assert.Equal((21, DocumentLinks.AssociatedBy), (fromRw.Id, fromRw.RelationType));
    }

    [Fact]
    public void Association_with_something_other_than_a_document_is_left_out()
    {
        var pw = Doc(22, "PW");
        pw.SkojarzeniaWKtorychGlowny.Add(new Skojarzenie { GlownyDokument = pw });

        Assert.Empty(DocumentLinks.Read(pw));
    }

    [Theory]
    [InlineData(5, true, 5, true, "A document cannot be associated with itself.")]
    [InlineData(5, false, 6, true, "Document 5 not found.")]
    [InlineData(5, true, 6, false, "Document 6 not found.")]
    [InlineData(5, true, 6, true, null)]
    public void Association_refusals(int mainId, bool mainFound, int associatedId, bool associatedFound, string? refusal)
    {
        Assert.Equal(refusal, DocumentSkojarzenie.Refusal(mainId, mainFound, associatedId, associatedFound));
    }

    [Fact]
    public void Document_without_links_gives_an_empty_list()
    {
        Assert.Empty(DocumentLinks.Read(Doc(12, "PW")));
    }

    [Fact]
    public void Self_link_is_left_out()
    {
        var pw = Doc(13, "PW");
        pw.DokumentyRealizowane.Add(pw);
        pw.DokumentyRealizowane.Add(Doc(14, "ZP"));

        var link = Assert.Single(DocumentLinks.Read(pw));
        Assert.Equal((14, DocumentLinks.Realizes), (link.Id, link.RelationType));
    }
}
