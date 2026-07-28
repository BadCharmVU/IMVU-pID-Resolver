using System.Diagnostics;
using IMVUpIDResolver.Models;

namespace IMVUpIDResolver.Services;

/// <summary>
/// Two modes:
/// - FindFirstParent: step-by-step parent walk (API + per-node tree fallback for hidden)
/// - ScanDerivationTree: BFS downward through catalog derivations
/// </summary>
public sealed class DerivationTreeScanner
{
    private readonly ImvuCatalogClient _catalog;

    public DerivationTreeScanner(ImvuCatalogClient catalog)
    {
        _catalog = catalog;
    }

    public Task<ScanResult> ScanAsync(
        string startPid,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken ct) =>
        options.Mode switch
        {
            ScanMode.FindFirstParent => ScanParentsAsync(startPid, options, progress, ct),
            _ => ScanDescendantsAsync(startPid, options, progress, ct)
        };

    // ── UP: always step-by-step (tree pages skip hidden intermediates) ─────

    private async Task<ScanResult> ScanParentsAsync(
        string startPid,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        startPid = startPid.Trim();
        if (!IsPid(startPid))
            throw new ArgumentException("PID must be numeric.", nameof(startPid));

        var sw = Stopwatch.StartNew();
        var products = new List<DerivedProduct>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cancelled = false;

        Report(progress, "Starting", startPid, null, 0, 0, 0, 0,
            $"Find First Parent — stepping parent-by-parent from {startPid}…", null, null);

        await Task.Delay(TimeSpan.FromSeconds(1.2), ct).ConfigureAwait(false);

        try
        {
            // IMPORTANT: do NOT use the full derivation_tree.php chain alone.
            // IMVU's tree page skips hidden intermediates (e.g. 75494445 tree jumps
            // over 75482360). Always resolve the next parent for each node.
            await WalkParentsFromAsync(
                startPid,
                null,
                0,
                products,
                seen,
                options,
                progress,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        if (products.Count > 0)
        {
            var last = products[^1];
            if (string.IsNullOrEmpty(last.ParentPid) &&
                last.Status is not ("First product" or "Start / first product"))
            {
                last.Status = products.Count == 1 ? "Start / first product" : "First product";
            }
        }

        sw.Stop();
        var first = products.Count > 0 ? products[^1].Pid : startPid;
        var hiddenCount = products.Count(p => p.State.Equals("Hidden", StringComparison.OrdinalIgnoreCase));
        Report(progress, cancelled ? "Cancelled" : "Done", first, null,
            Math.Max(0, products.Count - 1), products.Count, 0, 0,
            cancelled
                ? $"Stopped — {products.Count:N0} PIDs ({hiddenCount} hidden)."
                : $"First product: {first}  ·  chain {products.Count:N0} ({hiddenCount} hidden)  ·  {sw.Elapsed.TotalSeconds:0.0}s",
            products.Count > 0 ? products[^1].Name : null,
            products.Count > 0 ? products[^1].State : null);

        return new ScanResult
        {
            RootPid = startPid,
            Mode = ScanMode.FindFirstParent,
            Products = products,
            Cancelled = cancelled,
            Elapsed = sw.Elapsed
        };
    }

    private async Task WalkParentsFromAsync(
        string currentPid,
        string? childPid,
        int startDepth,
        List<DerivedProduct> products,
        HashSet<string> seen,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        var depth = startDepth;
        string? previous = childPid;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (options.MaxProducts > 0 && products.Count >= options.MaxProducts) break;
            if (options.MaxDepth > 0 && depth > options.MaxDepth) break;

            if (seen.Contains(currentPid))
            {
                // Already listed — stop to avoid cycles
                break;
            }

            seen.Add(currentPid);
            var stepStart = Stopwatch.StartNew();

            Report(progress, "Looking up", currentPid, previous, depth, products.Count, 1, 0,
                $"Looking up {currentPid} (parent step {depth})…", null, null);

            var info = await _catalog.GetProductInfoAsync(currentPid, ct).ConfigureAwait(false);
            var state = VisibilityState(info);
            var parentPid = NormalizeParent(info.ParentPid, currentPid);
            var isRoot = parentPid == null;

            var status = depth == 0
                ? (isRoot ? "Start / first product" : "Start")
                : isRoot ? "First product" : "Ancestor";

            if (state == "Hidden" && status == "Ancestor")
                status = "Hidden ancestor";
            if (state == "Hidden" && depth == 0)
                status = isRoot ? "Start / first product" : "Start (hidden)";

            products.Add(new DerivedProduct
            {
                Pid = currentPid,
                Depth = depth,
                ParentPid = parentPid,
                Name = info.Name,
                State = state,
                Status = status,
                DirectChildCount = 0
            });

            Report(progress, "Found", currentPid, parentPid, depth, products.Count,
                isRoot ? 0 : 1, 0,
                isRoot
                    ? $"First product: {currentPid}" + FormatNameState(info.Name, state)
                    : $"{currentPid}" + FormatNameState(info.Name, state) +
                      $" → parent {parentPid}  (via {info.Source})",
                info.Name,
                state);

            var remaining = options.MinDelayPerStep - stepStart.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                Report(progress, "Pacing", currentPid, parentPid, depth, products.Count, 0, 0,
                    $"Holding on {currentPid}…", info.Name, state);
                await Task.Delay(remaining, ct).ConfigureAwait(false);
            }

            if (isRoot) break;

            previous = currentPid;
            currentPid = parentPid!;
            depth++;
        }
    }

    private static string? NormalizeParent(string? parentPid, string currentPid)
    {
        if (string.IsNullOrWhiteSpace(parentPid)) return null;
        parentPid = parentPid.Trim();
        if (parentPid is "0" || parentPid == currentPid) return null;
        return parentPid;
    }

    private static string VisibilityState(ProductInfo info)
    {
        // API 401 / forbidden → treated as hidden
        if (!info.ApiAuthorized)
            return "Hidden";
        return info.IsVisible ? "Visible" : "Hidden";
    }

    private static string FormatNameState(string? name, string state)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) parts.Add(name);
        parts.Add(state);
        return parts.Count > 0 ? " — " + string.Join(" · ", parts) : "";
    }

    // ── DOWN: start → children → … ─────────────────────────────────────────

    private async Task<ScanResult> ScanDescendantsAsync(
        string rootPid,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        rootPid = rootPid.Trim();
        if (!IsPid(rootPid))
            throw new ArgumentException("PID must be numeric.", nameof(rootPid));

        var extended = options.ExtendedHiddenScan;
        var sw = Stopwatch.StartNew();

        List<DerivedProduct> products;
        var queue = new Queue<(string Pid, int Depth, string State)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var alreadyExpanded = new HashSet<string>(StringComparer.Ordinal);

        if (extended && options.SeedProducts is { Count: > 0 })
        {
            // Continue from quick-pass results
            products = options.SeedProducts.Select(p => new DerivedProduct
            {
                Pid = p.Pid,
                Depth = p.Depth,
                ParentPid = p.ParentPid,
                Name = p.Name,
                State = p.State,
                Status = p.Status,
                DirectChildCount = p.DirectChildCount
            }).ToList();

            foreach (var p in products)
            {
                seen.Add(p.Pid);
                // Re-expand every node looking for hidden children (catalog already done)
                queue.Enqueue((p.Pid, p.Depth, p.State));
            }

            Report(progress, "Starting", rootPid, null, 0, products.Count, queue.Count, 0,
                $"Extended scan — searching for HIDDEN children under {products.Count:N0} known pID(s). This can take a long time…",
                null, null);
        }
        else
        {
            var rootInfo = await _catalog.GetProductInfoAsync(rootPid, ct).ConfigureAwait(false);
            var rootState = VisibilityState(rootInfo);

            products = new List<DerivedProduct>
            {
                new()
                {
                    Pid = rootPid,
                    Depth = 0,
                    ParentPid = NormalizeParent(rootInfo.ParentPid, rootPid),
                    Name = rootInfo.Name,
                    State = rootState,
                    Status = extended
                        ? "Root (extended / hidden search)"
                        : "Root (quick · visible catalog)"
                }
            };

            queue.Enqueue((rootPid, 0, rootState));
            seen.Add(rootPid);

            Report(progress, "Starting", rootPid, null, 0, products.Count, queue.Count, 0,
                extended
                    ? $"Extended Scan Tree — hidden child search from {rootPid} (may take a long time)…"
                    : $"Quick Scan Tree — visible catalog children of {rootPid}" +
                      (rootInfo.Name != null ? $" ({rootInfo.Name})" : ""),
                rootInfo.Name,
                rootState);
        }

        await Task.Delay(extended ? TimeSpan.FromSeconds(0.8) : TimeSpan.FromSeconds(0.5), ct)
            .ConfigureAwait(false);

        var pagesFetched = 0;
        var cancelled = false;
        var probeWindow = extended ? Math.Max(0, options.ChildProbeWindow) : 0;

        try
        {
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();

                if (options.MaxProducts > 0 && products.Count >= options.MaxProducts)
                {
                    Report(progress, "Capped", null, null, 0, products.Count, queue.Count, pagesFetched,
                        $"Reached max products ({options.MaxProducts}).", null, null);
                    break;
                }

                var (currentPid, depth, currentState) = queue.Dequeue();

                // Extended pass may re-queue seeds; only expand each once per pass
                if (!alreadyExpanded.Add(currentPid))
                    continue;

                if (options.MaxDepth > 0 && depth >= options.MaxDepth)
                {
                    var node = products.FirstOrDefault(p => p.Pid == currentPid);
                    if (node != null) node.Status = "Depth limit";
                    continue;
                }

                var stepStart = Stopwatch.StartNew();
                var isHidden = currentState.Equals("Hidden", StringComparison.OrdinalIgnoreCase);

                Report(progress, "Scanning", currentPid, null, depth, products.Count, queue.Count, pagesFetched,
                    extended
                        ? $"Extended · level {depth} → hidden-aware children of {currentPid}"
                        : $"Quick · level {depth} → catalog children of {currentPid}",
                    null, currentState);

                IReadOnlyList<string> children;
                try
                {
                    if (!extended)
                    {
                        // FAST PATH: public catalog only (visible products)
                        children = await _catalog.FetchAllDirectDerivationsAsync(
                            currentPid,
                            onPage: async page =>
                            {
                                pagesFetched++;
                                Report(progress, "Paging", currentPid, null, depth, products.Count, queue.Count, pagesFetched,
                                    $"Catalog page {page.Page} · {currentPid}" +
                                    (page.TotalFound > 0 ? $" · ~{page.TotalFound:N0} listed" : " · none listed"),
                                    null, currentState);
                                await Task.CompletedTask;
                            },
                            delayBetweenPages: options.DelayBetweenPages,
                            ct: ct).ConfigureAwait(false);
                    }
                    else
                    {
                        // SLOW PATH: catalog + forward probe for hidden
                        children = await _catalog.FindDirectChildrenAsync(
                            currentPid,
                            probeWindow: probeWindow,
                            forceProbe: true,
                            onProbeProgress: async msg =>
                            {
                                Report(progress, "Probing", currentPid, null, depth, products.Count, queue.Count, pagesFetched,
                                    msg, null, currentState);
                                await Task.CompletedTask;
                            },
                            onCatalogPage: async page =>
                            {
                                pagesFetched++;
                                Report(progress, "Paging", currentPid, null, depth, products.Count, queue.Count, pagesFetched,
                                    $"Catalog page {page.Page} · {currentPid}",
                                    null, currentState);
                                await Task.CompletedTask;
                            },
                            delayBetweenPages: options.DelayBetweenPages,
                            ct: ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    throw;
                }
                catch (Exception ex)
                {
                    var node = products.FirstOrDefault(p => p.Pid == currentPid);
                    if (node != null) node.Status = $"Error: {ex.Message}";
                    Report(progress, "Error", currentPid, null, depth, products.Count, queue.Count, pagesFetched,
                        $"Failed on {currentPid}: {ex.Message}", null, currentState);
                    children = Array.Empty<string>();
                }

                // On extended, only add *new* children (catalog ones may already exist)
                var newChildren = children.Where(c => !seen.Contains(c)).ToList();

                var parentNode = products.FirstOrDefault(p => p.Pid == currentPid);
                if (parentNode != null)
                {
                    var totalKids = children.Count;
                    if (extended && parentNode.DirectChildCount > 0)
                        totalKids = Math.Max(parentNode.DirectChildCount, parentNode.DirectChildCount + newChildren.Count);
                    parentNode.DirectChildCount = Math.Max(parentNode.DirectChildCount, children.Count);
                    parentNode.Status = children.Count == 0 && newChildren.Count == 0
                        ? (extended
                            ? "Leaf (no catalog/probe children)"
                            : "Leaf (no visible catalog children)")
                        : (extended ? "Expanded (extended)" : "Expanded (visible)");
                }

                var childDepth = depth + 1;
                foreach (var childPid in newChildren)
                {
                    if (options.MaxProducts > 0 && products.Count >= options.MaxProducts)
                        break;

                    if (!seen.Add(childPid))
                        continue;

                    string childState = extended ? "Unknown" : "Visible";
                    string? childName = null;
                    try
                    {
                        if (extended)
                        {
                            var info = await _catalog.GetProductInfoAsync(childPid, ct).ConfigureAwait(false);
                            childState = VisibilityState(info);
                            childName = info.Name;
                        }
                        else
                        {
                            // Quick pass: catalog children are visible; optional light API name
                            var parentOfChild = await _catalog.ResolveDirectParentIdAsync(
                                childPid, allowPackage: false, ct).ConfigureAwait(false);
                            if (parentOfChild != null)
                            {
                                childState = "Visible";
                                var api = await _catalog.GetProductInfoAsync(childPid, ct).ConfigureAwait(false);
                                if (api.ApiAuthorized)
                                {
                                    childName = api.Name;
                                    childState = VisibilityState(api);
                                }
                            }
                            else
                            {
                                childState = "Visible";
                            }
                        }
                    }
                    catch { /* defaults */ }

                    products.Add(new DerivedProduct
                    {
                        Pid = childPid,
                        Depth = childDepth,
                        ParentPid = currentPid,
                        Name = childName,
                        State = childState,
                        Status = extended ? "Found (extended)" : "Found (visible)"
                    });

                    queue.Enqueue((childPid, childDepth, childState));

                    Report(progress, "Found", childPid, currentPid, childDepth, products.Count, queue.Count, pagesFetched,
                        $"+ {(extended ? "child" : "visible")} {childPid} of {currentPid} (depth {childDepth})" +
                        (childName != null ? $" — {childName}" : ""),
                        childName, childState);
                }

                var treePace = TimeSpan.FromMilliseconds(
                    extended ? Math.Min(200, options.MinDelayPerStep.TotalMilliseconds) : 150);
                var remaining = treePace - stepStart.Elapsed;
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        sw.Stop();
        var childOnly = Math.Max(0, products.Count - 1);
        var passLabel = extended ? "Extended" : "Quick";
        Report(progress, cancelled ? "Cancelled" : "Done", rootPid, null, 0, products.Count, 0, pagesFetched,
            cancelled
                ? $"{passLabel} scan stopped — {products.Count:N0} PIDs ({childOnly} descendants)."
                : extended
                    ? $"Extended scan complete — {childOnly:N0} descendant(s) · {sw.Elapsed.TotalSeconds:0.0}s."
                    : $"Quick scan complete — {childOnly:N0} visible descendant(s) · {sw.Elapsed.TotalSeconds:0.0}s. Extended hidden scan available.",
            null, null);

        return new ScanResult
        {
            RootPid = rootPid,
            Mode = ScanMode.ScanDerivationTree,
            Products = products,
            Cancelled = cancelled,
            Elapsed = sw.Elapsed,
            WasQuickVisiblePass = !extended,
            WasExtendedHiddenPass = extended
        };
    }

    private static void Report(
        IProgress<ScanProgress>? progress,
        string phase,
        string? currentPid,
        string? parentPid,
        int depth,
        int found,
        int queue,
        int pages,
        string detail,
        string? productName,
        string? state)
    {
        progress?.Report(new ScanProgress
        {
            Phase = phase,
            CurrentPid = currentPid,
            ParentPid = parentPid,
            Depth = depth,
            FoundCount = found,
            QueueRemaining = queue,
            PagesFetched = pages,
            Detail = detail,
            ProductName = productName,
            State = state
        });
    }

    private static bool IsPid(string s) =>
        s.Length > 0 && s.All(char.IsDigit);
}
