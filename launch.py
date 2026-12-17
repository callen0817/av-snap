"""Offline launcher: dependency installation belongs to setup, never startup."""
import os
import sys
import tempfile


def _is_headless():
    return (
        os.environ.get('AV_SNAP_HEADLESS') == '1'
        or os.environ.get('QT_QPA_PLATFORM', '').lower() == 'offscreen'
        or '--smoke-test' in sys.argv
    )


def _ensure_streams():
    """Windowed (console=False) Windows executables start with stdout/stderr set to None."""
    if sys.stdout is None:
        sys.stdout = open(os.devnull, 'w', encoding='utf-8')
    if sys.stderr is None:
        sys.stderr = open(os.devnull, 'w', encoding='utf-8')


def main():
    _ensure_streams()
    if len(sys.argv)>1 and sys.argv[1]=='--version':
        from src import __version__
        print(f'AV Snap {__version__}',flush=True); return 0
    if len(sys.argv)>1 and sys.argv[1]=='--e57-worker':
        from src.e57_worker import main as run
        run(sys.argv[2:]); return 0
    if len(sys.argv)>1 and sys.argv[1]=='--desktop-worker':
        from src.desktop_worker import main as run
        run(sys.argv[2:]); return 0
    try:
        # On Windows, Open3D's native pybind extension must initialize before PyQt5 loads its bundled CRT/OpenGL DLLs.
        import open3d  # noqa: F401
        from PyQt5.QtCore import Qt,QTimer
        from PyQt5.QtWidgets import QApplication
        QApplication.setAttribute(Qt.AA_EnableHighDpiScaling,True)
        QApplication.setAttribute(Qt.AA_UseHighDpiPixmaps,True)
        app=QApplication(sys.argv)
        app.setApplicationName('AV Snap'); app.setOrganizationName('Artificial Vision')
        from src.theme import BrandSplash
        splash=BrandSplash(); splash.show(); splash.status('Loading geometry engine…'); app.processEvents()
        from src.main_gui import MainWindow
        splash.status('Preparing alignment studio…'); app.processEvents()
        window=MainWindow(); window.show(); splash.finish(window)
        if '--smoke-test' in sys.argv:
            def verify():
                try:
                    assert window.windowTitle().startswith('AV Snap')
                    assert not window.btn_export.isEnabled()
                    assert not window.btn_approve.isEnabled()
                    default_shot = os.path.join(tempfile.gettempdir(), 'av-snap-smoke.png')
                    window.grab().save(os.environ.get('AV_SNAP_SCREENSHOT', default_shot))
                    print('PASS packaged/startup GUI smoke',flush=True)
                    app.exit(0)
                except Exception:
                    import traceback
                    traceback.print_exc(); app.exit(1)
            QTimer.singleShot(300,verify)
        return app.exec_()
    except Exception as error:
        import traceback
        traceback.print_exc()
        message=f'AV Snap could not start: {error}\nInstall requirements.txt in your virtual environment, then retry. No packages are installed during launch.'
        if _is_headless():
            print(message,file=sys.stderr)
        else:
            try:
                from PyQt5.QtWidgets import QApplication,QMessageBox
                app=QApplication.instance() or QApplication(sys.argv)
                QMessageBox.critical(None,'AV Snap startup error',message)
            except Exception:
                print(message,file=sys.stderr)
        return 1

if __name__=='__main__':
    sys.exit(main())
