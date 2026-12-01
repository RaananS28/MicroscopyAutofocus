import ctypes
import sys
if sys.platform == "win32":
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(2)
    except (AttributeError, OSError):
        ctypes.windll.user32.SetProcessDPIAware()

# Windows DPI awareness: must run before Tk starts.
import ctypes
import sys
if sys.platform == "win32":
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(2)
    except (AttributeError, OSError):
        ctypes.windll.user32.SetProcessDPIAware()

import csv
import queue
import subprocess
import tempfile
import threading
from pathlib import Path
import tkinter as tk
from tkinter import ttk, messagebox

import numpy as np
import matplotlib
matplotlib.use("TkAgg")
from matplotlib.figure import Figure
from matplotlib.backends.backend_tkagg import FigureCanvasTkAgg

BASE = Path(__file__).resolve().parent
PREPARED = BASE / "prepared"
RESULTS = BASE / "outputs" / "autofocus"

def read(path, delimiter=","):
    with path.open(newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f, delimiter=delimiter))

manifest = read(PREPARED / "manifest.tsv", "\t")
scores = read(RESULTS / "scores.csv")
timings = read(RESULTS / "timings.csv")


if "BORDER_POLICY=replicate" not in (RESULTS / "run_info.txt").read_text():
    raise SystemExit("Run the replicated-border benchmark before opening this viewer.")

if "STATUS=PASS" not in (RESULTS / "run_info.txt").read_text():
    raise SystemExit("The saved autofocus run did not pass validation.")

groups = {}
for row in manifest:
    groups.setdefault(row["stack"], []).append(row)
for rows in groups.values():
    rows.sort(key=lambda r: int(r["z"]))

score_index = {
    (r["stack"], int(r["z"])): r for r in scores
}
time_index = {
    (r["stack"], int(r["z"]), r["method"]): r for r in timings
}
stacks = sorted(groups)
messages = queue.Queue()
live_stacks = set()

from focus_math import full_energy

def energy(image):
    return np.log1p(full_energy(image))

app = tk.Tk()
app.title("Sobel Autofocus — CPU / CUDA")
app.geometry(f"{int(app.winfo_screenwidth()*0.9)}x{int(app.winfo_screenheight()*0.85)}")
app.minsize(1000, 700)

style = ttk.Style()
style.theme_use("clam")
app.configure(background="#151515")
style.configure(".", font=("Segoe UI", 10), background="#151515", foreground="#eeeeee")
style.configure("TButton", background="#303030", foreground="#eeeeee", padding=(12, 7), borderwidth=1)
style.map("TButton", background=[("active", "#454545"), ("disabled", "#202020")])
style.configure("TCombobox", fieldbackground="#252525", background="#303030", foreground="#eeeeee", padding=5)
style.map("TCombobox", fieldbackground=[("readonly", "#252525")], foreground=[("readonly", "#eeeeee")])
style.map("TCheckbutton", background=[("active", "#151515")])
app.option_add("*TCombobox*Listbox.background", "#252525")
app.option_add("*TCombobox*Listbox.foreground", "#eeeeee")

toolbar = ttk.Frame(app, padding=8)
toolbar.pack(fill="x")

selected = tk.StringVar(
    value="a02_s1_w1" if "a02_s1_w1" in groups else stacks[0]
)
show_energy = tk.BooleanVar(value=False)
status = tk.StringVar(value="Full-image Sobel | replicated boundary sampling | contrast scaling affects previews only.")
details = tk.StringVar()

def move(direction):
    index = stacks.index(selected.get())
    selected.set(stacks[(index + direction) % len(stacks)])
    draw()

previous = ttk.Button(toolbar, text="< Previous",
                      command=lambda: move(-1))
previous.pack(side="left", padx=3)

combo = ttk.Combobox(
    toolbar, textvariable=selected, values=stacks,
    state="readonly", width=24
)
combo.pack(side="left", padx=5)
combo.bind("<<ComboboxSelected>>", lambda event: draw())

following = ttk.Button(toolbar, text="Next >",
                       command=lambda: move(1))
following.pack(side="left", padx=3)

ttk.Checkbutton(
    toolbar, text="Show Sobel energy",
    variable=show_energy, command=lambda: draw()
).pack(side="left", padx=15)

figure = Figure(figsize=(12, 7), dpi=100, constrained_layout=True)
canvas = FigureCanvasTkAgg(figure, master=app)
canvas.get_tk_widget().pack(fill="both", expand=True)

ttk.Label(app, textvariable=details, padding=(10, 5)).pack(fill="x")
ttk.Label(app, textvariable=status, padding=(10, 5)).pack(fill="x")

def draw():
    stack = selected.get()
    rows = groups[stack]
    images = [
        np.fromfile(PREPARED / r["raw_file"], dtype="<u2").reshape(
            int(r["height"]), int(r["width"]))
        for r in rows
    ]
    zs = [int(r["z"]) for r in rows]
    records = [score_index[stack, z] for z in zs]
    values = [int(r["naive_score"]) for r in records]
    winner = max(range(len(zs)), key=lambda i: (values[i], -zs[i]))
    valid = all(
        len({int(r[k]) for k in (
            "cpu_score", "python_score", "naive_score", "tiled_score"
        )}) == 1 and r["valid"] == "1"
        for r in records
    )

    bg, fg, muted, green = "#151515", "#eeeeee", "#aaaaaa", "#61d98b"
    figure.clear()
    figure.set_facecolor(bg)
    extra = show_energy.get()
    grid = figure.add_gridspec(
        3 if extra else 2, len(zs),
        height_ratios=[2.3, 1.4, 1.15] if extra else [2.6, 1.35]
    )
    ceiling = max(1.0, float(np.percentile(
        np.concatenate([a.ravel() for a in images]), 99.8
    )))

    def image_panel(axis, image, title, colour, maximum, cmap):
        axis.set_facecolor(bg)
        axis.imshow(
            image, cmap=cmap, vmin=0, vmax=maximum,
            interpolation="nearest"
        )
        axis.set_title(title, color=colour, fontsize=10, pad=10)
        axis.set_xticks([])
        axis.set_yticks([])
        for spine in axis.spines.values():
            spine.set_color(green if colour == green else "#454545")
            spine.set_linewidth(2 if colour == green else 1)

    energies = [energy(a) for a in images] if extra else []
    energy_max = (
        max(1.0, max(float(a.max()) for a in energies))
        if extra else 1
    )

    for i, z in enumerate(zs):
        chosen = i == winner
        colour = green if chosen else fg
        label = f"Depth {z}" + ("   SELECTED" if chosen else "")
        image_panel(
            figure.add_subplot(grid[0, i]), images[i],
            label + f"\nFocus score  {values[i]:,}",
            colour, ceiling, "gray"
        )
        if extra:
            image_panel(
                figure.add_subplot(grid[1, i]), energies[i],
                "Sobel energy | full image | log display",
                muted, energy_max, "magma"
            )

    ax = figure.add_subplot(grid[-1, 0])
    ax.set_facecolor(bg)
    ax.axvspan(11, 23, color=green, alpha=.07)
    ax.axvline(16, color=muted, linestyle=":", linewidth=1)
    normal = np.array(values, dtype=float) / max(1, max(values))
    ax.plot(zs, normal, "o-", color="#67b7f7", linewidth=1.5)
    ax.scatter(
        zs[winner], normal[winner], color=green, s=65, zorder=5
    )
    ax.set_title("Focus score by sampled depth", color=fg, fontsize=10)
    ax.set_xticks(zs)
    ax.tick_params(colors=muted, labelsize=8)
    ax.set_xlabel(
        "Depth index z | dotted line: nominal z16",
        color=muted, fontsize=8
    )
    for spine in ax.spines.values():
        spine.set_color("#454545")

    methods = ["cpu", "naive", "tiled"]
    compute, total = [], []
    for method in methods:
        samples = [time_index[stack, z, method] for z in zs]
        compute.append(np.median([
            float(r["compute_ms"]) for r in samples
        ]))
        total.append(np.median([
            float(r["total_ms"]) for r in samples
        ]))

    panel = figure.add_subplot(grid[-1, 1:])
    panel.axis("off")
    origin = "LIVE RUN" if stack in live_stacks else "SAVED RUN"
    panel.text(
        0, .98, f"Selected depth {zs[winner]}   |   {origin}",
        color=green, fontsize=12, va="top", transform=panel.transAxes
    )

    table = panel.table(
        cellText=[
            [label, f"{compute[i]:.3f} ms", f"{total[i]:.3f} ms"]
            for i, label in enumerate([
                "Sequential CPU", "Naive CUDA", "Tiled CUDA"
            ])
        ],
        colLabels=[
            "Implementation", "Sobel + sum", "With GPU transfers"
        ],
        bbox=[0, .15, 1, .65], cellLoc="left", colLoc="left"
    )
    table.auto_set_font_size(False)
    table.set_fontsize(9)
    for (r, c), cell in table.get_celld().items():
        cell.set_facecolor("#252525" if r == 0 else bg)
        cell.set_edgecolor("#393939")
        cell.get_text().set_color(fg)

    panel.text(
        0, 0,
        "Median per-image times for this stack. File loading excluded.",
        color=muted, fontsize=8, transform=panel.transAxes
    )

    ordered = sorted(values, reverse=True)
    gap = (
        100*(ordered[0]-ordered[1])/max(1, ordered[0])
        if len(ordered) > 1 else 0
    )
    note = (
        " | Selected depth is at sampled search limit"
        if winner in (0, len(zs)-1) else ""
    )
    figure.suptitle(
        f"{stack}   |   {len(zs)} focus candidates",
        color=fg, fontsize=13
    )
    details.set(
        f"Exact CPU / NumPy / GPU agreement: {'PASS' if valid else 'FAILED'}"
        f"  |  Top-score gap: {gap:.1f}%{note}"
    )
    canvas.draw_idle()

def set_busy(busy):
    state = "disabled" if busy else "normal"
    for button in (previous, following, run_button):
        button.configure(state=state)
    combo.configure(state="disabled" if busy else "readonly")

def run_live():
    stack = selected.get()
    set_busy(True)
    status.set(f"Running YOUR Kernel.exe on {stack}...")

    def worker():
        try:
            parent = BASE / "outputs" / "demo_runs"
            parent.mkdir(parents=True, exist_ok=True)

            with tempfile.TemporaryDirectory(
                prefix="focus_", dir=parent
            ) as temporary:
                work = Path(temporary)
                run_manifest = work / "manifest.tsv"

                local_rows = []
                for original in groups[stack]:
                    row = dict(original)
                    row["raw_file"] = str(
                        (PREPARED / row["raw_file"]).resolve()
                    )
                    local_rows.append(row)

                with run_manifest.open(
                    "w", newline="", encoding="utf-8"
                ) as f:
                    writer = csv.DictWriter(
                        f, fieldnames=list(manifest[0]), delimiter="\t"
                    )
                    writer.writeheader()
                    writer.writerows(local_rows)

                result = subprocess.run(
                    [str(BASE / "Kernel.exe"), "--autofocus",
                     str(run_manifest), "20"],
                    cwd=work, capture_output=True, text=True,
                    errors="replace", timeout=120,
                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)
                )
                if result.returncode:
                    raise RuntimeError(
                        (result.stderr or result.stdout)[-2000:]
                    )

                output = work / "outputs" / "autofocus"
                if "STATUS=PASS" not in (output / "run_info.txt").read_text():
                    raise RuntimeError("Live run did not pass validation.")

                messages.put((
                    "success", stack,
                    read(output / "scores.csv"),
                    read(output / "timings.csv")
                ))
        except Exception as error:
            messages.put(("error", str(error)))

    threading.Thread(target=worker, daemon=True).start()

run_button = ttk.Button(
    toolbar, text="Run analysis", command=run_live
)
run_button.pack(side="right", padx=5)

def poll():
    try:
        while True:
            message = messages.get_nowait()
            set_busy(False)
            if message[0] == "error":
                status.set("Live run failed; saved results retained.")
                messagebox.showerror("CUDA run failed", message[1])
            else:
                _, stack, new_scores, new_timings = message
                for row in new_scores:
                    score_index[row["stack"], int(row["z"])] = row
                for row in new_timings:
                    time_index[
                        row["stack"], int(row["z"]), row["method"]
                    ] = row
                live_stacks.add(stack)
                status.set(
                    f"Live run finished: {stack}. "
                    "Full-dataset benchmark files were not overwritten."
                )
                draw()
    except queue.Empty:
        pass
    app.after(100, poll)

draw()
app.after(100, poll)
app.mainloop()
