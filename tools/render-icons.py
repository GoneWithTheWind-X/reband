#!/usr/bin/env python3
"""Renders the tray frames in assets/icons from the three vector icons in assets/source.

Needs rsvg-convert (librsvg). The PNGs are committed, so building Reband does not need this script;
run it only after changing the artwork:   python3 tools/render-icons.py
"""
import os, re, subprocess, tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC, OUT = os.path.join(ROOT, "assets", "source"), os.path.join(ROOT, "assets", "icons")
TRAY_SIZES = [16, 20, 24, 28, 32, 40, 48, 64]      # 100 % to 400 % display scaling
LARGE_SIZES = [128, 256]                            # application icon and setup window (green only)
FAINT = "0.35"

def fade(svg, ids):
    """Makes the shapes with these ids faint."""
    for i in ids:
        svg = svg.replace('<path id="%s" fill="#ffffff"' % i, '<path id="%s" fill="#ffffff" fill-opacity="%s"' % (i, FAINT))
    return svg

def lighten(svg, amount):
    """Mixes the badge gradient with white (the success pulse)."""
    def mix(m):
        rgb = [int(m.group(1)[k:k + 2], 16) for k in (0, 2, 4)]
        return 'stop-color="#%02x%02x%02x"' % tuple(round(c + (255 - c) * amount) for c in rgb)
    return re.sub(r'stop-color="#([0-9a-f]{6})"', mix, svg)

def frames():
    amber = open(os.path.join(SRC, "amber.svg")).read()
    green = open(os.path.join(SRC, "green.svg")).read()
    grey = open(os.path.join(SRC, "grey.svg")).read()
    return {
        "amber-0": fade(amber, ["arc1", "arc2", "arc3"]),      # reconnecting: the arcs light up one after another
        "amber-1": fade(amber, ["arc2", "arc3"]),
        "amber-2": fade(amber, ["arc3"]),
        "amber-3": amber,
        "green": green,                                         # on 5 GHz
        "green-lite": lighten(green, 0.40),                     # pulse after a successful repair
        "grey": grey,                                           # connected, not on 5 GHz
        "grey-dim": fade(grey, ["arc1", "arc2", "arc3", "dot"]),  # not connected
    }

def main():
    os.makedirs(OUT, exist_ok=True)
    for old in os.listdir(OUT):
        if old.endswith(".png"):
            os.remove(os.path.join(OUT, old))
    count = 0
    with tempfile.TemporaryDirectory() as tmp:
        for name, svg in frames().items():
            path = os.path.join(tmp, name + ".svg")
            open(path, "w").write(svg)
            for size in TRAY_SIZES + (LARGE_SIZES if name == "green" else []):
                subprocess.run(["rsvg-convert", "-w", str(size), "-h", str(size), path,
                                "-o", os.path.join(OUT, "%s-%d.png" % (name, size))], check=True)
                count += 1
    print("rendered %d images into %s" % (count, OUT))

if __name__ == "__main__":
    main()
