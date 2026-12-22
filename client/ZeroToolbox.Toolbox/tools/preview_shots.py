from PIL import Image
from pathlib import Path
p=Path(r"E:\DeepSeek\软件\ATAS工具箱_经典顶栏成品\验证\screenshots")
out=p/"preview"; out.mkdir(exist_ok=True)
for f in sorted(p.glob("*.png")):
    im=Image.open(f).convert("RGBA")
    print(f.name, im.size, im.getbbox(), im.getpixel((0,0)), im.getpixel((580,390)), im.getpixel((30,30)))
    bg=Image.new("RGBA",im.size,(194,207,222,255))
    bg.alpha_composite(im)
    bg.convert("RGB").save(out/(f.stem+".jpg"),quality=93,subsampling=0)