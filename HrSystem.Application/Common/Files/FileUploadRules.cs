using ErrorOr;
using Microsoft.AspNetCore.Http;

namespace HrSystem.Application.Common.Files;

/// <summary>What an uploaded file is for; decides the allowed types and the size limit.</summary>
public enum UploadKind
{
    /// <summary>Request attachments, employee documents: PDF, images, Word, Excel.</summary>
    Document = 1,
    /// <summary>Profile pictures, asset photos.</summary>
    Image = 2,
    /// <summary>Bank templates, imports.</summary>
    Spreadsheet = 3
}

/// <summary>
/// P9 (SEC-29, STR-05): one rule set for every upload. The extension must be on the allowlist for the kind, the
/// first bytes must match it (a renamed .exe is refused), the size is capped, and the content type is decided here
/// from the extension, never taken from the client.
/// </summary>
public static class FileUploadRules
{
    public const long MaxDocumentBytes = 10 * 1024 * 1024;
    public const long MaxImageBytes = 5 * 1024 * 1024;
    public const long MaxSpreadsheetBytes = 10 * 1024 * 1024;

    /// <summary>ErrorType for "too large" (mapped to 413 by the API).</summary>
    public const int PayloadTooLargeType = 413;
    /// <summary>ErrorType for a refused type or content (400 with a top-level code, not a validation dictionary).</summary>
    public const int BadFileType = 400;

    private sealed record FileType(string ContentType, UploadKind[] Kinds, Func<byte[], bool> Matches);

    private static readonly byte[] Pdf = "%PDF"u8.ToArray();
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF };
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] Gif = "GIF8"u8.ToArray();
    private static readonly byte[] Zip = { 0x50, 0x4B, 0x03, 0x04 };
    private static readonly byte[] Ole = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    private static readonly UploadKind[] DocumentOrImage = { UploadKind.Document, UploadKind.Image };
    private static readonly UploadKind[] DocumentOrSheet = { UploadKind.Document, UploadKind.Spreadsheet };

    private static readonly Dictionary<string, FileType> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = new("application/pdf", new[] { UploadKind.Document }, b => StartsWith(b, Pdf)),
        [".jpg"] = new("image/jpeg", DocumentOrImage, b => StartsWith(b, Jpeg)),
        [".jpeg"] = new("image/jpeg", DocumentOrImage, b => StartsWith(b, Jpeg)),
        [".png"] = new("image/png", DocumentOrImage, b => StartsWith(b, Png)),
        [".gif"] = new("image/gif", DocumentOrImage, b => StartsWith(b, Gif)),
        [".webp"] = new("image/webp", DocumentOrImage, b => StartsWith(b, "RIFF"u8.ToArray()) && At(b, 8, "WEBP"u8.ToArray())),
        [".heic"] = new("image/heic", DocumentOrImage, IsHeif),
        [".heif"] = new("image/heif", DocumentOrImage, IsHeif),
        [".doc"] = new("application/msword", new[] { UploadKind.Document }, b => StartsWith(b, Ole)),
        [".docx"] = new("application/vnd.openxmlformats-officedocument.wordprocessingml.document", new[] { UploadKind.Document }, b => StartsWith(b, Zip)),
        [".xls"] = new("application/vnd.ms-excel", DocumentOrSheet, b => StartsWith(b, Ole)),
        [".xlsx"] = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", DocumentOrSheet, b => StartsWith(b, Zip)),
        [".csv"] = new("text/csv", new[] { UploadKind.Spreadsheet }, IsText),
    };

    /// <summary>
    /// The kind of a file from the name of the property that carries it (ProfileImage, TemplateFile…) and of the
    /// command it is sent with (an Import command takes spreadsheets).
    /// </summary>
    public static UploadKind KindFor(string propertyName, string? commandName = null)
    {
        string[] image = { "Image", "Picture", "Photo", "Avatar" };
        string[] sheet = { "Template", "Import", "Excel", "Sheet" };
        if (image.Any(n => propertyName.Contains(n, StringComparison.OrdinalIgnoreCase))) return UploadKind.Image;
        if (sheet.Any(n => propertyName.Contains(n, StringComparison.OrdinalIgnoreCase)
                || (commandName?.Contains(n, StringComparison.OrdinalIgnoreCase) ?? false)))
            return UploadKind.Spreadsheet;
        return UploadKind.Document;
    }

    public static long MaxBytes(UploadKind kind) => kind switch
    {
        UploadKind.Image => MaxImageBytes,
        UploadKind.Spreadsheet => MaxSpreadsheetBytes,
        _ => MaxDocumentBytes
    };

    /// <summary>The content type the server stores and serves for a file name (by extension).</summary>
    public static string ContentTypeFor(string? fileName) =>
        Types.TryGetValue(Path.GetExtension(fileName ?? string.Empty), out var type) ? type.ContentType : "application/octet-stream";

    public static ErrorOr<Success> Check(IFormFile file, UploadKind kind)
    {
        var name = Path.GetFileName(file.FileName ?? string.Empty);
        var max = MaxBytes(kind);
        if (file.Length > max)
            return Error.Custom(PayloadTooLargeType, "File.TooLarge",
                $"'{name}' is {file.Length / 1024 / 1024.0:0.#} MB; the limit is {max / 1024 / 1024} MB.");
        if (file.Length == 0)
            return Error.Validation("File.Empty", $"'{name}' is empty.");

        var extension = Path.GetExtension(name);
        if (!Types.TryGetValue(extension, out var type) || !type.Kinds.Contains(kind))
            return Error.Custom(BadFileType, "File.TypeNotAllowed",
                $"'{name}': this file type is not allowed. Allowed: {string.Join(", ", Allowed(kind))}.");

        var head = new byte[16];
        int read;
        using (var stream = file.OpenReadStream())
            read = stream.Read(head, 0, head.Length);
        if (!type.Matches(head[..read]))
            return Error.Custom(BadFileType, "File.ContentMismatch",
                $"'{name}' is not a real {extension.ToLowerInvariant()} file. Allowed: {string.Join(", ", Allowed(kind))}.");

        return Result.Success;
    }

    public static IEnumerable<string> Allowed(UploadKind kind) =>
        Types.Where(t => t.Value.Kinds.Contains(kind)).Select(t => t.Key);

    private static bool StartsWith(byte[] data, byte[] prefix) => At(data, 0, prefix);

    private static bool At(byte[] data, int offset, byte[] expected) =>
        data.Length >= offset + expected.Length && data.AsSpan(offset, expected.Length).SequenceEqual(expected);

    private static bool IsHeif(byte[] b) =>
        At(b, 4, "ftyp"u8.ToArray())
        && new[] { "heic", "heix", "hevc", "mif1", "msf1", "heif" }.Any(brand => At(b, 8, System.Text.Encoding.ASCII.GetBytes(brand)));

    /// <summary>A CSV has no signature: refuse anything with NUL bytes (binaries).</summary>
    private static bool IsText(byte[] b) => !b.Contains((byte)0);
}
