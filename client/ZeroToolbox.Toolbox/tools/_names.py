import re
from pathlib import Path
root=Path(r"E:\DeepSeek\软件\ATAS工具箱_经典顶栏成品\_source\Views")
for f in root.glob("*.xaml"):
    txt=f.read_text(encoding="utf-8")
    names=re.findall(r'x:Name="([^"]+)"',txt)
    print(f.name,len(names),", ".join(names))