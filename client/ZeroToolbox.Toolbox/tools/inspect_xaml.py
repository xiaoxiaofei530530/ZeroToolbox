import sys
from lxml import etree

sys.stdout.reconfigure(encoding="utf-8")


def desc(e):
    tag = etree.QName(e).localname
    attrs = []
    for k, v in e.attrib.items():
        lk = etree.QName(k).localname
        if lk in ("Name", "Row", "Column", "RowSpan", "ColumnSpan", "Grid.RowSpan", "Grid.Row", "Grid.ColumnSpan", "Grid.Column", "Margin", "ZIndex", "Panel.ZIndex", "Visibility", "Width", "Height", "Style"):
            attrs.append(lk + "=" + v)
    txt = (e.text or "").strip()
    if len(txt) > 40:
        txt = txt[:40] + "..."
    return f"{tag}[{' '.join(attrs)}]" + (f" text={txt!r}" if txt else "")


def dump(e, indent=0, maxdepth=6):
    if not isinstance(e.tag, str):
        return
    print("  " * indent + desc(e) + f" ({len(e)})")
    if indent >= maxdepth:
        return
    for c in e:
        if isinstance(c.tag, str) and not etree.QName(c).localname.startswith("."):
            dump(c, indent + 1, maxdepth)


for label, path in [
    ("Classic", r"E:\DeepSeek\软件\ATASLauncher_Bento\MainWindow.xaml"),
    ("X", r"E:\DeepSeek\软件\ATASXLauncher_Bento\MainWindow.xaml"),
]:
    root = etree.parse(path).getroot()
    print("=====", label)
    dump(root[-1], 0, 6)
    r = root.find("{http://schemas.microsoft.com/winfx/2006/xaml/presentation}Grid")
    print("--- root Grid children", len(r))
    for i, c in enumerate(r):
        if isinstance(c.tag, str):
            print(i, desc(c), len(c))
            for j, g in enumerate(c):
                if isinstance(g.tag, str):
                    print("   ", j, desc(g), len(g))
                    for k, h in enumerate(g):
                        if isinstance(h.tag, str):
                            print("        ", k, desc(h), len(h))
