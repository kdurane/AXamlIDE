using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AXamlIDE.Services.Documents;

/// <summary>An encoding the user can pick (the "Reopen with Encoding" / "Save with Encoding" list).</summary>
public sealed record EncodingChoice(string Name, Encoding Encoding);

/// <summary>
/// Reading and writing files in the encoding they're in:
///  - a byte order mark says which (UTF-8, UTF-16, UTF-32), and is written back;
///  - with none, the file is UTF-8 if it's valid UTF-8 (an ASCII file is too);
///  - otherwise it's an old Windows ("ANSI") file, read as Windows-1252, so a "—" saved by Visual Studio on Windows
///    stays a "—". Reading such a file as UTF-8 shows "�" and saving it writes "�" over the original character.
/// </summary>
public static class FileEncodings
{
    // Windows-125x, ISO-8859-x...: first, as field initializers run in order and before a static constructor.
    private static readonly bool CodePagesRegistered = RegisterCodePages();

    // Without a static constructor .NET may put the field initializers off until a field is read, and opening a
    // Windows-1252 file before that failed: its code page wasn't registered yet. With one, they run before any method.
    static FileEncodings()
    {
    }

    private static bool RegisterCodePages()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    }

    public static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    public static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>What a file with no byte order mark that isn't UTF-8 is read as: Windows' Western code page.</summary>
    public static Encoding Ansi => Encoding.GetEncoding(1252);

    /// <summary>The encodings offered, most used first.</summary>
    public static IReadOnlyList<EncodingChoice> Choices { get; } =
    [
        new("UTF-8", Utf8),
        new("UTF-8 with BOM", Utf8WithBom),
        new("UTF-16 LE", new UnicodeEncoding(bigEndian: false, byteOrderMark: true)),
        new("UTF-16 BE", new UnicodeEncoding(bigEndian: true, byteOrderMark: true)),
        new("Western (Windows 1252)", Encoding.GetEncoding(1252)),
        new("Western (ISO 8859-1)", Encoding.GetEncoding(28591)),
        new("Central European (Windows 1250)", Encoding.GetEncoding(1250)),
        new("Cyrillic (Windows 1251)", Encoding.GetEncoding(1251)),
        new("Greek (Windows 1253)", Encoding.GetEncoding(1253)),
        new("Turkish (Windows 1254)", Encoding.GetEncoding(1254)),
        new("Baltic (Windows 1257)", Encoding.GetEncoding(1257)),
        new("Western (DOS 850)", Encoding.GetEncoding(850)),
        new("DOS (437)", Encoding.GetEncoding(437)),
        new("Japanese (Shift JIS)", Encoding.GetEncoding(932)),
        new("Simplified Chinese (GBK)", Encoding.GetEncoding(936)),
        new("Korean (EUC-KR)", Encoding.GetEncoding(51949)),
        new("Traditional Chinese (Big5)", Encoding.GetEncoding(950)),
    ];

    /// <summary>"UTF-8", "UTF-8 with BOM", "Western (Windows 1252)"...: the status bar's name for it.</summary>
    public static string Name(Encoding encoding) => encoding switch
    {
        UTF8Encoding => encoding.GetPreamble().Length > 0 ? "UTF-8 with BOM" : "UTF-8",
        UnicodeEncoding => encoding.CodePage == 1201 ? "UTF-16 BE" : "UTF-16 LE",
        UTF32Encoding => encoding.CodePage == 12001 ? "UTF-32 BE" : "UTF-32 LE",
        _ => Choices.FirstOrDefault(choice => choice.Encoding.CodePage == encoding.CodePage)?.Name ?? encoding.WebName.ToUpperInvariant()
    };

    /// <summary>A file's text and the encoding it's in (see the class summary for how that's decided).</summary>
    public static (string Text, Encoding Encoding) Read(byte[] bytes)
    {
        if (FromByteOrderMark(bytes) is { } marked)
            return (Decode(bytes, marked), marked);
        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return (strict.GetString(bytes), Utf8);
        }
        catch (DecoderFallbackException)
        {
            return (Ansi.GetString(bytes), Ansi);
        }
    }

    /// <summary>The bytes as text in <paramref name="encoding"/> (Reopen with Encoding), without its byte order mark.</summary>
    public static string Decode(byte[] bytes, Encoding encoding)
    {
        var mark = encoding.GetPreamble();
        var skip = mark.Length > 0 && bytes.AsSpan().StartsWith(mark) ? mark.Length : 0;
        return encoding.GetString(bytes, skip, bytes.Length - skip);
    }

    /// <summary>
    /// The characters of <paramref name="text"/> that <paramref name="encoding"/> can't hold (they'd be saved as "?"),
    /// each once, in order: empty when it all fits.
    /// </summary>
    public static IReadOnlyList<string> Unrepresentable(string text, Encoding encoding)
    {
        if (encoding is UTF8Encoding or UnicodeEncoding or UTF32Encoding)
            return [];
        var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
        try
        {
            strict.GetByteCount(text);
            return [];   // all of it fits: the usual case, checked in one go
        }
        catch (EncoderFallbackException)
        {
        }

        var missing = new List<string>();
        var index = 0;
        while (index < text.Length)
        {
            var length = char.IsSurrogatePair(text, index) ? 2 : 1;
            var character = text.Substring(index, length);
            index += length;
            if (missing.Contains(character))
                continue;
            try
            {
                strict.GetByteCount(character);
            }
            catch (EncoderFallbackException)
            {
                missing.Add(character);
            }
        }
        return missing;
    }

    private static Encoding? FromByteOrderMark(byte[] bytes) => bytes switch
    {
        [0xEF, 0xBB, 0xBF, ..] => Utf8WithBom,
        [0xFF, 0xFE, 0x00, 0x00, ..] => new UTF32Encoding(bigEndian: false, byteOrderMark: true),
        [0x00, 0x00, 0xFE, 0xFF, ..] => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
        [0xFF, 0xFE, ..] => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        [0xFE, 0xFF, ..] => new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
        _ => null
    };
}
