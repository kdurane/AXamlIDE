using System.Linq;
using System.Text;
using AXamlIDE.Services.Documents;
using Xunit;

namespace AXamlIDE.Tests;

public class FileEncodingsTests
{
    [Fact]
    public void Ascii_and_valid_utf8_read_as_utf8_without_bom()
    {
        var (text, encoding) = FileEncodings.Read(Encoding.UTF8.GetBytes("// paths — no images"));
        Assert.Equal("// paths — no images", text);
        Assert.Equal("UTF-8", FileEncodings.Name(encoding));
    }

    [Fact]
    public void Bom_is_detected_and_kept()
    {
        var bytes = FileEncodings.Utf8WithBom.GetPreamble().Concat(Encoding.UTF8.GetBytes("class A {}")).ToArray();
        var (text, encoding) = FileEncodings.Read(bytes);
        Assert.Equal("class A {}", text);
        Assert.Equal("UTF-8 with BOM", FileEncodings.Name(encoding));
    }

    [Fact]
    public void Windows_1252_em_dash_is_not_turned_into_a_replacement_character()
    {
        byte[] bytes = [.. Encoding.ASCII.GetBytes("constants "), 0x97, .. Encoding.ASCII.GetBytes(" Material")];
        var (text, encoding) = FileEncodings.Read(bytes);
        Assert.Equal("constants — Material", text);
        Assert.Equal("Western (Windows 1252)", FileEncodings.Name(encoding));
        Assert.Equal(bytes, encoding.GetBytes(text));   // saved back byte for byte
    }

    [Fact]
    public void Utf16_bom_is_detected()
    {
        var utf16 = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        var (text, encoding) = FileEncodings.Read([.. utf16.GetPreamble(), .. utf16.GetBytes("héllo")]);
        Assert.Equal("héllo", text);
        Assert.Equal("UTF-16 LE", FileEncodings.Name(encoding));
    }

    [Fact]
    public void Decode_skips_the_bom_of_the_chosen_encoding()
    {
        var bytes = FileEncodings.Utf8WithBom.GetPreamble().Concat(Encoding.UTF8.GetBytes("x")).ToArray();
        Assert.Equal("x", FileEncodings.Decode(bytes, FileEncodings.Utf8WithBom));
    }

    [Fact]
    public void Unrepresentable_lists_characters_the_code_page_lacks()
    {
        var windows1252 = FileEncodings.Choices.Single(c => c.Name == "Western (Windows 1252)").Encoding;
        Assert.Empty(FileEncodings.Unrepresentable("café — ok", windows1252));
        Assert.Equal(["Ж", "😀"], FileEncodings.Unrepresentable("Ж a Ж 😀", windows1252));
        Assert.Empty(FileEncodings.Unrepresentable("Ж 😀", FileEncodings.Utf8));
    }
}
