"""Генерирует иконку TailSend без внешних изображений."""

from pathlib import Path

from PIL import Image, ImageDraw


SCALE = 4
SIZE = 256


def scaled(points: list[tuple[int, int]]) -> list[tuple[int, int]]:
    return [(x * SCALE, y * SCALE) for x, y in points]


image = Image.new("RGBA", (SIZE * SCALE, SIZE * SCALE), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)

draw.rounded_rectangle(
    (12 * SCALE, 12 * SCALE, 244 * SCALE, 244 * SCALE),
    radius=56 * SCALE,
    fill=(29, 94, 214, 255),
)

# Бумажный самолётик: основной силуэт, светлая складка и хвост.
draw.polygon(
    scaled([(44, 128), (214, 52), (172, 208), (124, 158), (98, 194), (100, 136)]),
    fill=(255, 255, 255, 255),
)
draw.polygon(
    scaled([(100, 136), (124, 158), (140, 121), (172, 208)]),
    fill=(196, 216, 255, 255),
)

image = image.resize((SIZE, SIZE), Image.Resampling.LANCZOS)
assets = Path(__file__).resolve().parent.parent / "src" / "TailSend.App" / "Assets"
assets.mkdir(parents=True, exist_ok=True)
image.save(assets / "TailSend.png")
image.save(
    assets / "TailSend.ico",
    format="ICO",
    sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
)

print(f"Иконка создана: {assets / 'TailSend.ico'}")
