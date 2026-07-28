# IMVU pID RESOLVER

Windows desktop utility for IMVU **product derivation lineage**.

Given a product ID (pID), the app can:

1. **Find First Parent** — walk upward from a product to its derivation ancestors (including many hidden products) until the first / root product.
2. **Scan Tree (Quick)** — list **visible** products derived from a pID using the public catalog (fast).
3. **Extended (Hidden)** — optional slow search for **hidden** children that the public catalog does not list (can take a long time).

Results can be copied or saved as a comma-separated pID list for review and documentation.

---

## Requirements

- Windows 10/11
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (if using the framework-dependent build)

---

## Download

See [Releases](https://github.com/BadCharmVU/IMVU-pID-Resolver/releases) for the latest setup or zip package.

---

## Features

- Dark desktop UI (WPF)
- Parent-chain walk with support for many hidden products (API + package metadata)
- Quick visible descendant scan (catalog)
- Optional extended scan for hidden descendants (user-confirmed; long-running)
- Result table: Depth, pID, Parent, State (Visible/Hidden), Name, Status
- Click a row to copy that pID
- **Copy pID's** / **Save List** (comma + space separated `.txt`)

---

## How to use

### Find the original / first product

1. Select **Find First Parent**
2. Enter a product ID (including a hidden one)
3. Start the scan
4. The last item in the chain is typically the first / root product

### List derivations under a product

1. Select **Scan Tree**
2. Enter the product ID
3. Run **Scan Tree (Quick)** for visible catalog children
4. Optionally run **Extended (Hidden)** if you need hidden children — expect a long wait

---

## Build from source

```powershell
cd IMVU-pID-Resolver
dotnet build -c Release
dotnet run -c Release
```

Publish:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish
```

---

## Notes

- Public catalog data does not always include full hidden derivation trees.
- Extended scanning probes higher product IDs only (derived products always receive a higher pID than their parent).
- The app does not install or keep product asset files on disk for normal use; package metadata may be read in memory when resolving hidden parents/children.

---

## License

Use at your own risk. Intended for legitimate product lineage review and documentation.
