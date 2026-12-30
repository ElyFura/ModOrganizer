using ModOrganizer.Core.Models;

namespace ModOrganizer.Core.Scanning;

public static class FileClassifier
{
    /// <summary>
    /// Every extension the app treats as a picture, lower case with the dot. The one list
    /// the scanner, drag and drop and the preview picker all use - four slightly different
    /// copies are how .jfif slipped through.
    ///
    /// .jfif, .jpe, .pjpeg and .pjp are plain JPEGs under another name: Chrome and Discord
    /// save downloads as .jfif, and Explorer shows them as "JPG", so to the user they are
    /// JPGs that simply had no preview.
    /// </summary>
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".jpe", ".pjpeg", ".pjp",
        ".png", ".webp", ".bmp", ".gif"
    };

    public static bool IsImage(string fileName) =>
        ImageExtensions.Contains(Path.GetExtension(fileName));

    public static ModFileKind Classify(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ImageExtensions.Contains(ext)) return ModFileKind.Image;

        return ext switch
        {
            ".pmp" => ModFileKind.Pmp,
            ".pose" => ModFileKind.Pose,
            ".ttmp2" => ModFileKind.Ttmp2,
            ".txt" or ".md" or ".pdf" or ".docx" or ".doc" or ".html" or ".htm" or ".rtf" => ModFileKind.Doc,
            _ => ModFileKind.Other
        };
    }

    public static bool ShouldHash(ModFileKind kind) =>
        kind is ModFileKind.Pmp or ModFileKind.Ttmp2;
}
