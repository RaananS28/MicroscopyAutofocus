from focus_math import full_energy
import csv
import io
import re
import zipfile
from pathlib import Path
import numpy as np
import tifffile

root = Path("BloodReportProjectData")
out = Path("prepared")
depths = {8, 16, 24}
groups = {}

def register(name, location, archive=None):
    m = re.search(r"_([a-p]\d{2})_(s\d+)_w1", name.lower())
    z = re.search(r"(?:^|[/\\_])z_(\d+)", str(location).lower())
    if not m or not z:
        return
    depth = int(z.group(1))
    if depth not in depths:
        return
    key = f"{m[1]}_{m[2]}_w1"
    entries = groups.setdefault(key, {})
    # Prefer an extracted image over the same image inside its ZIP.
    if depth not in entries or archive is None:
        entries[depth] = (location, archive)

if not root.is_dir():
    raise SystemExit(f"Folder not found: {root.resolve()}")

print("Scanning your existing dataset...", flush=True)

for p in root.rglob("*"):
    if p.suffix.lower() in (".tif", ".tiff"):
        register(p.name, p)

# ZIPs can be read directly if images have not been extracted.
for archive in sorted(root.glob("*.zip")):
    with zipfile.ZipFile(archive) as zf:
        for name in zf.namelist():
            if name.lower().endswith((".tif", ".tiff")):
                register(Path(name).name, f"{archive}/{name}", archive)

complete = sorted(k for k, images in groups.items()
                  if set(images) == depths)

print(f"Complete matching stacks found: {len(complete)}")
if not complete:
    raise SystemExit(
        "No matching stacks found. Paste one TIFF filename and its folder path."
    )

out.mkdir(exist_ok=True)
rows = []

for key in complete:
    shape = None
    for depth in sorted(depths):
        location, archive = groups[key][depth]
        if archive is None:
            image = tifffile.imread(location)
        else:
            member = str(location)[len(str(archive)) + 1:]
            with zipfile.ZipFile(archive) as zf:
                image = tifffile.imread(io.BytesIO(zf.read(member)))

        if image.ndim != 2 or image.dtype.kind != "u" or image.dtype.itemsize > 2:
            raise ValueError(f"Expected grayscale uint8/uint16: {location}")
        if min(image.shape) < 3 or (shape is not None and image.shape != shape):
            raise ValueError(f"Invalid or mismatched dimensions: {location}")
        shape = image.shape

        score = int(full_energy(image).sum(dtype=np.uint64))

        filename = f"{key}_z{depth:02d}.u16"
        image.astype("<u2").tofile(out / filename)
        rows.append([key, depth, shape[1], shape[0],
                     filename, score, str(location)])

    best = max(rows[-3:], key=lambda row: row[5])
    print(f"{key}: selected z={best[1]}, score={best[5]}", flush=True)

with (out / "manifest.tsv").open("w", newline="", encoding="utf-8") as f:
    writer = csv.writer(f, delimiter="\t")
    writer.writerow(["stack", "z", "width", "height",
                     "raw_file", "reference_score", "source"])
    writer.writerows(rows)

print(f"\nDONE: {len(rows)} images prepared.")
print(f"Manifest: {(out / 'manifest.tsv').resolve()}")
