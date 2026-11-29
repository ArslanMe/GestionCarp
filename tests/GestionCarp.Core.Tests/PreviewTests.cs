using System.Text;
using GestionCarp.Core.Preview;

namespace GestionCarp.Core.Tests;

public class PreviewTests
{
    [Fact]
    public void DetectsKinds()
    {
        using var t = new TempFolder();
        Assert.Equal(PreviewKind.Text, FilePreview.Detect(t.File("a.srt")));
        Assert.Equal(PreviewKind.Image, FilePreview.Detect(t.File("a.JPG")));
        Assert.Equal(PreviewKind.Video, FilePreview.Detect(t.File("a.mkv")));
        Assert.Equal(PreviewKind.Audio, FilePreview.Detect(t.File("a.mp3")));
        Assert.Equal(PreviewKind.Other, FilePreview.Detect(t.File("a.zip")));
        Assert.Equal(PreviewKind.Folder, FilePreview.Detect(t.Dir("carpeta")));
        Assert.Equal(PreviewKind.None, FilePreview.Detect(t.Combine("no-existe.txt")));
        Assert.Equal(PreviewKind.None, FilePreview.Detect(null));
    }

    [Fact]
    public void DecodesUtf8Utf16AndLatin1Subtitles()
    {
        const string text = "1\n00:00:01,000 --> 00:00:02,000\n¿Qué pasó, señor?";
        Assert.Equal(text, FilePreview.Decode(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(text, FilePreview.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray()));
        Assert.Equal(text, FilePreview.Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray()));
        Assert.Equal(text, FilePreview.Decode(Encoding.Latin1.GetBytes(text)));          // subtítulo antiguo

        // Cortado en medio de «ñ» (2 bytes en UTF-8): no se pasa a Latin-1 por eso.
        var cut = Encoding.UTF8.GetBytes("año");
        Assert.Equal("a", FilePreview.Decode(cut[..2]));
    }

    [Fact]
    public void ReadTextIsLimitedAndDetailsDescribeTheFile()
    {
        using var t = new TempFolder();
        var file = t.File("largo.txt", string.Concat(Enumerable.Repeat("línea\r\n", 5000)));
        string text = FilePreview.ReadText(file, maxChars: 100);
        Assert.EndsWith("…", text);
        Assert.DoesNotContain("\r", text);
        Assert.True(text.Length <= 102);

        var details = FilePreview.Details(file);
        Assert.Contains(details, d => d.Value.Contains("TXT"));
        Assert.True(details.Count >= 4);
        t.File("carpeta/x.txt");
        Assert.True(FilePreview.Details(t.Combine("carpeta")).Count >= 3);
        Assert.Equal("1:02:03", FilePreview.FormatDuration(new TimeSpan(1, 2, 3)));
        Assert.Equal("4:05", FilePreview.FormatDuration(new TimeSpan(0, 4, 5)));
    }
}
