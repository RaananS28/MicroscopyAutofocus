import csv
from pathlib import Path
import numpy as np
import tifffile

root = Path("outputs/autofocus")
prepared = Path("prepared")
destination = root / "selected"
destination.mkdir(exist_ok=True)

def read(path, delimiter=","):
    with path.open(newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f, delimiter=delimiter))

if "STATUS=PASS" not in (root / "run_info.txt").read_text():
    raise SystemExit("Autofocus run did not pass validation.")

manifest = read(prepared / "manifest.tsv", "\t")
selections = [
    r for r in read(root / "selections.csv")
    if r["method"] == "naive"
]
lookup = {(r["stack"], int(r["z"])): r for r in manifest}

records = []
for selection in selections:
    stack = selection["stack"]
    z = int(selection["selected_z"])
    row = lookup[stack, z]

    image = np.fromfile(
        prepared / row["raw_file"], dtype="<u2"
    ).reshape(int(row["height"]), int(row["width"]))

    output = destination / f"{stack}_selected_z{z:02d}.tif"
    tifffile.imwrite(output, image, photometric="minisblack")

    records.append({
        "stack": stack,
        "selected_z": z,
        "focus_score": selection["score"],
        "matches_nominal_z16": int(z == 16),
        "saved_image": str(output)
    })

if not records:
    raise SystemExit("No naive CUDA selections found.")

with (root / "selected_images.csv").open(
    "w", newline="", encoding="utf-8"
) as f:
    writer = csv.DictWriter(f, fieldnames=list(records[0]))
    writer.writeheader()
    writer.writerows(records)

print(f"Saved {len(records)} selected captures.")
print("Original 16-bit intensities preserved.")
print(f"Images: {destination.resolve()}")
print(f"Index: {(root / 'selected_images.csv').resolve()}")
