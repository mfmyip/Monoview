using System.IO.Compression;
using System.Text;

namespace Monoview.Engine.Tests;

public sealed class RedactionTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("monoview-redaction-").FullName;

    private readonly List<PdfDocument> _open = new();

    private async Task<PdfDocument> Open(string path)
    {
        var doc = await PdfDocument.OpenAsync(path);
        _open.Add(doc);
        return doc;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // PDFium holds each file open until its document has closed.
    public async Task DisposeAsync()
    {
        foreach (var doc in _open) await doc.CloseAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private string In(string name) => Path.Combine(_folder, name);

    // Every place a copy of a page's content can hide. Each marker is unique and none contains another.
    private static readonly string[] Secrets =
    [
        "ZZPAGETEXT", "ZZFORMXOBJECT", "ZZINVISIBLEOCR", "ZZNOTE", "ZZFIELDVALUE", "ZZOUTLINE", "ZZINFOTITLE", "ZZXMP",
        "ZZACTUALTEXT", "ZZALTTEXT", "ZZTHUMBNAIL", "ZZPRIVATEDATA", "ZZATTACHMENT", "ZZNAMEDDEST", "ZZORPHAN",
        "ZZOLDREVISION", "ZZIMAGEBYTES", "ZZUNUSEDIMAGE", "ZZPAGETWO",
    ];

    // Page 1 of the source is 200 x 200 points. In its coordinates (top-left origin, 0 to 1):
    private static readonly NormRect Everything = new(0, 0, 1, 1);
    private static readonly NormRect ImageArea = new(0.1f, 0.5f, 0.4f, 0.8f);  // a red picture
    private static readonly NormRect PathArea = new(0.6f, 0.5f, 0.9f, 0.8f);   // a blue vector square

    private string WriteSource(string name, string catalogExtra = "")
    {
        static string Stream(string content, string dictionary = "") =>
            $"<< {dictionary} /Length {content.Length} >>\nstream\n{content}\nendstream";
        static string Image(string marker, int width) =>
            Stream(marker, $"/Type /XObject /Subtype /Image /Width {width} /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8");

        var objects = new SortedDictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R /Outlines 3 0 R /Metadata 30 0 R /StructTreeRoot 50 0 R /MarkInfo << /Marked true >> " +
                  $"/Names << /Dests << /Names [(ZZNAMEDDEST) [10 0 R /Fit]] >> /EmbeddedFiles << /Names [(a.txt) 60 0 R] >> >> /AcroForm << /Fields [40 0 R] /DR << /Font << /F1 4 0 R >> >> >> {catalogExtra} >>",
            [2] = "<< /Type /Pages /Kids [10 0 R 11 0 R] /Count 2 /Resources 6 0 R >>",
            [3] = "<< /Type /Outlines /First 5 0 R /Last 5 0 R /Count 1 >>",
            [4] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            [5] = "<< /Title (ZZOUTLINE) /Parent 3 0 R /Dest [10 0 R /Fit] >>",
            // Shared by both pages, so a copied page would take along the unused picture.
            [6] = "<< /Font << /F1 4 0 R >> /XObject << /Fm 21 0 R /Red 22 0 R /Marker 23 0 R /Unused 24 0 R >> >>",
            [8] = "<< /Title (ZZINFOTITLE) >>",
            [10] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Thumb 31 0 R /PieceInfo << /App << /Private (ZZPRIVATEDATA) >> >> /StructParents 0 /Annots [13 0 R 40 0 R] /Contents 20 0 R >>",
            [11] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 25 0 R >>",
            [13] = "<< /Type /Annot /Subtype /Text /Rect [150 150 170 170] /Contents (ZZNOTE) >>",
            [20] = Stream(
                "/P << /MCID 0 /ActualText (ZZACTUALTEXT) >> BDC BT /F1 10 Tf 20 180 Td (ZZPAGETEXT) Tj ET EMC\n" +
                "BT /F1 10 Tf 3 Tr 20 120 Td (ZZINVISIBLEOCR) Tj 0 Tr ET\n" +
                "q /Fm Do Q\n" +
                "q 60 0 0 60 20 40 cm /Red Do Q\n" +
                "q 1 0 0 1 20 20 cm /Marker Do Q\n" +
                "0 0 1 rg 120 40 60 60 re f"),
            [21] = Stream("BT /F1 10 Tf 20 160 Td (ZZFORMXOBJECT) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >>"),
            [22] = Stream("FF0000>", "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode"),
            [23] = Image("ZZIMAGEBYTES", 12),
            [24] = Image("ZZUNUSEDIMAGE", 13),
            [25] = Stream("BT /F1 10 Tf 20 180 Td (ZZPAGETWO) Tj ET"),
            [30] = Stream("<x:xmpmeta>ZZXMP</x:xmpmeta>", "/Type /Metadata /Subtype /XML"),
            [31] = Stream("ZZTHUMBNAIL", "/Width 11 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"),
            [33] = "(ZZORPHAN)",
            [34] = "(ZZOLDREVISION)",
            [40] = "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (ZZFIELDVALUE) /Rect [20 130 180 150] /P 10 0 R /DA (/F1 10 Tf 0 g) >>",
            [50] = "<< /Type /StructTreeRoot /K 51 0 R >>",
            [51] = "<< /Type /StructElem /S /P /P 50 0 R /Pg 10 0 R /K 0 /Alt (ZZALTTEXT) >>",
            [60] = "<< /Type /Filespec /F (a.txt) /EF << /F 61 0 R >> >>",
            [61] = Stream("ZZATTACHMENT"),
        };

        string path = In(name);
        using var file = File.Create(path);
        void Write(string s) => file.Write(Encoding.Latin1.GetBytes(s));
        var offsets = new Dictionary<int, long>();
        Write("%PDF-1.7\n");
        foreach (var (id, body) in objects)
        {
            offsets[id] = file.Position;
            Write($"{id} 0 obj\n{body}\nendobj\n");
        }
        int size = objects.Keys.Max() + 1;
        long xref = file.Position;
        Write($"xref\n0 {size}\n0000000000 65535 f \n");
        for (int id = 1; id < size; id++)
            Write(offsets.TryGetValue(id, out long at) ? $"{at:D10} 00000 n \n" : "0000000000 65535 f \n");
        Write($"trailer\n<< /Size {size} /Root 1 0 R /Info 8 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        // An incremental update that replaces object 34; the old text stays in the file's bytes.
        long updated = file.Position;
        Write("34 0 obj\n(new)\nendobj\n");
        long second = file.Position;
        Write($"xref\n34 1\n{updated:D10} 00000 n \ntrailer\n<< /Size {size} /Root 1 0 R /Info 8 0 R /Prev {xref} >>\nstartxref\n{second}\n%%EOF\n");
        return path;
    }

    /// <summary>The file's bytes, plus every stream in it that inflates.</summary>
    private static List<byte[]> AllBytes(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        var all = new List<byte[]> { data };
        all.AddRange(Streams(data).Select(s => Inflate(s.Data)).OfType<byte[]>());
        return all;
    }

    private static IEnumerable<(string Dictionary, byte[] Data)> Streams(byte[] data)
    {
        string text = Encoding.Latin1.GetString(data);
        for (int at = text.IndexOf(">>\nstream\n", StringComparison.Ordinal); at >= 0; at = text.IndexOf(">>\nstream\n", at + 1, StringComparison.Ordinal))
        {
            int start = at + ">>\nstream\n".Length, end = text.IndexOf("endstream", start, StringComparison.Ordinal);
            int from = text.LastIndexOf(" obj\n", at, StringComparison.Ordinal);
            yield return (text[from..at], data[start..(end - 1)]);
        }
    }

    private static byte[]? Inflate(byte[] data)
    {
        try
        {
            using var zip = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            var plain = new MemoryStream();
            zip.CopyTo(plain);
            return plain.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The markers found as plain text, as UTF-16, or as the hex PDF strings use.</summary>
    private static List<string> Found(string path)
    {
        var texts = AllBytes(path).Select(b => Encoding.Latin1.GetString(b)).ToList();
        return Secrets.Where(secret =>
        {
            string[] forms =
            [
                secret,
                Encoding.Latin1.GetString(Encoding.BigEndianUnicode.GetBytes(secret)),
                Encoding.Latin1.GetString(Encoding.Unicode.GetBytes(secret)),
                Convert.ToHexString(Encoding.ASCII.GetBytes(secret)),
                Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(secret)),
            ];
            return texts.Any(t => forms.Any(f => t.Contains(f, StringComparison.OrdinalIgnoreCase)));
        }).ToList();
    }

    /// <summary>The picture of each page, read straight from the file's image streams as RGB.</summary>
    private static List<(int Width, int Height, byte[] Rgb)> Pictures(string path) =>
        Streams(File.ReadAllBytes(path)).Where(s => s.Dictionary.Contains("/Subtype /Image")).Select(s =>
        {
            int Number(string key) => int.Parse(s.Dictionary.Split(key + " ")[1].Split(' ')[0]);
            return (Number("/Width"), Number("/Height"), Inflate(s.Data)!);
        }).ToList();

    private static IEnumerable<(int R, int G, int B)> PixelsIn((int Width, int Height, byte[] Rgb) picture, NormRect area, int inset = 0)
    {
        for (int y = (int)(area.Top * picture.Height) + inset; y < (int)(area.Bottom * picture.Height) - inset; y++)
            for (int x = (int)(area.Left * picture.Width) + inset; x < (int)(area.Right * picture.Width) - inset; x++)
            {
                int i = (y * picture.Width + x) * 3;
                yield return (picture.Rgb[i], picture.Rgb[i + 1], picture.Rgb[i + 2]);
            }
    }

    private static bool IsBlack((int R, int G, int B) p) => p == (0, 0, 0);
    private static bool IsRed((int R, int G, int B) p) => p.R > 200 && p.G < 60 && p.B < 60;
    private static bool IsBlue((int R, int G, int B) p) => p.B > 200 && p.R < 60 && p.G < 60;

    [Fact]
    public async Task Nothing_from_the_source_survives_in_the_copy()
    {
        string source = WriteSource("source.pdf"), target = In("redacted.pdf");
        // Guards against a test that passes because the markers were never there.
        Assert.Equal(Secrets, Found(source));
        var doc = await Open(source);
        Assert.Contains("ZZFORMXOBJECT", (await doc.GetTextAsync(0)).Text);
        await doc.SaveRedactedCopyAsync([new(0, Everything)], target);

        Assert.Empty(Found(target));
        var copy = await Open(target);
        Assert.Equal(2, copy.PageCount);
        for (int i = 0; i < copy.PageCount; i++)
        {
            Assert.Equal("", (await copy.GetTextAsync(i)).Text);
            Assert.Empty(await copy.GetShapesAsync(i));
            Assert.Empty(await copy.GetMarkupsAsync(i));
            Assert.Empty(await copy.GetFormFieldsAsync(i));
        }
        Assert.Empty(await copy.GetOutlineAsync());
        Assert.False(copy.HasForm);
        var properties = await copy.GetPropertiesAsync();
        Assert.Null(properties.Title);
        Assert.Equal(new PageSize(200, 200), properties.FirstPageSize);
        var pictures = Pictures(target);
        Assert.Equal(2, pictures.Count);
        Assert.All(PixelsIn(pictures[0], Everything), p => Assert.True(IsBlack(p)));
    }

    [Fact]
    public async Task Only_the_marked_pixels_turn_black()
    {
        string target = In("redacted.pdf");
        await (await Open(WriteSource("source.pdf"))).SaveRedactedCopyAsync([new(0, ImageArea)], target);

        var page = Pictures(target)[0];
        Assert.Equal((556, 556), (page.Width, page.Height)); // 200 points at 200 DPI
        Assert.All(PixelsIn(page, ImageArea), p => Assert.True(IsBlack(p)));
        Assert.DoesNotContain(PixelsIn(page, Everything), IsRed);
        Assert.All(PixelsIn(page, PathArea, inset: 2), p => Assert.True(IsBlue(p)));
    }

    [Fact]
    public async Task A_vector_drawing_under_a_mark_is_gone()
    {
        string target = In("redacted.pdf");
        await (await Open(WriteSource("source.pdf"))).SaveRedactedCopyAsync([new(0, PathArea)], target);

        var page = Pictures(target)[0];
        Assert.DoesNotContain(PixelsIn(page, Everything), IsBlue);
        Assert.Contains(PixelsIn(page, ImageArea), IsRed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // a page turned by /Rotate 90
    public async Task Marks_made_from_selected_text_cover_every_letter(int page)
    {
        string target = In("redacted.pdf");
        var doc = await Open(SamplePdf.Path);
        var text = await doc.GetTextAsync(page);
        var marks = text.GetRedactionRects(0, text.Length, doc.PageSizes[page]).Select(r => new RedactionMark(page, r)).ToList();
        await doc.SaveRedactedCopyAsync(marks, target);

        // The page held only text, so any grey left in the copy is part of a letter that showed past its mark.
        // PDFium draws a faint frame around links, which is not content: ignore near-white.
        var picture = Pictures(target)[page];
        Assert.Contains(PixelsIn(picture, Everything), IsBlack);
        Assert.DoesNotContain(PixelsIn(picture, Everything), p => !IsBlack(p) && p.R < 200 && p.G < 200 && p.B < 200);
    }

    [Fact]
    public async Task Edits_and_form_values_not_yet_saved_are_in_the_picture_and_not_in_the_text()
    {
        string source = In("form.pdf"), target = In("redacted.pdf");
        FormPdf.Write(source);
        var doc = await Open(source);
        var field = (await doc.GetFormFieldsAsync(0)).First(f => f.Kind == FormFieldKind.Text);
        await doc.FormPointerAsync(0, FormPointer.Down, (field.Rect.Left + field.Rect.Right) / 2, (field.Rect.Top + field.Rect.Bottom) / 2);
        await doc.FormPointerAsync(0, FormPointer.Up, (field.Rect.Left + field.Rect.Right) / 2, (field.Rect.Top + field.Rect.Bottom) / 2);
        await doc.FormReplaceSelectionAsync("ZZFIELDVALUE");
        await doc.AddNoteAsync(0, 0.9, 0.9, "ZZNOTE", new MarkupColor(255, 210, 0));
        await doc.SaveRedactedCopyAsync([new(0, new NormRect(0.9f, 0.9f, 1, 1))], target);

        Assert.Contains("ZZFIELDVALUE", (await doc.GetFormFieldsAsync(0)).First(f => f.Kind == FormFieldKind.Text).Value);
        var area = Pictures(target)[0];
        Assert.Contains(PixelsIn(area, field.Rect, inset: 3), p => p.R < 100 && p.G < 100 && p.B < 100);
        Assert.Empty(Found(target));
    }

    [Fact]
    public async Task The_source_file_and_document_are_unchanged()
    {
        string source = WriteSource("source.pdf");
        byte[] before = File.ReadAllBytes(source);
        var doc = await Open(source);
        await doc.SaveRedactedCopyAsync([new(0, Everything)], In("redacted.pdf"));

        Assert.Equal(before, File.ReadAllBytes(source));
        Assert.False(doc.IsModified);
        Assert.Contains("ZZFORMXOBJECT", (await doc.GetTextAsync(0)).Text);
        Assert.Equal(["redacted.pdf", "source.pdf"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Refuses_to_replace_the_original()
    {
        string source = WriteSource("source.pdf");
        byte[] before = File.ReadAllBytes(source);
        var doc = await Open(source);
        await Assert.ThrowsAsync<PdfException>(() => doc.SaveRedactedCopyAsync([new(0, Everything)], source.ToUpperInvariant()));
        Assert.Equal(before, File.ReadAllBytes(source));
    }

    [Theory]
    [InlineData(-1, 0f, 1f)]
    [InlineData(2, 0f, 1f)]  // no such page
    [InlineData(0, 0.5f, 0.5f)] // no area
    [InlineData(0, float.NaN, 1f)]
    public async Task Refuses_a_mark_it_cannot_apply(int page, float left, float right)
    {
        var doc = await Open(WriteSource("source.pdf"));
        await Assert.ThrowsAsync<PdfException>(() =>
            doc.SaveRedactedCopyAsync([new(0, Everything), new(page, new NormRect(left, 0, right, 1))], In("redacted.pdf")));
        Assert.False(File.Exists(In("redacted.pdf")));
    }

    [Fact]
    public async Task Refuses_when_nothing_is_marked()
    {
        var doc = await Open(WriteSource("source.pdf"));
        await Assert.ThrowsAsync<PdfException>(() => doc.SaveRedactedCopyAsync([], In("redacted.pdf")));
        Assert.False(File.Exists(In("redacted.pdf")));
    }

    [Fact]
    public async Task Refuses_a_dynamic_XFA_form()
    {
        string source = WriteSource("xfa.pdf", "/NeedsRendering true");
        // PDFium reports a dynamic form from the XFA entry in the form dictionary.
        string text = File.ReadAllText(source, Encoding.Latin1).Replace("/AcroForm << /Fields", "/AcroForm << /XFA [] /Fields");
        File.WriteAllText(source, text, Encoding.Latin1);
        var doc = await Open(source);
        var error = await Assert.ThrowsAsync<PdfException>(() => doc.SaveRedactedCopyAsync([new(0, Everything)], In("redacted.pdf")));
        Assert.Contains("XFA", error.Message);
        Assert.False(File.Exists(In("redacted.pdf")));
    }

    [Fact]
    public async Task A_failed_write_leaves_no_file_behind()
    {
        string target = In("redacted.pdf");
        File.WriteAllText(target, "keep me");
        var doc = await Open(WriteSource("source.pdf"));
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAnyAsync<Exception>(() => doc.SaveRedactedCopyAsync([new(0, Everything)], target));

        Assert.Equal("keep me", File.ReadAllText(target));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }
}
