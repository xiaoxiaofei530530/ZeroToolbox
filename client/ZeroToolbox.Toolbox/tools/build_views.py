"""Build the two genuine launcher pages from the original XAML and code-behind.

The original launcher projects are read-only inputs.  Only the outer Window shell is
replaced; every control, style, event handler and backend remains in each page.
"""
from copy import deepcopy
from pathlib import Path
import re
import sys

from lxml import etree

ROOT = Path(__file__).resolve().parent.parent.parent
WORKSPACE = ROOT.parent
SOURCE = ROOT / "_source"
CLASSIC_SRC = WORKSPACE / "ATASLauncher_Bento"
X_SRC = WORKSPACE / "ATASXLauncher_Bento"
VIEWS = SOURCE / "Views"
XAML_NS = "http://schemas.microsoft.com/winfx/2006/xaml/presentation"
X_NS = "http://schemas.microsoft.com/winfx/2006/xaml"
NS = {"p": XAML_NS, "x": X_NS}
XML_DECL = '<?xml version="1.0" encoding="utf-8"?>\n'

sys.stdout.reconfigure(encoding="utf-8")


def q(ns, name):
    return f"{{{ns}}}{name}"


def find_named_grid(root, row):
    for e in root.iter(q(XAML_NS, "Grid")):
        if e.get("Grid.Row") == row and e.get("Margin") == "24,16,24,16":
            return e
    raise RuntimeError(f"body grid row={row} not found")


def find_modal(root):
    for e in root.iter(q(XAML_NS, "Border")):
        if e.get(q(X_NS, "Name")) == "ModalLayer":
            return e
    raise RuntimeError("ModalLayer not found")


def make_view(label: str, code_name: str, cls_ns: str, src: Path):
    backend_ns = "AtasToolbox.Classic" if label == "Classic" else "AtasToolbox.ATASX"
    view_name = f"{label}LauncherView"

    # ---------------- XAML ----------------
    parser = etree.XMLParser(remove_blank_text=False, remove_comments=False, strip_cdata=False)
    src_root = etree.parse(str(src / "MainWindow.xaml"), parser).getroot()
    old_resources = src_root.find(q(XAML_NS, "Window.Resources"))
    if old_resources is None:
        raise RuntimeError("Window.Resources missing")
    outer_grid = src_root.find(q(XAML_NS, "Grid"))  # root's sole Grid holding the card
    window_card = outer_grid.find(q(XAML_NS, "Border"))
    assert window_card.get(q(X_NS, "Name")) == "WindowCard"
    body_row = [g for g in window_card if isinstance(g.tag, str) and q(XAML_NS, "Grid") == g.tag][0]
    body = find_named_grid(src_root, "1")
    modal = find_modal(src_root)

    view = etree.Element(q(XAML_NS, "UserControl"), nsmap=src_root.nsmap)
    view.set(q(X_NS, "Class"), f"AtasToolbox.Views.{view_name}")
    view.set("Focusable", "False")
    for attr in ("FontFamily", "UseLayoutRounding", "SnapsToDevicePixels"):
        view.set(attr, src_root.get(attr))
    for attr in ("TextOptions.TextFormattingMode", "TextOptions.TextRenderingMode"):
        view.set(attr, src_root.get(attr))
    view.set("Loaded", "MainWindow_Loaded")
    view.set("PreviewKeyDown", "MainWindow_PreviewKeyDown")

    resources_copy = deepcopy(old_resources)
    resources_copy.tag = q(XAML_NS, "UserControl.Resources")
    view.append(resources_copy)

    overlay = etree.SubElement(view, q(XAML_NS, "Grid"))
    body_copy = deepcopy(body)
    body_copy.attrib.pop("Grid.Row", None)
    overlay.append(body_copy)
    modal_copy = deepcopy(modal)
    modal_copy.attrib.pop("Grid.RowSpan", None)
    overlay.append(modal_copy)

    text = etree.tostring(view, encoding="unicode", pretty_print=True)
    (VIEWS / f"{view_name}.xaml").write_text(XML_DECL + text, encoding="utf-8")

    # ---------------- code-behind ----------------
    code = src.joinpath("MainWindow.xaml.cs").read_text(encoding="utf-8-sig")
    code = code.replace("\r\n", "\n")

    def must_replace(pattern, replacement, source=code, count=1, flags=0):
        new, n = re.subn(pattern, replacement, source, flags=flags)
        if n != count:
            raise RuntimeError(f"{label}: pattern {pattern!r} expected {count}, got {n}")
        return new

    code = code.replace("namespace AtasLauncherB", "namespace AtasToolbox.Views")
    code = must_replace(
        r"(using Microsoft\.Win32;\n)",
        r"\1using " + backend_ns + ";\nusing ActivityKind = " + backend_ns + ".ActivityKind;\n",
        code,
    )
    code = must_replace(
        r"public partial class MainWindow : Window",
        f"public partial class {view_name} : UserControl",
        code,
    )
    code = must_replace(r"public MainWindow\(", f"public {view_name}(", code, count=2)
    # Host owns placement.  A page never positions its host window.
    code = code.replace("            PlaceWindowOnWorkArea();\n", "")
    # Remove the original private placement helper.
    code = must_replace(
        r"        // Keep the whole transparent window.*?\n        private void PlaceWindowOnWorkArea\(\)\n        \{.*?\n        \}\n\n",
        "",
        code,
        flags=re.S,
    )
    code = must_replace(
        r"        private void MainWindow_Closing\(object sender, System\.ComponentModel\.CancelEventArgs e\)\n",
        "        public void HandleHostClosing()\n",
        code,
    )
    new_theme = '''        private void ApplyTheme()
        {
            // Each launcher owns an independent palette dictionary.  The host sends
            // its light/dark choice to both pages on every theme change.
            ThemeManager.Apply(Resources, _dark, _runPhase, _pathPhase, _loginPhase);
            RenderActivities();
        }

        public bool IsDarkTheme { get { return _dark; } }

        public void SetDarkTheme(bool dark)
        {
            _dark = dark;
            ApplyTheme();
        }
'''
    code = must_replace(
        r"        private void ApplyTheme\(\)\n        \{.*?\n        \}\n(?=\n        private void RenderPath)",
        new_theme.rstrip("\n"),
        code,
        flags=re.S,
    )
    code = must_replace(
        r"try \{ DragMove\(\); \} catch \{ \}",
        "try { Window host = Window.GetWindow(this); if (host != null) host.DragMove(); } catch { }",
        code,
    )
    code = must_replace(
        r"        private void MinButton_Click\(object sender, RoutedEventArgs e\)\n        \{\n            WindowState = WindowState\.Minimized;\n        \}",
        "        private void MinButton_Click(object sender, RoutedEventArgs e)\n        {\n            Window host = Window.GetWindow(this);\n            if (host != null) host.WindowState = WindowState.Minimized;\n        }",
        code,
    )
    code = must_replace(
        r"        private void CloseButton_Click\(object sender, RoutedEventArgs e\)\n        \{\n            Close\(\);\n        \}",
        "        private void CloseButton_Click(object sender, RoutedEventArgs e)\n        {\n            Window host = Window.GetWindow(this);\n            if (host != null) host.Close();\n        }",
        code,
    )
    code = must_replace(
        r"\n        private void MainWindow_StateChanged.*?\n        private void AutoSwitchButton_Click",
        "\n        private void AutoSwitchButton_Click",
        code,
        flags=re.S,
    )
    code = must_replace(
        r"dialog\.ShowDialog\(this\)",
        "dialog.ShowDialog(Window.GetWindow(this))",
        code,
    )

    # No host-window API or original title-bar control may leak into a page.
    for forbidden in ("Application.Current", "PlaceWindowOnWorkArea", "TitleBar_MouseLeftButtonDown()", "ThemeToggleButton", "WindowShadow", "StateChanged"):
        if forbidden in code:
            raise RuntimeError(f"{label}: forbidden window reference survived: {forbidden}")

    (VIEWS / f"{view_name}.xaml.cs").write_text(code, encoding="utf-8")
    print(f"{label}: generated {view_name}.xaml ({(VIEWS / f'{view_name}.xaml').stat().st_size} bytes), code-behind {(VIEWS / f'{view_name}.xaml.cs').stat().st_size} bytes")


make_view("Classic", "MainWindow", "AtasLauncherB", CLASSIC_SRC)
make_view("X", "MainWindow", "AtasLauncherB", X_SRC)
