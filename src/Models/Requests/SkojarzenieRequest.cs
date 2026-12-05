using System.ComponentModel.DataAnnotations;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Associate another document with a document ("Dokumenty skojarzone" in Subiekt nexo). The document in the path is the
/// main one, <see cref="DocumentId"/> the associated one. Dry run unless <see cref="Apply"/> is true.
/// </summary>
public class SkojarzenieRequest
{
    /// <summary>Id of the document to associate.</summary>
    [Required]
    public int DocumentId { get; set; }

    /// <summary>Optional description of the association (Skojarzenie.Opis).</summary>
    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>Save the association; false (default) only checks and reports.</summary>
    public bool Apply { get; set; }
}
