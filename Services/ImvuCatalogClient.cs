using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using IMVUpIDResolver.Models;

namespace IMVUpIDResolver.Services;

/// <summary>
/// IMVU catalog/product lookups without saving product assets to disk.
/// Hidden products: package DATAIMPORT for parents; adaptive forward pID probe for children.
/// </summary>
public sealed class ImvuCatalogClient : IDisposable
{
    private static readonly Regex ProductsIdRegex = new(
        @"products_id=(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TotalFoundRegex = new(
        @"of\s*<span[^>]*>\s*([\d,]+)\s*</span>\s*products?\s+found",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ShowingRangeRegex = new(
        @"Showing\s*<strong>\s*<span[^>]*>\s*([\d,]+)\s*</span>\s*</strong>\s*-\s*<strong>\s*<span[^>]*>\s*([\d,]+)\s*</span>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TreeTitleRegex = new(
        @"Derivation Tree for\s*<a[^>]*>\s*([^<]+)\s*</a>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DerivedFromLinkRegex = new(
        @"Derived from:\s*<a[^>]*products_id=(\d+)[^>]*>\s*<span[^>]*>\s*([^<]*)\s*</span>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DerivedFromLinkSimpleRegex = new(
        @"Derived from:\s*<a[^>]*products_id=(\d+)[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ProductTitleRegex = new(
        @"<title>\s*IMVU Product:\s*([^<:]+?)(?:\s*:\s*Derivation Tree)?(?:\s+by\s+[^<]*)?\s*</title>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly CflParentResolver _cfl;
    private readonly ConcurrentDictionary<string, string?> _parentCache = new(StringComparer.Ordinal);

    public ImvuCatalogClient()
    {
        _http = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = 32
        })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        _http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.8");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://www.imvu.com/");

        _cfl = new CflParentResolver(_http);
    }

    // ── Product / parent resolution ────────────────────────────────────────

    public async Task<ProductInfo> GetProductInfoAsync(string pid, CancellationToken ct)
    {
        pid = pid.Trim();
        var api = await TryGetFromApiAsync(pid, ct).ConfigureAwait(false);
        if (api != null && api.ApiAuthorized)
            return api;

        string? packageParent = null;
        string? packageErr = null;
        try
        {
            var pkg = await _cfl.TryGetParentFromPackageAsync(pid, ct).ConfigureAwait(false);
            packageParent = pkg.ParentPid;
            packageErr = pkg.Error;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            packageErr = ex.Message;
        }

        var tree = await TryGetFromDerivationTreeAsync(pid, ct).ConfigureAwait(false);
        var page = await TryGetFromProductPageAsync(pid, ct).ConfigureAwait(false);

        var parent =
            !string.IsNullOrEmpty(packageParent) ? packageParent :
            tree?.ParentPid ??
            page?.ParentPid;

        var name = tree?.Name ?? page?.Name;
        if (!string.IsNullOrEmpty(parent) || !string.IsNullOrEmpty(name))
        {
            return new ProductInfo
            {
                Pid = pid,
                Name = name,
                ParentPid = parent,
                IsVisible = false,
                ApiAuthorized = false,
                Source = !string.IsNullOrEmpty(packageParent) ? "package" :
                         tree != null ? "derivation_tree" :
                         page != null ? "product_page" : "none",
                Error = packageParent == null ? packageErr : null
            };
        }

        return api ?? new ProductInfo
        {
            Pid = pid,
            IsVisible = false,
            ApiAuthorized = false,
            Source = "none",
            Error = packageErr ?? "Could not resolve product."
        };
    }

    /// <summary>
    /// Full ancestor chain from derivation_tree.php (may skip hidden intermediates).
    /// </summary>
    public async Task<IReadOnlyList<(string Pid, string? Name)>> FetchAncestorChainFromTreePageAsync(
        string pid,
        CancellationToken ct)
    {
        var html = await GetStringAsync(
            $"https://www.imvu.com/shop/derivation_tree.php?products_id={Uri.EscapeDataString(pid)}",
            ct).ConfigureAwait(false);

        if (html == null)
            return Array.Empty<(string, string?)>();

        var list = new List<(string Pid, string? Name)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var linkMatches = Regex.Matches(
            html,
            @"href=""/shop/product\.php\?products_id=(\d+)""(?:\s+title=""([^""]*)"")?[^>]*(?:>([^<]*)</a>)?",
            RegexOptions.IgnoreCase);

        foreach (Match m in linkMatches)
        {
            var id = m.Groups[1].Value;
            if (!seen.Add(id)) continue;

            string? name = null;
            if (m.Groups[2].Success && !string.IsNullOrWhiteSpace(m.Groups[2].Value))
                name = WebUtility.HtmlDecode(m.Groups[2].Value.Trim());
            else if (m.Groups[3].Success && !string.IsNullOrWhiteSpace(m.Groups[3].Value))
                name = WebUtility.HtmlDecode(m.Groups[3].Value.Trim());

            if (string.IsNullOrWhiteSpace(name) || name == "..")
                name = null;

            list.Add((id, name));
        }

        if (list.Count > 0 && list[0].Pid != pid)
        {
            var idx = list.FindIndex(x => x.Pid == pid);
            if (idx > 0)
            {
                var item = list[idx];
                list.RemoveAt(idx);
                list.Insert(0, item);
            }
            else if (!seen.Contains(pid))
            {
                list.Insert(0, (pid, null));
            }
        }

        return list;
    }

    private async Task<ProductInfo?> TryGetFromApiAsync(string pid, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.imvu.com/product/product-{pid}");
            req.Headers.TryAddWithoutValidation("Accept", "application/json");

            using var response = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new ProductInfo
                {
                    Pid = pid,
                    ApiAuthorized = false,
                    IsVisible = false,
                    Source = "api",
                    Error = $"HTTP {(int)response.StatusCode}"
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ProductInfo
                {
                    Pid = pid,
                    ApiAuthorized = false,
                    Source = "api",
                    Error = $"HTTP {(int)response.StatusCode}"
                };
            }

            using var doc = JsonDocument.Parse(body);
            var key = $"https://api.imvu.com/product/product-{pid}";
            if (!doc.RootElement.TryGetProperty("denormalized", out var denorm) ||
                !denorm.TryGetProperty(key, out var node))
            {
                return new ProductInfo { Pid = pid, Source = "api", Error = "Unexpected JSON shape" };
            }

            string? name = null;
            string? parentPid = null;
            var visible = true;

            if (node.TryGetProperty("data", out var data))
            {
                if (data.TryGetProperty("product_name", out var n))
                    name = n.GetString();
                if (data.TryGetProperty("is_visible", out var v) &&
                    (v.ValueKind is JsonValueKind.False or JsonValueKind.True))
                    visible = v.GetBoolean();
            }

            if (node.TryGetProperty("relations", out var rel) &&
                rel.TryGetProperty("parent", out var parentEl))
            {
                var parentUrl = parentEl.GetString();
                if (!string.IsNullOrEmpty(parentUrl))
                {
                    var m = Regex.Match(parentUrl, @"product-(\d+)");
                    if (m.Success) parentPid = m.Groups[1].Value;
                }
            }

            return new ProductInfo
            {
                Pid = pid,
                Name = name,
                ParentPid = parentPid,
                IsVisible = visible,
                ApiAuthorized = true,
                Source = "api"
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new ProductInfo
            {
                Pid = pid,
                ApiAuthorized = false,
                Source = "api",
                Error = ex.Message
            };
        }
    }

    private async Task<ProductInfo?> TryGetFromDerivationTreeAsync(string pid, CancellationToken ct)
    {
        var chain = await FetchAncestorChainFromTreePageAsync(pid, ct).ConfigureAwait(false);
        if (chain.Count == 0) return null;

        var self = chain.FirstOrDefault(x => x.Pid == pid);
        string? name = self.Name;
        if (string.IsNullOrEmpty(name))
        {
            var html = await GetStringAsync(
                $"https://www.imvu.com/shop/derivation_tree.php?products_id={Uri.EscapeDataString(pid)}",
                ct).ConfigureAwait(false);
            if (html != null)
            {
                var tm = TreeTitleRegex.Match(html);
                if (tm.Success)
                    name = WebUtility.HtmlDecode(tm.Groups[1].Value.Trim());
                else
                {
                    var title = ProductTitleRegex.Match(html);
                    if (title.Success)
                        name = WebUtility.HtmlDecode(title.Groups[1].Value.Trim());
                }
            }
        }

        string? parentPid = null;
        for (var i = 0; i < chain.Count; i++)
        {
            if (chain[i].Pid == pid && i + 1 < chain.Count)
            {
                parentPid = chain[i + 1].Pid;
                break;
            }
        }

        if (parentPid == null && chain.Count >= 2 && chain[0].Pid == pid)
            parentPid = chain[1].Pid;

        return new ProductInfo
        {
            Pid = pid,
            Name = name,
            ParentPid = parentPid,
            IsVisible = false,
            ApiAuthorized = false,
            Source = "derivation_tree"
        };
    }

    private async Task<ProductInfo?> TryGetFromProductPageAsync(string pid, CancellationToken ct)
    {
        var html = await GetStringAsync(
            $"https://www.imvu.com/shop/product.php?products_id={Uri.EscapeDataString(pid)}",
            ct).ConfigureAwait(false);
        if (html == null) return null;

        string? name = null;
        var withoutInfo = false;
        var title = ProductTitleRegex.Match(html);
        if (title.Success)
        {
            name = WebUtility.HtmlDecode(title.Groups[1].Value.Trim());
            if (name.Equals("Product without info", StringComparison.OrdinalIgnoreCase))
            {
                name = null;
                withoutInfo = true;
            }
        }

        string? parentPid = null;
        var d1 = DerivedFromLinkRegex.Match(html);
        if (d1.Success)
            parentPid = d1.Groups[1].Value;
        else
        {
            var d2 = DerivedFromLinkSimpleRegex.Match(html);
            if (d2.Success)
                parentPid = d2.Groups[1].Value;
        }

        return new ProductInfo
        {
            Pid = pid,
            Name = name,
            ParentPid = parentPid,
            IsVisible = !withoutInfo && name != null,
            ApiAuthorized = false,
            Source = "product_page"
        };
    }

    // ── Catalog derived_from ───────────────────────────────────────────────

    public async Task<DerivedFromPage> FetchDerivedFromPageAsync(
        string parentPid,
        int page,
        CancellationToken ct)
    {
        if (page < 1) page = 1;
        var url = $"https://www.imvu.com/shop/web_search.php?derived_from={Uri.EscapeDataString(parentPid)}&page={page}";

        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            var html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new DerivedFromPage
                {
                    ParentPid = parentPid,
                    Page = page,
                    HttpStatus = (int)response.StatusCode,
                    TotalFound = 0,
                    ProductIds = Array.Empty<string>(),
                    HasMorePages = false,
                    Error = $"HTTP {(int)response.StatusCode}"
                };
            }

            var total = ParseTotalFound(html);
            var noResults =
                Regex.IsMatch(html, @"0\s*</span>\s*products?\s+found", RegexOptions.IgnoreCase) ||
                html.Contains("No products found", StringComparison.OrdinalIgnoreCase);

            var ids = noResults ? new List<string>() : ParseProductIds(html, parentPid);

            var pageSize = 25;
            var hasMore = !noResults && ids.Count >= pageSize;
            if (total.HasValue)
            {
                var shownEnd = page * pageSize;
                var showing = ShowingRangeRegex.Match(html);
                if (showing.Success &&
                    int.TryParse(showing.Groups[2].Value.Replace(",", ""), out var end))
                    shownEnd = end;

                hasMore = total.Value > 0 && shownEnd < total.Value && ids.Count > 0;
            }
            else if (ids.Count == 0)
            {
                hasMore = false;
            }

            return new DerivedFromPage
            {
                ParentPid = parentPid,
                Page = page,
                HttpStatus = (int)response.StatusCode,
                TotalFound = total ?? ids.Count,
                ProductIds = ids,
                HasMorePages = hasMore,
                Error = null
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new DerivedFromPage
            {
                ParentPid = parentPid,
                Page = page,
                HttpStatus = 0,
                TotalFound = 0,
                ProductIds = Array.Empty<string>(),
                HasMorePages = false,
                Error = ex.Message
            };
        }
    }

    public async Task<IReadOnlyList<string>> FetchAllDirectDerivationsAsync(
        string parentPid,
        Func<DerivedFromPage, Task>? onPage = null,
        TimeSpan? delayBetweenPages = null,
        CancellationToken ct = default)
    {
        var all = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var page = 1;
        const int maxPages = 5000;

        while (page <= maxPages)
        {
            ct.ThrowIfCancellationRequested();
            var result = await FetchDerivedFromPageAsync(parentPid, page, ct).ConfigureAwait(false);
            if (onPage != null)
                await onPage(result).ConfigureAwait(false);

            if (result.Error != null && result.ProductIds.Count == 0)
                break;

            foreach (var id in result.ProductIds)
            {
                if (seen.Add(id))
                    all.Add(id);
            }

            if (!result.HasMorePages)
                break;

            page++;
            if (delayBetweenPages is { } d && d > TimeSpan.Zero)
                await Task.Delay(d, ct).ConfigureAwait(false);
        }

        return all;
    }

    // ── Fast parent resolve + child discovery ──────────────────────────────

    /// <param name="allowPackage">
    /// When false, only use JSON API (fast). Use true for 401/hidden candidates.
    /// </param>
    public async Task<string?> ResolveDirectParentIdAsync(
        string pid,
        bool allowPackage,
        CancellationToken ct)
    {
        pid = pid.Trim();
        var cacheKey = allowPackage ? pid : pid + "|api";
        if (_parentCache.TryGetValue(cacheKey, out var cached))
            return cached;

        string? result = null;
        try
        {
            var api = await TryGetFromApiAsync(pid, ct).ConfigureAwait(false);
            if (api is { ApiAuthorized: true })
            {
                result = string.IsNullOrEmpty(api.ParentPid) || api.ParentPid == pid || api.ParentPid == "0"
                    ? null
                    : api.ParentPid;
                _parentCache[cacheKey] = result;
                _parentCache[pid] = result;
                return result;
            }

            if (api?.Error != null && api.Error.Contains("404", StringComparison.Ordinal))
            {
                _parentCache[cacheKey] = null;
                _parentCache[pid] = null;
                return null;
            }

            if (!allowPackage)
            {
                // Signal "needs package" with sentinel? Return null; caller may re-check with package.
                return null;
            }

            // 401 / restricted
            var pkg = await _cfl.TryGetParentFromPackageAsync(pid, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(pkg.ParentPid) && pkg.ParentPid != pid)
                result = pkg.ParentPid;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            result = null;
        }

        _parentCache[cacheKey] = result;
        if (allowPackage)
            _parentCache[pid] = result;
        return result;
    }

    /// <summary>
    /// Direct children: catalog first, then adaptive forward probe (only pIDs &gt; parent).
    /// ChildProbeWindow = base chunk size &amp; empty-gap after last hit.
    /// Progressive waves expand the search so far-away children are still found.
    /// </summary>
    public async Task<IReadOnlyList<string>> FindDirectChildrenAsync(
        string parentPid,
        int probeWindow,
        bool forceProbe,
        Func<string, Task>? onProbeProgress = null,
        Func<DerivedFromPage, Task>? onCatalogPage = null,
        TimeSpan? delayBetweenPages = null,
        CancellationToken ct = default)
    {
        parentPid = parentPid.Trim();
        var found = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var ordered = new List<string>();

        var catalog = await FetchAllDirectDerivationsAsync(
            parentPid, onCatalogPage, delayBetweenPages, ct).ConfigureAwait(false);
        foreach (var id in catalog)
        {
            if (found.TryAdd(id, 0))
                ordered.Add(id);
        }

        if (probeWindow <= 0 || !long.TryParse(parentPid, out var baseId) || baseId <= 0)
            return ordered;

        // Probe when forced (hidden) or catalog listed nothing.
        // Child pIDs are ALWAYS higher than the parent — never scan below parent.
        var shouldProbe = forceProbe || ordered.Count == 0;
        if (!shouldProbe)
            return ordered;

        // Adaptive forward search (pIDs strictly above parent only):
        // 1) Scan in chunks of `gap` (Child Probe setting)
        // 2) If nothing found yet, keep raising the ceiling (children can be far above)
        // 3) After the last child hit, scan only `gap` more pIDs then stop
        var gap = Math.Max(500, probeWindow);
        var hardMax = baseId + 100_000L;
        long[] expandCeilings =
        {
            baseId + gap,
            baseId + gap * 3L,
            baseId + gap * 8L,
            baseId + Math.Max(gap * 15L, 50_000L),
            hardMax
        };

        long cursor = baseId + 1;
        long lastHitId = baseId;
        var expandIdx = 0;
        long ceiling = expandCeilings[0];
        const int chunkSize = 2500; // parallel API chunk

        while (cursor <= hardMax)
        {
            ct.ThrowIfCancellationRequested();

            // Finished a quiet gap after the last known child
            if (lastHitId > baseId && cursor > lastHitId + gap)
                break;

            // Still no children: raise ceiling when current range exhausted
            if (lastHitId == baseId && cursor > ceiling)
            {
                expandIdx++;
                if (expandIdx >= expandCeilings.Length)
                    break;
                ceiling = expandCeilings[expandIdx];
            }

            long targetEnd = lastHitId > baseId
                ? Math.Min(hardMax, lastHitId + gap)
                : Math.Min(hardMax, ceiling);

            if (cursor > targetEnd)
            {
                if (lastHitId == baseId)
                {
                    expandIdx++;
                    if (expandIdx >= expandCeilings.Length)
                        break;
                    ceiling = expandCeilings[expandIdx];
                    continue;
                }
                break;
            }

            var end = Math.Min(targetEnd, cursor + chunkSize - 1);

            if (onProbeProgress != null)
            {
                await onProbeProgress(
                    $"Child probe {parentPid}: pIDs {cursor:N0}–{end:N0} (above parent only) · kids {ordered.Count}")
                    .ConfigureAwait(false);
            }

            var rangeHits = await ProbeRangeApiFirstAsync(
                parentPid, cursor, end, found, onProbeProgress, ct).ConfigureAwait(false);

            foreach (var id in rangeHits.OrderBy(x => long.Parse(x)))
            {
                if (found.TryAdd(id, 0))
                    ordered.Add(id);
                if (long.TryParse(id, out var lid) && lid > lastHitId)
                    lastHitId = lid;
            }

            cursor = end + 1;
        }

        if (onProbeProgress != null)
        {
            await onProbeProgress(
                $"Probe complete for {parentPid}: {ordered.Count} direct child(ren)")
                .ConfigureAwait(false);
        }

        return ordered;
    }

    /// <summary>
    /// Scan [fromId, toId] inclusive. API-only first (fast). Collect 401s, then package-check those only.
    /// Never scans below parent — caller must pass fromId &gt; parent.
    /// </summary>
    private async Task<List<string>> ProbeRangeApiFirstAsync(
        string parentPid,
        long fromId,
        long toId,
        ConcurrentDictionary<string, byte> already,
        Func<string, Task>? onProbeProgress,
        CancellationToken ct)
    {
        if (toId < fromId)
            return new List<string>();

        var hits = new ConcurrentBag<string>();
        var needPackage = new ConcurrentBag<string>();
        var total = (int)Math.Min(int.MaxValue, toId - fromId + 1);
        var done = 0;

        await Parallel.ForEachAsync(
            LongRange(fromId, toId),
            new ParallelOptions { MaxDegreeOfParallelism = 20, CancellationToken = ct },
            async (id, token) =>
            {
                var candidate = id.ToString();
                if (already.ContainsKey(candidate))
                {
                    Interlocked.Increment(ref done);
                    return;
                }

                var n = Interlocked.Increment(ref done);
                if (n == 1 || n == total || n % 100 == 0)
                {
                    if (onProbeProgress != null)
                    {
                        await onProbeProgress(
                            $"API probe {candidate} ({n:N0}/{total:N0}) · hits {hits.Count}")
                            .ConfigureAwait(false);
                    }
                }

                try
                {
                    var api = await TryGetFromApiAsync(candidate, token).ConfigureAwait(false);
                    if (api is { ApiAuthorized: true })
                    {
                        var p = api.ParentPid;
                        if (!string.IsNullOrEmpty(p) && p == parentPid)
                            hits.Add(candidate);
                        _parentCache[candidate] = string.IsNullOrEmpty(p) || p == "0" || p == candidate ? null : p;
                        return;
                    }

                    if (api?.Error != null && api.Error.Contains("404", StringComparison.Ordinal))
                    {
                        _parentCache[candidate] = null;
                        return;
                    }

                    // 401 / other → check package (hidden product)
                    needPackage.Add(candidate);
                }
                catch (OperationCanceledException) { throw; }
                catch { /* skip */ }
            }).ConfigureAwait(false);

        // Package pass only for restricted IDs (much fewer than full window)
        if (!needPackage.IsEmpty)
        {
            var pkgList = needPackage.ToArray();
            if (onProbeProgress != null)
            {
                await onProbeProgress(
                    $"Checking {pkgList.Length:N0} hidden/restricted package(s) for parent {parentPid}…")
                    .ConfigureAwait(false);
            }

            await Parallel.ForEachAsync(
                pkgList,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                async (candidate, token) =>
                {
                    try
                    {
                        var p = await ResolveDirectParentIdAsync(candidate, allowPackage: true, token)
                            .ConfigureAwait(false);
                        if (p == parentPid)
                            hits.Add(candidate);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { /* skip */ }
                }).ConfigureAwait(false);
        }

        return hits.ToList();
    }

    private static IEnumerable<long> LongRange(long from, long to)
    {
        for (var i = from; i <= to; i++)
            yield return i;
    }

    private async Task<string?> GetStringAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return null;
        }
    }

    private static int? ParseTotalFound(string html)
    {
        var m = TotalFoundRegex.Match(html);
        if (!m.Success) return null;
        if (int.TryParse(m.Groups[1].Value.Replace(",", ""), out var n))
            return n;
        return null;
    }

    private static List<string> ParseProductIds(string html, string parentPid)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match m in ProductsIdRegex.Matches(html))
        {
            var id = m.Groups[1].Value;
            if (id.Length < 1) continue;
            if (id == parentPid) continue;
            if (seen.Add(id))
                list.Add(id);
        }

        return list;
    }

    public void Dispose() => _http.Dispose();
}

public sealed class DerivedFromPage
{
    public required string ParentPid { get; init; }
    public int Page { get; init; }
    public int HttpStatus { get; init; }
    public int TotalFound { get; init; }
    public required IReadOnlyList<string> ProductIds { get; init; }
    public bool HasMorePages { get; init; }
    public string? Error { get; init; }
}
