"""Draws the logo of the start screen: the cube of the app icon and the name on the tiles of the pause menu.

    python Docs/Tools/make_splash_logo.py [file.png]     (without a file: Assets/Art/SplashLogo.png)

The tiles repeat the array Logo of HudController.Menu.cs and the sizes of .logo__tile in Hud.uss: change them together.
"""
import math
import os
import sys

from PIL import Image, ImageChops, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(ROOT, "Assets", "Art")
WIDTH = 2048  # of the finished picture: sharp on a 4K screen
SMOOTH = 3    # drawn this much larger, then scaled down
TILE, GAP, RADIUS, EDGE, LETTER = 74, 6, 10, 7, 50  # Hud.uss, in its pixels
RIM = (244, 241, 234)

GRASS = ((108, 195, 90), (62, 127, 51), (23, 58, 16))
SAND = ((226, 210, 156), (168, 149, 94), (74, 61, 23))
STONE = ((158, 162, 168), (95, 98, 104), (36, 39, 44))
WATER = ((93, 147, 208), (35, 74, 120), (14, 36, 64))
SNOW = ((238, 242, 245), (174, 184, 194), (58, 69, 82))
WOOD = ((160, 124, 78), (94, 68, 41), (42, 28, 12))
GOLD = ((242, 179, 61), (185, 127, 22), (42, 26, 0))
NAME = [("I", GRASS, -4, 0), ("N", SAND, 3, -6), ("F", STONE, -2, 0), ("I", WATER, 5, -10), ("N", SNOW, -3, 0),
        ("I", WOOD, 2, -4), ("T", GOLD, -5, -12), ("I", GRASS, 4, 0), ("L", STONE, -2, -6), ("E", SAND, 3, 0)]


def name(scale):
    """The word, each letter on its tilted tile."""
    pad = 20  # room for tilt and lift
    word = Image.new("RGBA", (round((len(NAME) * (TILE + GAP) - GAP + 2 * pad) * scale), round((TILE + 2 * pad) * scale)))
    font = ImageFont.truetype(os.path.join(ART, "Fonts", "LilitaOne-Regular.ttf"), LETTER * scale)
    size = round((TILE + 2 * pad) * scale)
    for i, (letter, (face, edge, ink), tilt, lift) in enumerate(NAME):
        tile = Image.new("RGBA", (size, size), (*edge, 0))
        draw = ImageDraw.Draw(tile)
        low, high = pad * scale, (pad + TILE) * scale
        draw.rounded_rectangle((low, low, high, high), RADIUS * scale, fill=edge)
        draw.rounded_rectangle((low, low, high, high - EDGE * scale), RADIUS * scale, fill=face)
        left, top, right, bottom = draw.textbbox((0, 0), letter, font=font)
        draw.text(((size - left - right) / 2, (size - EDGE * scale - top - bottom) / 2), letter, font=font, fill=ink)
        tile = tile.rotate(-tilt, Image.Resampling.BICUBIC)  # the menu turns clockwise
        word.alpha_composite(tile, (round(i * (TILE + GAP) * scale), max(0, round((lift + 6) * scale))))
    return word.crop(word.getbbox())


def cube(height):
    """The cube of the app icon, with the two notches at its upper corners closed."""
    icon = Image.open(os.path.join(ART, "AppIcon.png")).convert("RGBA")
    ink = icon.getpixel((512, 760))
    draw = ImageDraw.Draw(icon)
    for y in (90, 180):
        draw.polygon([(505, y), (512, y - 3), (519, y), (512, y + 14)], fill=ink)
    icon = icon.crop(icon.getbbox())
    return icon.resize((round(icon.width * height / icon.height), round(height)), Image.Resampling.LANCZOS)


def rimmed(image, width):
    """A light rim of the same width all around the shape: the dark outline would be lost on the dark background."""
    size = (image.width + 2 * width, image.height + 2 * width)
    shape, grown = image.getchannel("A"), Image.new("L", size)
    for i in range(180):
        angle = math.tau * i / 180
        moved = Image.new("L", size)
        moved.paste(shape, (round(width + width * math.cos(angle)), round(width + width * math.sin(angle))))
        grown = ImageChops.lighter(grown, moved)
    rim = Image.new("RGBA", size, (*RIM, 0))
    rim.putalpha(grown)
    rim.alpha_composite(image, (width, width))
    return rim


def logo():
    scale = WIDTH / 794 * SMOOTH  # the word is about 794 of the menu's pixels wide
    word, block = name(scale), rimmed(cube(330 * scale), round(7 * scale))
    gap = round(26 * scale)
    full = Image.new("RGBA", (max(word.width, block.width), block.height + gap + word.height))
    full.alpha_composite(block, ((full.width - block.width) // 2, 0))
    full.alpha_composite(word, ((full.width - word.width) // 2, block.height + gap))
    edge = 8  # clear, so that filtering never cuts the outline
    inner = full.resize((WIDTH - 2 * edge, round(full.height * (WIDTH - 2 * edge) / full.width)), Image.Resampling.LANCZOS)
    done = Image.new("RGBA", (WIDTH, inner.height + 2 * edge), (*RIM, 0))
    done.paste(inner, (edge, edge))
    return done


if __name__ == "__main__":
    logo().save(sys.argv[1] if len(sys.argv) > 1 else os.path.join(ART, "SplashLogo.png"))
