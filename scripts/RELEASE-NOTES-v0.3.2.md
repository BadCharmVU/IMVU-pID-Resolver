# IMVU pID RESOLVER v0.3.2

## Purpose

**IMVU pID RESOLVER** is a **creator companion** for legitimate product creators.

It is built to help you **quickly gather product IDs (pIDs)** connected to **unauthorized copies, derivatives, or other misuse of your own work**, so you can document those IDs and take appropriate next steps (review, reporting, and catalog hygiene).

This release is **not** intended as a general-purpose scraper, a bulk harvesting tool, or a way to target unrelated creators or products. Please use it only for **your own catalog** and legitimate lineage documentation.

---

## What’s new in v0.3.2

- **Faster Scan Tree (Quick)** — visible children typically appear in a few seconds (chunked API probe + early stop), not a minute-long grind
- Product **names restored** on Quick Tree results
- **UI polish** — readable pID field, aligned action buttons, always-visible results scrollbar, sections protected from being resized off-screen
- Results area keeps a **minimum of header + 3 rows** and grows with the window
- **Extended (Hidden)** label restored for the optional slow path
- Layout persistence without locking a fixed max height on results

---

## Download

Use **`IMVUpIDResolver-v0.3.2-win-x64.zip`** (self-contained, Windows x64).

1. Unzip the archive
2. Run `IMVUpIDResolver.exe`

No separate .NET install is required for this package.

---

## Capabilities

| Mode | Use |
|------|-----|
| **Find First Parent** | Walk upward to the first/root product (including many hidden parents) |
| **Scan Tree (Quick)** | List visible children under a pID (fast) |
| **Extended (Hidden)** | Optional slow search for hidden children (confirm before running) |

Copy or save comma-separated pID lists from **Discovered pID's**.

---

## Responsibility

Use this tool **responsibly and lawfully**. It is meant for **defensive creator documentation** of derivation lineage—especially when tracking unauthorized derivatives of **your** products.

Do not use it to harass others, to mass-collect unrelated pIDs, or for any purpose outside legitimate creator workflow.

---

## Notes

- Extended (Hidden) scans can take a long time; only run them when you need that depth.
- Public catalog data is incomplete for some trees; Quick uses API probing above the parent pID.
- Use at your own risk. Respect IMVU’s terms of service and applicable law.
