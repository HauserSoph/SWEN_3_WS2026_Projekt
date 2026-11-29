namespace Paperless.Contracts;

public sealed record DocumentUploadJob(
    int Version,
    Guid DocumentId,
    string FileName,
    string ContentType,
    long Length,
    string? StagedFilePath = null,
    string? ObjectKey = null)
{
    public static string PdfKey(Guid documentId) => $"originals/{documentId:N}.pdf";
    public static string OcrKey(Guid documentId) => $"ocr/{documentId:N}.txt";
}
