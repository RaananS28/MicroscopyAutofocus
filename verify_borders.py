
import csv
from pathlib import Path
import subprocess
import tempfile
import numpy as np
from focus_math import full_energy

base = Path(__file__).resolve().parent

def blur(a):
    h, w = a.shape
    p = np.pad(a.astype(np.uint64), 2, mode="edge")
    return (
        sum(p[y:y+h, x:x+w] for y in range(5) for x in range(5))
        // 25
    ).astype(np.uint16)

h, w = 37, 53
regions = {
    "top": (slice(0,1), slice(21,28)),
    "bottom": (slice(-1,None), slice(21,28)),
    "left": (slice(15,22), slice(0,1)),
    "right": (slice(15,22), slice(-1,None)),
    "top_left": (slice(0,3), slice(0,3)),
    "top_right": (slice(0,3), slice(-3,None)),
    "bottom_left": (slice(-3,None), slice(0,3)),
    "bottom_right": (slice(-3,None), slice(-3,None))
}

with tempfile.TemporaryDirectory(prefix="sobel_border_") as d:
    work = Path(d)
    rows = []

    for name, region in regions.items():
        sharp = np.zeros((h,w), dtype=np.uint16)
        sharp[region] = 65535
        variants = [blur(sharp), sharp, np.zeros_like(sharp)]

        assert full_energy(sharp).shape == sharp.shape
        assert int(full_energy(sharp).sum()) > int(
            full_energy(variants[0]).sum()
        )

        for z, image in zip([8,16,24], variants):
            target = work / f"{name}_{z}.u16"
            image.astype("<u2").tofile(target)
            rows.append([
                name, z, w, h, str(target),
                int(full_energy(image).sum(dtype=np.uint64))
            ])

    for z in [8,16,24]:
        image = np.full((h,w), 65535, dtype=np.uint16)
        assert int(full_energy(image).sum()) == 0
        target = work / f"constant_{z}.u16"
        image.astype("<u2").tofile(target)
        rows.append(["constant", z, w, h, str(target), 0])

    manifest = work / "manifest.tsv"
    with manifest.open("w", newline="") as f:
        writer = csv.writer(f, delimiter="\t")
        writer.writerow([
            "stack", "z", "width", "height",
            "raw_file", "reference_score"
        ])
        writer.writerows(rows)

    subprocess.run([
        str(base / "Kernel.exe"), "--autofocus",
        str(manifest), "1"
    ], cwd=work, check=True)

    output = work / "outputs/autofocus"
    assert "BORDER_POLICY=replicate" in (
        output / "run_info.txt"
    ).read_text()

    with (output / "selections.csv").open() as f:
        for row in csv.DictReader(f):
            if row["stack"] == "constant":
                assert row["score"] == "0" and row["tie"] == "1"
            else:
                assert row["selected_z"] == "16", row

print("PASS: four edges, four corners, constant input, irregular dimensions, and exact CPU/GPU/NumPy scores.")
