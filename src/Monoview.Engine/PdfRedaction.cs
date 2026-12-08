using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Monoview.Engine;

/// <summary>An area to remove from a page, in the page coordinates text and shapes use.</summary>
public readonly record struct RedactionMark(int PageIndex, NormRect Area);

/// <summary>
/// Redaction. The copy is a new PDF of one picture per page, with the marked pixels black, so nothing in the source
/// file can carry over: not its text, images, drawings, annotations, form values, outline, metadata or old revisions.
/// Editing the source in place is not safe with PDFium: it does not save changes inside form XObjects, cannot rewrite
/// part of a line of text, and copied pages can take along resources they never draw.
/// </summary>
public sealed partial class PdfDocument
{
    private const double RedactionDpi = 200;
    private const double RedactionMaxSide = 10_000; // pixels; keeps a poster-sized page within memory
    private const int FormTypeDynamicXfa = 2;       // FORMTYPE_XFA_FULL
    private const int ImagePageObject = 3;          // FPDF_PAGEOBJ_IMAGE

    /// <summary>
    /// Writes a redacted copy of the document, unsaved changes included, to <paramref name="path"/>. This document
    /// does not change. The copy is read back and checked before it takes that name; when anything fails, this throws
    /// and writes nothing at <paramref name="path"/>.
    /// </summary>
    public Task SaveRedactedCopyAsync(IReadOnlyList<RedactionMark> marks, string path)
    {
        var areas = marks.ToArray(); // the caller may change its list while this waits
        return PdfiumThread.Run(() =>
        {
            if (areas.Length == 0) throw new PdfException("There is nothing marked to redact.");
            if (areas.Any(m => m.PageIndex < 0 || m.PageIndex >= PageCount || !(m.Area.Right > m.Area.Left && m.Area.Bottom > m.Area.Top)))
                throw new PdfException("A mark is not on a page of this document.");
            path = System.IO.Path.GetFullPath(path);
            if (string.Equals(path, System.IO.Path.GetFullPath(Path), StringComparison.OrdinalIgnoreCase))
                throw new PdfException("A redacted copy needs its own name. It can't replace the original.");
            if (FPDF_GetFormType(Doc.__Instance) == FormTypeDynamicXfa)
                throw new PdfException("This is a dynamic (XFA) form, which Monoview can't draw correctly, so it can't redact it.");
            CommitFormFocus();

            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                var pages = new List<(int Width, int Height)>();
                using (var file = File.Create(temp))
                    WritePictures(file, areas, pages);
                CheckRedactedCopy(temp, areas, pages);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp); // does nothing once the copy has its name
            }
        });
    }

    /// <summary>A page as the user sees it, form values included, with the marked pixels black. BGRA.</summary>
    private byte[] DrawRedactedPage(int index, IReadOnlyList<RedactionMark> areas, out int width, out int height)
    {
        var size = _pageSizes[index];
        double scale = Math.Min(RedactionDpi / 72, RedactionMaxSide / Math.Max(size.Width, size.Height));
        width = Math.Max(1, (int)Math.Round(size.Width * scale));
        height = Math.Max(1, (int)Math.Round(size.Height * scale));
        var page = GetPage(index);
        if (_form != IntPtr.Zero) FPDF_SetFormFieldHighlightAlpha(_form, 0); // the field tint is not part of the page
        byte[] pixels;
        try
        {
            pixels = RenderPixels(page, new PixelRect(0, 0, width, height), width, height, 0, [], textFlags: 0);
        }
        finally
        {
            if (_form != IntPtr.Zero) FPDF_SetFormFieldHighlightAlpha(_form, FormHighlightAlpha);
        }
        foreach (var area in areas.Where(m => m.PageIndex == index))
        {
            var r = ToPixels(area.Area, width, height);
            for (int y = r.Y; y < r.Y + r.Height; y++)
                for (int x = r.X; x < r.X + r.Width; x++)
                {
                    int i = (y * width + x) * 4;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
                }
        }
        return pixels;
    }

    /// <summary>The pixels a mark covers, rounded outward.</summary>
    private static PixelRect ToPixels(NormRect area, int width, int height)
    {
        int left = Math.Clamp((int)Math.Floor(area.Left * (double)width), 0, width);
        int top = Math.Clamp((int)Math.Floor(area.Top * (double)height), 0, height);
        int right = Math.Clamp((int)Math.Ceiling(area.Right * (double)width), 0, width);
        int bottom = Math.Clamp((int)Math.Ceiling(area.Bottom * (double)height), 0, height);
        return new PixelRect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// A PDF holding only the page pictures. We write it ourselves, one page at a time, so memory stays flat and the
    /// file holds exactly these objects: 1 the catalog, 2 the page tree, then a page, its content and its picture.
    /// </summary>
    private void WritePictures(Stream file, IReadOnlyList<RedactionMark> areas, List<(int, int)> pages)
    {
        var offsets = new SortedDictionary<int, long>();
        void Write(string s) => file.Write(Encoding.ASCII.GetBytes(s));
        void Object(int id, string dictionary, byte[]? stream = null)
        {
            offsets[id] = file.Position;
            Write($"{id} 0 obj\n{dictionary}\n");
            if (stream is not null)
            {
                Write("stream\n");
                file.Write(stream);
                Write("\nendstream\n");
            }
            Write("endobj\n");
        }

        Write("%PDF-1.7\n");
        file.Write([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']); // marks the file as binary
        Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Object(2, $"<< /Type /Pages /Count {PageCount} /Kids [{string.Join(" ", Enumerable.Range(0, PageCount).Select(i => $"{3 + 3 * i} 0 R"))}] >>");
        for (int i = 0; i < PageCount; i++)
        {
            var bgra = DrawRedactedPage(i, areas, out int width, out int height);
            pages.Add((width, height));
            var rgb = new byte[width * height * 3];
            for (int from = 0, to = 0; to < rgb.Length; from += 4, to += 3)
                (rgb[to], rgb[to + 1], rgb[to + 2]) = (bgra[from + 2], bgra[from + 1], bgra[from]);
            var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
                zip.Write(rgb);

            var size = _pageSizes[i];
            string w = Invariant($"{size.Width:0.###}"), h = Invariant($"{size.Height:0.###}");
            int page = 3 + 3 * i;
            Object(page, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Contents {page + 1} 0 R /Resources << /XObject << /P {page + 2} 0 R >> >> >>");
            byte[] content = Encoding.ASCII.GetBytes($"q {w} 0 0 {h} 0 0 cm /P Do Q");
            Object(page + 1, $"<< /Length {content.Length} >>", content);
            Object(page + 2, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {packed.Length} >>", packed.ToArray());
        }

        long xref = file.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets.Values)
            Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }

    /// <summary>
    /// Reads the finished copy back: every page must be one picture, with no annotations, and every marked pixel in
    /// that picture must be black.
    /// </summary>
    private static void CheckRedactedCopy(string path, IReadOnlyList<RedactionMark> areas, IReadOnlyList<(int Width, int Height)> pages)
    {
        static PdfException Failed(string what) => new($"The redacted copy did not pass its check ({what}), so it was not saved.");
        var doc = PDFiumCore.fpdfview.FPDF_LoadDocument(path, null);
        if (IsNull(doc)) throw Failed("it does not open");
        try
        {
            if (PDFiumCore.fpdfview.FPDF_GetPageCount(doc) != pages.Count) throw Failed("a page is missing");
            for (int i = 0; i < pages.Count; i++)
            {
                var page = PDFiumCore.fpdfview.FPDF_LoadPage(doc, i);
                if (IsNull(page)) throw Failed($"page {i + 1} does not load");
                IntPtr bitmap = IntPtr.Zero;
                try
                {
                    if (FPDFPage_CountObjects(page.__Instance) != 1 || FPDFPage_GetAnnotCount(page.__Instance) != 0)
                        throw Failed($"page {i + 1} holds more than a picture");
                    IntPtr image = FPDFPage_GetObject(page.__Instance, 0);
                    if (FPDFPageObj_GetType(image) != ImagePageObject) throw Failed($"page {i + 1} is not a picture");
                    bitmap = FPDFImageObj_GetBitmap(image);
                    var (width, height) = pages[i];
                    if (bitmap == IntPtr.Zero || FPDFBitmap_GetWidth(bitmap) != width || FPDFBitmap_GetHeight(bitmap) != height)
                        throw Failed($"page {i + 1}'s picture can't be read");
                    int stride = FPDFBitmap_GetStride(bitmap), step = stride / width;
                    if (step < 3) throw Failed($"page {i + 1}'s picture has the wrong format");
                    var row = new byte[stride];
                    foreach (var area in areas.Where(m => m.PageIndex == i))
                    {
                        var r = ToPixels(area.Area, width, height);
                        for (int y = r.Y; y < r.Y + r.Height; y++)
                        {
                            Marshal.Copy(FPDFBitmap_GetBuffer(bitmap) + y * stride, row, 0, stride);
                            for (int x = r.X; x < r.X + r.Width; x++)
                                if ((row[x * step] | row[x * step + 1] | row[x * step + 2]) != 0)
                                    throw Failed($"a marked area on page {i + 1} is not black");
                        }
                    }
                }
                finally
                {
                    if (bitmap != IntPtr.Zero) FPDFBitmap_Destroy(bitmap);
                    PDFiumCore.fpdfview.FPDF_ClosePage(page);
                }
            }
        }
        finally
        {
            PDFiumCore.fpdfview.FPDF_CloseDocument(doc);
        }
    }

    [DllImport("pdfium")] private static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport("pdfium")] private static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport("pdfium")] private static extern int FPDFPageObj_GetType(IntPtr obj);
    [DllImport("pdfium")] private static extern IntPtr FPDFImageObj_GetBitmap(IntPtr image);
    [DllImport("pdfium")] private static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport("pdfium")] private static extern int FPDFBitmap_GetWidth(IntPtr bitmap);
    [DllImport("pdfium")] private static extern int FPDFBitmap_GetHeight(IntPtr bitmap);
    [DllImport("pdfium")] private static extern int FPDFBitmap_GetStride(IntPtr bitmap);
}
