namespace NexoSferaApi.Models.Dto;

/// <summary>Outcome of <c>POST /api/documents/{id}/associations</c>.</summary>
public class SkojarzenieResultDto
{
    public int MainDocumentId { get; set; }
    public string? MainDocument { get; set; }
    public int AssociatedDocumentId { get; set; }
    public string? AssociatedDocument { get; set; }

    /// <summary>The two documents were associated already (either way round); nothing is written.</summary>
    public bool AlreadyAssociated { get; set; }

    /// <summary>Why nothing can be written (missing document, a document with itself); null when allowed.</summary>
    public string? Refusal { get; set; }

    /// <summary>The association is in the database after this call (read back).</summary>
    public bool Applied { get; set; }

    public List<string> Errors { get; set; } = new();
}
