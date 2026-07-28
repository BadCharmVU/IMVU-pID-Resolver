using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace IMVUpIDResolver.Models;

public enum ScanMode
{
    /// <summary>Walk parents upward until the first / root product.</summary>
    FindFirstParent,

    /// <summary>Walk derivations downward (children) recursively.</summary>
    ScanDerivationTree
}

public sealed class DerivedProduct : INotifyPropertyChanged
{
    private int _directChildCount;
    private string _status = "Found";
    private string? _name;
    private string _state = "Unknown";

    public required string Pid { get; init; }
    public int Depth { get; init; }
    public string? ParentPid { get; init; }

    public string? Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    /// <summary>Visible or Hidden (catalog / API visibility).</summary>
    public string State
    {
        get => _state;
        set { if (_state != value) { _state = value; OnPropertyChanged(); } }
    }

    public int DirectChildCount
    {
        get => _directChildCount;
        set { if (_directChildCount != value) { _directChildCount = value; OnPropertyChanged(); } }
    }

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ScanProgress
{
    public required string Phase { get; init; }
    public string? CurrentPid { get; init; }
    public string? ParentPid { get; init; }
    public int Depth { get; init; }
    public int FoundCount { get; init; }
    public int QueueRemaining { get; init; }
    public int PagesFetched { get; init; }
    public string Detail { get; init; } = "";
    public string? ProductName { get; init; }
    public string? State { get; init; }
}

public sealed class ScanResult
{
    public required string RootPid { get; init; }
    public required ScanMode Mode { get; init; }
    public required IReadOnlyList<DerivedProduct> Products { get; init; }
    public bool Cancelled { get; init; }
    public TimeSpan Elapsed { get; init; }

    /// <summary>True when Scan Tree used catalog-only (visible) pass.</summary>
    public bool WasQuickVisiblePass { get; init; }

    /// <summary>True when extended hidden probe was used.</summary>
    public bool WasExtendedHiddenPass { get; init; }

    /// <summary>Comma + space separated PIDs (e.g. 0001, 1234, 345234).</summary>
    public string Csv => string.Join(", ", Products.Select(p => p.Pid));

    public string? FirstProductPid =>
        Mode == ScanMode.FindFirstParent && Products.Count > 0
            ? Products[^1].Pid
            : null;
}

public sealed class ScanOptions
{
    public ScanMode Mode { get; init; } = ScanMode.ScanDerivationTree;

    /// <summary>Minimum pause between steps (user-facing pacing).</summary>
    public TimeSpan MinDelayPerStep { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Extra pause between catalog pages (descendant mode).</summary>
    public TimeSpan DelayBetweenPages { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>0 = unlimited depth.</summary>
    public int MaxDepth { get; init; } = 0;

    /// <summary>0 = unlimited products.</summary>
    public int MaxProducts { get; init; } = 0;

    /// <summary>
    /// When false (default for Scan Tree): catalog-only, visible products, fast.
    /// When true: slow forward pID probe for hidden children.
    /// </summary>
    public bool ExtendedHiddenScan { get; init; }

    /// <summary>
    /// Base forward search distance (higher pIDs only) for extended hidden scan.
    /// 0 = catalog only even in extended mode.
    /// </summary>
    public int ChildProbeWindow { get; init; } = 2000;

    /// <summary>
    /// When continuing an extended scan, seed with products already found (quick pass).
    /// </summary>
    public IReadOnlyList<DerivedProduct>? SeedProducts { get; init; }
}

public sealed class ProductInfo
{
    public required string Pid { get; init; }
    public string? Name { get; init; }
    public string? ParentPid { get; init; }
    public bool IsVisible { get; init; } = true;
    public bool ApiAuthorized { get; init; } = true;
    public string Source { get; init; } = "";
    public string? Error { get; init; }

    public string StateLabel =>
        !ApiAuthorized ? "Hidden" :
        IsVisible ? "Visible" : "Hidden";
}
