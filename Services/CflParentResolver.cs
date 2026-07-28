using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using SevenZip.Compression.LZMA;

namespace IMVUpIDResolver.Services;

/// <summary>
/// Resolves derivation parent for hidden products from CDN package metadata only.
/// Downloads CFL into memory, reads index.xml <c>__DATAIMPORT product://PID/</c>, discards bytes.
/// Nothing is written to disk.
/// </summary>
public sealed class CflParentResolver
{
    private static readonly Regex DataImportRegex = new(
        @"<__DATAIMPORT>\s*product://(\d+)/[^<]*</__DATAIMPORT>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ProductUriRegex = new(
        @"product://(\d+)/",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;

    public CflParentResolver(HttpClient http) => _http = http;

    public async Task<(string? ParentPid, string? Error)> TryGetParentFromPackageAsync(
        string productId,
        CancellationToken ct)
    {
        try
        {
            var cfl = await DownloadLatestCflAsync(productId, ct).ConfigureAwait(false);
            if (cfl == null || cfl.Length < 16)
                return (null, "No package on CDN");

            var indexXml = TryExtractIndexXml(cfl);
            if (string.IsNullOrEmpty(indexXml))
            {
                // Last-ditch: scan decompressed entry payloads for product://
                var parent = ScanAllEntriesForDataImport(cfl, productId);
                return parent != null
                    ? (parent, null)
                    : (null, "index.xml / DATAIMPORT not found");
            }

            var fromImport = DataImportRegex.Match(indexXml);
            if (fromImport.Success)
            {
                var parent = fromImport.Groups[1].Value;
                if (parent != productId)
                    return (parent, null);
            }

            foreach (Match hit in ProductUriRegex.Matches(indexXml))
            {
                var parent = hit.Groups[1].Value;
                if (parent != productId)
                    return (parent, null);
            }

            return (null, "No parent product:// in index.xml");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private async Task<byte[]?> DownloadLatestCflAsync(string productId, CancellationToken ct)
    {
        // Rev 1 is enough for DATAIMPORT parent in practice (fast child probe).
        // If missing, try a couple higher revs only.
        foreach (var rev in new[] { 1, 2, 5 })
        {
            ct.ThrowIfCancellationRequested();
            var url = $"https://userimages-akm.imvu.com/productdata/{productId}/{rev}";
            try
            {
                using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    if (rev == 1) return null;
                    continue;
                }

                var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (bytes.Length > 0)
                    return bytes; // first successful rev is enough for parent link
            }
            catch
            {
                if (rev == 1) return null;
            }
        }

        return null;
    }

    /// <summary>
    /// CFL layout (cfl-converter):
    /// magic[4] + uint headerPos → seek; int format; int blobLen; blob;
    /// if format==4 blob is LZMA. Directory lists entries; payloads at absolute offsets in original CFL.
    /// </summary>
    public static string? TryExtractIndexXml(byte[] cfl)
    {
        foreach (var (name, data) in EnumerateEntries(cfl))
        {
            if (name.Equals("index.xml", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("/index.xml", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.UTF8.GetString(data);
            }
        }

        return null;
    }

    private static string? ScanAllEntriesForDataImport(byte[] cfl, string selfPid)
    {
        foreach (var (_, data) in EnumerateEntries(cfl))
        {
            string text;
            try { text = Encoding.UTF8.GetString(data); }
            catch { continue; }

            var m = DataImportRegex.Match(text);
            if (m.Success && m.Groups[1].Value != selfPid)
                return m.Groups[1].Value;
        }

        return null;
    }

    private static IEnumerable<(string Name, byte[] Data)> EnumerateEntries(byte[] cfl)
    {
        if (cfl.Length < 16)
            yield break;

        using var root = new MemoryStream(cfl, writable: false);
        using var br = new BinaryReader(root, Encoding.UTF8, leaveOpen: true);

        var magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        if (magic is not ("CFL3" or "DFL3"))
            yield break;

        var hashed = magic == "DFL3";
        var headerPos = br.ReadUInt32();
        if (headerPos >= cfl.Length)
            yield break;

        root.Position = headerPos;
        if (root.Length - root.Position < 8)
            yield break;

        var format = br.ReadInt32();
        var contentLen = br.ReadInt32();
        if (contentLen <= 0 || contentLen > root.Length - root.Position)
            yield break;

        var contentBlob = br.ReadBytes(contentLen);
        var tableBytes = format == 4 ? LzmaDecompress(contentBlob) : contentBlob;
        if (tableBytes == null || tableBytes.Length == 0)
            yield break;

        using var table = new MemoryStream(tableBytes, writable: false);
        using var tb = new BinaryReader(table, Encoding.UTF8, leaveOpen: true);

        while (table.Position + 14 <= table.Length)
        {
            var size = tb.ReadInt32();
            var offset = tb.ReadInt32();
            var compression = tb.ReadInt32();
            var nameLen = tb.ReadInt16();
            if (nameLen < 0 || nameLen > 2048 || table.Position + nameLen > table.Length)
                yield break;

            var name = Encoding.UTF8.GetString(tb.ReadBytes(nameLen));

            if (hashed)
            {
                if (table.Position + 4 > table.Length) yield break;
                var hashLen = tb.ReadInt32();
                if (hashLen < 0 || hashLen > 8192 || table.Position + hashLen > table.Length)
                    yield break;
                tb.ReadBytes(hashLen);
            }

            if (offset < 0 || offset + 4 > cfl.Length)
                continue;

            byte[] entryData;
            try
            {
                using var er = new BinaryReader(new MemoryStream(cfl, writable: false));
                er.BaseStream.Position = offset;
                var entrySize = er.ReadUInt32();
                if (entrySize == 0 || entrySize > er.BaseStream.Length - er.BaseStream.Position)
                    continue;

                var entryBlob = er.ReadBytes((int)entrySize);
                var decoded = compression == 4 ? LzmaDecompress(entryBlob) : entryBlob;
                if (decoded == null) continue;
                entryData = decoded;
            }
            catch
            {
                continue;
            }

            yield return (name, entryData);

            // silence unused
            _ = size;
        }
    }

    /// <summary>
    /// Matches cfl-converter / lzma-purejs: first 5 bytes are properties, rest is coded stream, decode to EOS.
    /// </summary>
    private static byte[]? LzmaDecompress(byte[] data)
    {
        if (data.Length < 5) return null;
        try
        {
            var decoder = new SevenZip.Compression.LZMA.Decoder();
            using var input = new MemoryStream(data);
            var props = new byte[5];
            if (input.Read(props, 0, 5) != 5) return null;
            decoder.SetDecoderProperties(props);

            // Unknown uncompressed size → use large limit (same idea as size = -1 in purejs)
            using var output = new MemoryStream();
            var inSize = data.Length - 5L;
            // SevenZip Decoder.Code requires outSize; use remaining * 64 as ceiling
            var outSize = Math.Max(inSize * 64, 1024 * 1024);
            try
            {
                decoder.Code(input, output, inSize, outSize, null);
            }
            catch
            {
                // Some streams end early; if we got data, keep it
                if (output.Length == 0) return null;
            }

            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
