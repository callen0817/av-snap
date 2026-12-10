# AV Snap — Revit Add-in (AV Tools)

Native C# Revit add-in for **Autodesk Revit 2024 to Current (2024, 2025, 2026, 2027+)** that provides generic, two-way rigid scan-to-BIM alignment directly inside any Revit project — without requiring pyRevit.

## Shared `AV Tools` Ribbon Integration

Just like [av-tools-xnf](https://github.com/callen0817/av-tools-xnf) (NX Xplode) and [av-tools-orcha](https://github.com/callen0817/av-tools-orcha) (AV Orch):

- **Ribbon Tab:** `AV Tools`
  - If `AV Tools` is already installed on your machine, AV Snap seamlessly adds its **`Snap`** panel to the existing `AV Tools` tab without touching other AV Tools.
  - If `AV Tools` is not yet installed, AV Snap creates the `AV Tools` tab automatically.
- **Legacy Cleanup:** Running `install_revit_addin.bat` automatically removes any older standalone `AV Snap` ribbon manifests or pyRevit extensions (`AVSnap*.addin`, `AV_Snap*.addin`, `AV Snap.extension`, etc.).
- **Panel:** `Snap`
  - **Model to Cloud** — Align one or more Revit Link models to one or more fixed anchor Point Clouds while keeping all selected links locked in exact relative alignment with each other.
  - **Cloud to Model** — Align one or more Point Clouds to the fixed Host Model and/or Revit Link(s) while keeping selected clouds locked together.
  - **Snap Settings** — Generic user preferences (display units, default auto-align preset, Z behavior, section box crop, sampling budgets, pin behavior).

## Supported Revit Versions

| Revit Version | Runtime Target | Compiled Assembly |
| --- | --- | --- |
| Revit 2024 | `.NET Framework 4.8` (`net48`) | `net48\AVTools_Snap.dll` |
| Revit 2025 – 2026 | `.NET 8` (`net8.0-windows`) | `net8.0-windows\AVTools_Snap.dll` |
| Revit 2027+ | `.NET 10` (`net10.0-windows`) | `net10.0-windows\AVTools_Snap.dll` |

## Alignment Methods (Both Directions, Any Project)

All controls and settings are generic and dynamically discover all `PointCloudInstance` and `RevitLinkInstance` elements in the active Revit document:

1. **Auto-Align (360°)** — Samples world-space points directly from the selected Revit point cloud(s) and 3D model/link geometry, performs a global 360° yaw + XY distance-field / translation-voting search (handling arbitrary rotations, large translations, and partial overlap), and refines with multi-scale robust Tukey-weighted ICP. Optional yaw search window, Z elevation mode (`Auto-fit Z`, `Keep current Z`, or `Manual Z offset`), active 3D Section Box crop, and elevation band filter.
2. **Control Points** — Pick 2+ matching point pairs directly in Revit views (`Moving` point → matching `Anchor` point) or enter XYZ coordinates for closed-form rigid yaw + XYZ registration with per-point residuals.
3. **Manual / `.alignment.json` Interop** — Apply explicit `Yaw (° CCW)` and `ΔX / ΔY / ΔZ` around either the shared moving centroid or Project Internal Origin, or import/export `.alignment.json` reports compatible with the **AV Snap Desktop Studio** (automatic SI metres ↔ Revit internal feet conversion and optional matrix inversion).

Every alignment executes inside a single atomic Revit `Transaction` (reversible via **Undo Last Snap** or Revit `Ctrl+Z`) and never moves or unpins anchor elements when anchor protection is enabled.

## Quick Build & Install (Windows)

```powershell
# 1. Build for Revit 2024, 2025-2026, and 2027+ (and run unit tests)
.\build_revit_addin.ps1

# 2. Install into all detected Revit 2024+ versions under [ AV Tools ] -> [ Snap ]
#    (also removes any legacy standalone AV Snap ribbon)
.\install_revit_addin.bat
```

To uninstall only AV Snap (preserving NX Xplode, AV Orch, and any other AV Tools):

```powershell
.\uninstall_revit_addin.bat
```
