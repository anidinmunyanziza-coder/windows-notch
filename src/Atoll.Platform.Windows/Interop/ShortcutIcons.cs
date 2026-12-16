using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Icons for dock tiles: the Windows shell icon of an app, file, folder or
/// shell location, and a website's own icon fetched from the site itself.
/// </summary>
public static class ShortcutIcons
{
    private static readonly HttpClient Http = CreateClient();

    /// <summary>Shell icon for a path, "shell:AppsFolder\…" item or "::{CLSID}".</summary>
    public static BitmapSource? ShellIcon(string parsingName, int size = 96) => ShellImage(parsingName, size, thumbnail: false);

    /// <summary>The shell's picture of a file: with <paramref name="thumbnail"/>,
    /// its preview (a PDF's first page, a video frame) where Windows has one,
    /// else its icon.</summary>
    public static BitmapSource? ShellImage(string parsingName, int size, bool thumbnail)
    {
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
            // SIIGBF_BIGGERSIZEOK, plus SIIGBF_ICONONLY for just the icon.
            var flags = thumbnail ? 0x1 : 0x1 | 0x4;
            if (factory.GetImage(new SIZE { cx = size, cy = size }, flags, out hbmp) != 0 || hbmp == IntPtr.Zero) return null;
            return FromHBitmap(hbmp);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
        }
    }

    public static string ShellNameFor(DockShortcut s) => s.Kind switch
    {
        ShortcutKind.App => $@"shell:AppsFolder\{s.Target}",
        ShortcutKind.System => SystemShortcuts.Find(s.Target)?.IconSource ?? "",
        _ => s.Target,
    };

    /// <summary>
    /// The site's own icon: the page's apple-touch-icon / icon links, else
    /// /favicon.ico. Fetched straight from the site; nothing else is contacted.
    /// </summary>
    public static async Task<BitmapSource?> FetchFaviconAsync(Uri site, CancellationToken ct = default)
    {
        var root = new Uri(site.GetLeftPart(UriPartial.Authority) + "/");
        var candidates = new System.Collections.Generic.List<Uri>();
        try
        {
            using var res = await Http.GetAsync(site, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.IsSuccessStatusCode && res.Content.Headers.ContentType?.MediaType?.Contains("html") == true)
            {
                var html = await ReadCappedAsync(res, 512 * 1024, ct);
                var page = res.RequestMessage?.RequestUri ?? site;
                candidates.AddRange(IconLinks(html, page));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* page unreachable; try /favicon.ico */ }
        candidates.Add(new Uri(root, "favicon.ico"));

        foreach (var uri in candidates.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var bytes = await Http.GetByteArrayAsync(uri, ct);
                if (bytes.Length is 0 or > 2 * 1024 * 1024) continue;
                if (Decode(bytes) is { } img) return img;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* next candidate */ }
        }
        return null;
    }

    /// <summary>Icon links in a page, best first (apple-touch-icon, then the
    /// largest declared size). SVGs are skipped: WPF can't decode them.</summary>
    public static System.Collections.Generic.IEnumerable<Uri> IconLinks(string html, Uri page)
    {
        var baseHref = Regex.Match(html, @"<base[^>]+href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
        if (baseHref.Success && Uri.TryCreate(page, baseHref.Groups[1].Value, out var b)) page = b;

        var found = new System.Collections.Generic.List<(Uri Uri, int Score)>();
        foreach (Match tag in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
        {
            var t = tag.Value;
            var rel = Attr(t, "rel")?.ToLowerInvariant() ?? "";
            if (!rel.Contains("icon")) continue;
            var href = Attr(t, "href");
            if (string.IsNullOrWhiteSpace(href) || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Uri.TryCreate(page, System.Net.WebUtility.HtmlDecode(href), out var u)) continue;
            if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) continue;
            if (u.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || (Attr(t, "type") ?? "").Contains("svg")) continue;
            var size = Regex.Match(Attr(t, "sizes") ?? "", @"(\d+)x\d+");
            var px = size.Success ? int.Parse(size.Groups[1].Value) : 32;
            var score = (rel.Contains("apple-touch-icon") ? 1000 : 0) + Math.Min(px, 512);
            found.Add((u, score));
        }
        return found.OrderByDescending(f => f.Score).Select(f => f.Uri);
    }

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\b{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
    }

    /// <summary>PNG / ICO / JPEG / GIF / BMP bytes → the largest frame.</summary>
    public static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = dec.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            if (frame is null || frame.PixelWidth < 8) return null;
            BitmapSource result = frame;
            if (result.Format != PixelFormats.Pbgra32) result = new FormatConvertedBitmap(result, PixelFormats.Pbgra32, null, 0);
            result.Freeze();
            return result;
        }
        catch
        {
            return null;
        }
    }

    public static void SavePng(BitmapSource img, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var f = File.Create(path);
        enc.Save(f);
    }

    public static BitmapSource? LoadPng(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True when the icon is a full square picture (an
    /// apple-touch-icon) rather than a small glyph on transparency.</summary>
    public static bool IsFullBleed(BitmapSource img)
    {
        if (img.PixelWidth < 96) return false;
        var src = img.Format == PixelFormats.Pbgra32 || img.Format == PixelFormats.Bgra32
            ? img : new FormatConvertedBitmap(img, PixelFormats.Pbgra32, null, 0);
        var px = new byte[4];
        int w = src.PixelWidth, h = src.PixelHeight;
        foreach (var (x, y) in new[] { (w / 2, 2), (2, h / 2), (w / 2, h - 3), (w - 3, h / 2) })
        {
            src.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), px, 4, 0);
            if (px[3] < 200) return false;
        }
        return true;
    }

    private static async Task<string> ReadCappedAsync(HttpResponseMessage res, int cap, CancellationToken ct)
    {
        await using var s = await res.Content.ReadAsStreamAsync(ct);
        var buf = new byte[cap];
        int read = 0, n;
        while (read < cap && (n = await s.ReadAsync(buf.AsMemory(read, cap - read), ct)) > 0) read += n;
        return System.Text.Encoding.UTF8.GetString(buf, 0, read);
    }

    private static BitmapSource? FromHBitmap(IntPtr hbmp)
    {
        var ds = new DIBSECTION();
        if (GetObject(hbmp, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.bmBits == IntPtr.Zero || ds.bmBitsPixel != 32) return null;
        int w = ds.bmWidth, h = ds.bmHeight, stride = ds.bmWidthBytes;
        var buf = new byte[stride * h];
        Marshal.Copy(ds.bmBits, buf, 0, buf.Length);

        // Bottom-up DIB (positive height): flip rows.
        if (ds.biHeight > 0)
        {
            var row = new byte[stride];
            for (int y = 0; y < h / 2; y++)
            {
                Buffer.BlockCopy(buf, y * stride, row, 0, stride);
                Buffer.BlockCopy(buf, (h - 1 - y) * stride, buf, y * stride, stride);
                Buffer.BlockCopy(row, 0, buf, (h - 1 - y) * stride, stride);
            }
        }
        // Icons without an alpha channel come back fully transparent.
        var anyAlpha = false;
        for (int i = 3; i < buf.Length; i += 4) if (buf[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;

        var img = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, buf, stride);
        img.Freeze();
        return img;
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Atoll");
        return http;
    }

    // ── interop ────────────────────────────────────────────────────────────

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBSECTION
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
        public uint dsBitfields0, dsBitfields1, dsBitfields2;
        public IntPtr dshSection;
        public uint dsOffset;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, ref DIBSECTION ds);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
}
