"""Draws every coin icon in one style from the original marks in brand/coin-icons/original.

    python scripts/make-coin-icons.py        (needs Pillow and numpy)

One flat circle in the coin's own colour, and its mark in white at one size. The originals were a mix of
circles and rounded squares with bevels and rims. The colour is the one people know the coin by, taken down
only as far as the white mark needs to stay readable on it: muted further, Bitcoin came out brown.
"""
import colorsys
import os

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SOURCE = os.path.join(ROOT, 'brand', 'coin-icons', 'original')
TARGET = os.path.join(ROOT, 'desktop', 'src', 'Umbrella.Wallet.App', 'Assets', 'coins')
SIZE = 256

# The colour each coin is recognised by.
COLOUR = {
    'BTC': '#F7931A', 'ETH': '#627EEA', 'LTC': '#345D9D', 'DOGE': '#C2A633', 'TRX': '#EF0027', 'SOL': '#8B5CF6',
    'TON': '#0098EA', 'ADA': '#2A5ED9', 'XMR': '#F26822', 'USDT': '#26A17B', 'USDC': '#2775CA', 'BNB': '#F3BA2F',
    'MATIC': '#8247E5', 'AVAX': '#E84142', 'FTM': '#1969FF', 'CRO': '#103F68', 'XRP': '#3A4048', 'DOT': '#E6007A',
    'BCH': '#0AC18E', 'ZEC': '#ECB244', 'LINK': '#2A5ADA', 'UNI': '#FF007A', 'XLM': '#3A3F4C', 'ATOM': '#4B5075',
    'NEAR': '#00B07A', 'XNO': '#209CE9', 'DCR': '#2970FF',
}
# How the mark is told apart from its background in the original: light on colour (most), or by these.
DARK_MARK = {'DOT'}          # black on white
BRIGHT_MARK = {'BNB'}         # coloured mark on a near-black plate


MARK_CONTRAST = 2.3   # white on Bitcoin's own orange


def contrast_with_white(rgb):
    """WCAG contrast of white on this colour."""
    r, g, b = (c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in rgb)
    return 1.05 / (0.2126 * r + 0.7152 * g + 0.0722 * b + 0.05)


def disc_colour(hex_colour):
    rgb = tuple(int(hex_colour[i:i + 2], 16) / 255 for i in (1, 3, 5))
    h, l, s = colorsys.rgb_to_hls(*rgb)
    s = min(s, 0.88)                  # nothing neon beside the wallet's one blue
    if s < 0.25:                      # the greys and navies, light enough to stand off a dark card
        l = max(l, 0.32)
    while contrast_with_white(colorsys.hls_to_rgb(h, l, s)) < MARK_CONTRAST:
        l -= 0.005
    return tuple(int(round(c * 255)) for c in colorsys.hls_to_rgb(h, l, s))


def ramp(x, low, high):
    return np.clip((x - low) / (high - low), 0.0, 1.0)


def mark_of(symbol, image):
    """The mark as an alpha mask, cut from the middle of the original (its rim and bevel are outside)."""
    a = np.asarray(image.convert('RGBA').resize((512, 512), Image.LANCZOS)).astype(float) / 255
    rgb, alpha = a[..., :3], a[..., 3]
    if symbol in DARK_MARK:
        # the black letter and its coloured dot, on a white disc
        mask = np.maximum(ramp(-rgb.max(axis=2), -0.45, -0.2), ramp(rgb.max(axis=2) - rgb.min(axis=2), 0.4, 0.6))
    elif symbol in BRIGHT_MARK:
        mask = ramp(rgb.max(axis=2), 0.42, 0.66)
    else:
        whiteness = rgb.min(axis=2)
        # relative to the background around the middle, so a pale background does not count as mark
        base = np.percentile(whiteness[96:416, 96:416], 30)
        # Ether's diamond is drawn in shades: every facet counts, the darker ones included.
        low = base + 0.06 if symbol == 'ETH' else max(0.45, base + 0.18)
        mask = ramp(whiteness, low, min(0.97, low + (0.10 if symbol == 'ETH' else 0.22)))
    mask *= alpha
    yy, xx = np.mgrid[0:512, 0:512]
    inside = ramp(-np.hypot(xx - 255.5, yy - 255.5), -190, -184)
    return Image.fromarray((mask * inside * 255).astype(np.uint8))


def solana_bars():
    """Solana's three slanted bars, drawn: cut from their gradient they came out ragged."""
    mask = Image.new('L', (512, 512), 0)
    d = ImageDraw.Draw(mask)
    for top, leans_right in ((120, True), (220, False), (320, True)):
        if leans_right:
            d.polygon([(158, top), (440, top), (354, top + 72), (72, top + 72)], fill=255)
        else:
            d.polygon([(72, top), (354, top), (440, top + 72), (158, top + 72)], fill=255)
    return mask


def icon(symbol):
    if symbol == 'SOL':
        mask = solana_bars()
    else:
        mask = mark_of(symbol, Image.open(os.path.join(SOURCE, symbol + '.png')))
    box = mask.point(lambda v: 255 if v > 96 else 0).getbbox()
    if box is None:
        raise SystemExit(f'{symbol}: no mark found')
    mark = mask.crop(box)
    # one optical size: the longer side is 56% of the disc, drawn at 4x and scaled down for clean edges
    canvas = SIZE * 4
    scale = canvas * 0.56 / max(mark.size)
    mark = mark.resize((max(1, round(mark.width * scale)), max(1, round(mark.height * scale))), Image.LANCZOS)
    mark = mark.filter(ImageFilter.GaussianBlur(1.2)).point(lambda v: int(np.clip((v - 96) * 2.0 + 64, 0, 255)))

    disc = Image.new('RGBA', (canvas, canvas), (0, 0, 0, 0))
    ImageDraw.Draw(disc).ellipse([0, 0, canvas - 1, canvas - 1], fill=disc_colour(COLOUR[symbol]) + (255,))
    white = Image.new('RGBA', mark.size, (255, 255, 255, 255))
    disc.paste(white, ((canvas - mark.width) // 2, (canvas - mark.height) // 2), mark)
    return disc.resize((SIZE, SIZE), Image.LANCZOS)


for name in sorted(COLOUR):
    icon(name).save(os.path.join(TARGET, name + '.png'))
print(len(COLOUR), 'icons')
