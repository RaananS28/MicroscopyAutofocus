import csv
import os
from pathlib import Path
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

root = Path("outputs/autofocus")
manifest = Path("prepared/manifest.tsv")

def read(path, delimiter=","):
    with path.open(newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f, delimiter=delimiter))

if "STATUS=PASS" not in (root / "run_info.txt").read_text():
    raise SystemExit("The autofocus run did not finish successfully.")

rows = read(manifest, "\t")
scores = read(root / "scores.csv")
timings = read(root / "timings.csv")
selections = read(root / "selections.csv")

if any(r["valid"] != "1" for r in scores):
    raise SystemExit("Score validation failed.")

lookup = {(r["stack"], int(r["z"])): r for r in rows}
best = {
    r["stack"]: int(r["selected_z"])
    for r in selections if r["method"] == "cpu"
}

def load(stack, z):
    r = lookup[stack, z]
    return np.fromfile(
        manifest.parent / r["raw_file"], dtype="<u2"
    ).reshape(int(r["height"]), int(r["width"]))

def sobel_energy(image):
    a = image.astype(np.int64)
    gx = (-a[:-2, :-2] + a[:-2, 2:]
          - 2*a[1:-1, :-2] + 2*a[1:-1, 2:]
          - a[2:, :-2] + a[2:, 2:])
    gy = (-a[:-2, :-2] - 2*a[:-2, 1:-1] - a[:-2, 2:]
          + a[2:, :-2] + 2*a[2:, 1:-1] + a[2:, 2:])
    return np.log1p(gx*gx + gy*gy)

for stack in sorted(best):
    group = sorted(
        [r for r in scores if r["stack"] == stack],
        key=lambda r: int(r["z"])
    )
    zs = [int(r["z"]) for r in group]
    images = [load(stack, z) for z in zs]
    energies = [sobel_energy(a) for a in images]
    values = np.array(
        [int(r["cpu_score"]) for r in group], dtype=float
    )

    fig = plt.figure(figsize=(16, 8), constrained_layout=True)
    grid = fig.add_gridspec(2, len(zs) + 1)

    # Shared display scales within this stack.
    # Scoring still uses untouched original intensities.
    image_max = max(1, max(int(a.max()) for a in images))
    energy_max = max(1, max(float(a.max()) for a in energies))

    for j, z in enumerate(zs):
        selected = z == best[stack]
        ax = fig.add_subplot(grid[0, j])
        ax.imshow(images[j], cmap="gray", vmin=0, vmax=image_max)
        ax.set_title(
            f"z={z}" + (" — SELECTED" if selected else "")
            + f"\nScore: {int(values[j]):,}",
            color="green" if selected else "black"
        )
        ax.axis("off")

        ax = fig.add_subplot(grid[1, j])
        ax.imshow(
            energies[j], cmap="magma", vmin=0, vmax=energy_max
        )
        ax.set_title("Sobel energy: log display")
        ax.axis("off")

    ax = fig.add_subplot(grid[:, -1])
    ax.axvspan(11, 23, color="green", alpha=.12,
               label="Dataset acceptable range")
    ax.axvline(16, color="gray", linestyle=":",
               label="Nominal reference")
    normal = values / max(1, values.max())
    ax.plot(zs, normal, "o-", color="steelblue")
    selected_index = zs.index(best[stack])
    ax.scatter(
        [best[stack]], [normal[selected_index]],
        color="green", s=90, zorder=5
    )
    ax.set(
        xlabel="Focus-depth index z",
        ylabel="Score / maximum score",
        title="Measured focus scores"
    )
    ax.set_xticks(zs)
    ax.legend(fontsize=8)

    fig.suptitle(
        f"{stack} | Original captures above; Sobel energy below\n"
        "Green marks the algorithm's selection, not confirmed correctness."
    )
    fig.savefig(root / f"review_{stack}.png", dpi=150)
    plt.close(fig)

methods = ["cpu", "naive", "tiled"]
compute, total = [], []

for method in methods:
    group = [r for r in timings if r["method"] == method]
    compute.append(np.median([float(r["compute_ms"]) for r in group]))
    total.append(np.median([float(r["total_ms"]) for r in group]))

fig, ax = plt.subplots(figsize=(9, 5), constrained_layout=True)
x = np.arange(3)
bars1 = ax.bar(x-.2, compute, .4, label="Sobel + reduction")
bars2 = ax.bar(x+.2, total, .4, label="Including GPU transfers")
ax.bar_label(bars1, fmt="%.3f", fontsize=9)
ax.bar_label(bars2, fmt="%.3f", fontsize=9)
ax.set_xticks(x, ["Your CPU", "Your naive CUDA", "Your tiled CUDA"])
ax.set(
    ylabel="Milliseconds per image",
    title="Median of per-image median times\nFile loading and allocation excluded"
)
ax.legend()
fig.savefig(root / "benchmark.png", dpi=150)
plt.close(fig)

print(f"\nFigures saved in: {root.resolve()}")
for i, method in enumerate(methods):
    print(
        f"{method}: compute={compute[i]:.4f} ms, "
        f"including transfers={total[i]:.4f} ms"
    )
print(f"Naive total-time speedup: {total[0]/total[1]:.2f}x")
print(f"Tiled total-time speedup: {total[0]/total[2]:.2f}x")

if os.name == "nt":
    for name in ["review_a02_s1_w1.png", "review_a05_s2_w1.png"]:
        p = root / name
        if p.exists():
            os.startfile(str(p.resolve()))
