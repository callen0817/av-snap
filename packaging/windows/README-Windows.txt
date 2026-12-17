========================================================================
                        AV SNAP — WINDOWS DESKTOP
               Artificial Vision | Spatial Alignment Studio
========================================================================

AV Snap is a free, standalone Windows 64-bit desktop application for
scan-to-BIM and point-cloud rigid alignment. No Autodesk Revit
installation, Python environment, or internet connection is required.

WORKFLOW
--------
  Import -> Align -> Review -> Approve -> Export

Original point clouds and BIM models are never overwritten.

SUPPORTED FORMATS
-----------------
  Input:  E57, LAS, LAZ, PLY, PCD, XYZ, PTS, IFC
  Export: Native E57, LAS/LAZ, IFC (preserving original entities/GUIDs),
          PLY, PCD, XYZ, plus a structured .alignment.json report.

  Note: For Revit (.rvt) or ReCap (.rcp/.rcs) workflows directly inside
  Autodesk Revit 2024-current, download the separate free AV Snap Revit
  Add-In under AV Tools at https://artificialviz.com/av-suite/av-tools.
  Transform reports (.alignment.json) are interoperable between the
  AV Snap Windows desktop app and the AV Snap Revit add-in.

QUICK START
-----------
  - Installer edition: Launch "AV Snap" from the Start Menu or Desktop
    shortcut. Uninstall cleanly anytime from Windows Settings -> Apps.
  - Portable ZIP edition: Extract the entire folder and double-click
    AV_Snap.exe. Keep the _internal folder alongside AV_Snap.exe.

SYSTEM REQUIREMENTS
-------------------
  - Windows 10 or Windows 11 (64-bit x64)
  - OpenGL-capable graphics driver (for the 3D viewport and point picking)

LOGS & SUPPORT
--------------
  Logs are written to:
    %LOCALAPPDATA%\ArtificialVision\AVSnap\logs

  Website: https://artificialviz.com/av-suite/av-snap
  Source:  https://github.com/callen0817/av-snap
