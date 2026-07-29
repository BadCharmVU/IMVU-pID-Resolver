# IMVU pID RESOLVER

Windows desktop utility for mapping **IMVU product derivation lineage** (pID parent and child chains).

## Purpose

**IMVU pID RESOLVER** is a **creator companion** tool. It is intended for legitimate product creators who need to **quickly gather product IDs (pIDs)** related to **unauthorized copies, derivatives, or other misuse of their work**, so those IDs can be documented, reviewed, and reported through proper channels.

It is **not** a general-purpose scraping tool, bulk harvesting utility, or a means to target unrelated creators or products. Please use it **only for your own products and legitimate lineage review** related to infringement or documentation of your catalog.

If you are not a creator investigating derivation of **your** work, this app is not designed for you.

---

## What it does

Given a product ID (pID), the app can:

1. **Find First Parent** — walk upward from a product to its derivation ancestors (including many hidden products) until the first / root product.
2. **Scan Tree (Quick)** — list **visible** products derived from a pID (fast API + catalog path).
3. **Extended (Hidden)** — optional slow search for **hidden** children that the public catalog does not list (can take a long time).

Results can be copied or saved as a comma-separated pID list for review and documentation.

---

## Requirements

- Windows 10/11
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) only if you use a framework-dependent build  
  (GitHub release zip is self-contained and does not require a separate runtime install.)

---

## Download

See [Releases](https://github.com/BadCharmVU/IMVU-pID-Resolver/releases) for the latest Windows x64 package.

1. Download the `IMVUpIDResolver-v*-win-x64.zip` asset  
2. Unzip  
3. Run `IMVUpIDResolver.exe`

---

## Features

- Dark desktop UI (WPF)
- Parent-chain walk with support for many hidden products (API + package metadata)
- Quick visible descendant scan (near-instant for typical cases)
- Optional extended scan for hidden descendants (user-confirmed; long-running)
- Result table: Depth, pID, Parent, State (Visible/Hidden), Name, Status
- Always-visible results scrollbar; layout that keeps sections usable on resize
- Click a row to copy that pID
- **Copy pID's** / **Save List** (comma + space separated `.txt`)
- In-app update check against GitHub Releases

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
3. Run **Scan Tree (Quick)** for visible children
4. Optionally run **Extended (Hidden)** if you still need hidden children — expect a long wait

---

## Build from source

```powershell
cd IMVU-pID-Resolver
dotnet build -c Release
dotnet run -c Release
```

Publish (self-contained single-file):

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish
```

Local cleanup (keeps Release test build + versioned zips under `release\`):

```powershell
.\scripts\Clean-Stale.ps1
```

---

## Notes

- Public catalog data does not always include full hidden derivation trees.
- Extended scanning probes higher product IDs only (derived products always receive a higher pID than their parent).
- The app does not install or keep product asset files on disk for normal use; package metadata may be read in memory when resolving hidden parents/children.
- Use at your own risk. Respect IMVU’s terms of service and applicable law.

---

## Intended use & responsibility

This project is maintained as a **creator companion** for **defensive documentation** of product lineage—especially when tracking unauthorized derivatives of a creator’s own catalog.

**Do not** use it to harass others, to mass-collect unrelated pIDs, or for any purpose other than legitimate creator workflow and documentation.

---

## License

Use at your own risk. Intended for legitimate creator lineage review and documentation of one’s own products.
