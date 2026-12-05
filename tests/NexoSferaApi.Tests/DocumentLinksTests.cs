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
