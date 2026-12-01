<div align="center">
  <img src="docs/images/icon_preview.png" alt="MicroscopyAutofocus App Icon" width="110" />
  <h1>MicroscopyAutofocus</h1>
  <p><strong>CUDA-Accelerated 16-Bit Tenengrad Autofocus &amp; Native Windows 10 UWP Workbench</strong></p>
  <p>
    <img src="https://img.shields.io/badge/CUDA-Sobel%20%2B%20Tree%20Reduction-76B900?logo=nvidia&logoColor=white" alt="CUDA" />
    <img src="https://img.shields.io/badge/UI-Windows%2010%20UWP%20(.NET%20Native%20x64)-0078D4?logo=windows&logoColor=white" alt="Windows 10 UWP" />
    <img src="https://img.shields.io/badge/Precision-uint16%20%E2%86%92%20uint64%20Exact%20Parity-1FAF5C" alt="Bit Exact" />
    <img src="https://img.shields.io/badge/Dataset-BBBC006%20(768%20Stacks%20%2F%202%2C304%20Images)-30363D" alt="BBBC006" />
  </p>
</div>

---

## Overview

**MicroscopyAutofocus** is a Parallel Computing (PCAP) autofocus evaluation system for 16-bit brightfield/fluorescence microscopy Z-stacks (Broad Bioimage Benchmark Collection **BBBC006**). It pairs bit-exact **CUDA C++** Sobel sharpness kernels with a **pure native Windows 10 UWP** (`Windows.UI.Xaml`, .NET Native AOT x64) inspection desktop application bridged to the GPU via a silent `runFullTrust` helper.

### Highlights
- **Exact Integer Tenengrad Arithmetic**: Operates natively on `uint16` sensor inputs and accumulates $G_x^2 + G_y^2$ into `uint64` (`unsigned long long`) with replicated edge boundaries—achieving **2,304 / 2,304 (100%) bit-exact parity** across Sequential CPU, Naive CUDA, Shared-Memory Tiled CUDA, and NumPy.
- **Native Windows 10 UWP Experience**: Built with `Windows.UI.Xaml`, Windows 10 Settings dark styling (`CornerRadius="0"`, `Segoe UI`, `Segoe MDL2 Assets`), `HostBackdrop` Acrylic (`#1F1F1F`, `TintOpacity="0.65"`), live **Magma** log-energy heatmaps, vector focus curves, and per-stack benchmark telemetry.
- **Silent AppContainer $\leftrightarrow$ CUDA Bridge**: Uses `FullTrustProcessLauncher` + a windowless Win32 GUI helper (`AutofocusBridge.exe`, `/target:winexe`) with `LocalState` IPC to execute `Kernel.exe` on demand from the sandboxed UWP frontend without console window flashing or `Access Denied` faults.

---

## Visuals & Output Inspection

### Focal Stack & Magma Sobel Energy Review
Each focal stack evaluates three Z-depths ($z \in \{8, 16, 24\}$), comparing raw 16-bit captures (top), log-scaled Sobel gradient energy $\ln(1 + G_x^2 + G_y^2)$ in the **Magma** colormap (bottom), and the normalized Tenengrad focus curve (right).

| Stack `a02_s1_w1` — In-Focus Winner at `z = 16` | Stack `a05_s2_w1` — Winner at Search Boundary `z = 24` |
| :---: | :---: |
| ![Stack a02_s1_w1 Review](docs/images/review_a02_s1_w1.png) | ![Stack a05_s2_w1 Review](docs/images/review_a05_s2_w1.png) |

---

## Actual Benchmark Results

Measured across the full **BBBC006 prepared dataset** (**768 focal stacks × 3 Z-depths = 2,304 images**, `696 × 520` `uint16`, **20 timed runs + 3 warmups** per image/method, `16×16` CUDA blocks) on an **NVIDIA GeForce RTX 5050 Laptop GPU** (Compute Capability `12.0`, 20 SMs, Driver `617.14`):

![Tenengrad Autofocus Benchmark](docs/images/benchmark_results.png)

| Implementation | Median Kernel Compute (Sobel + Reduction) | Median Total Time (incl. PCIe Transfers) | Mean Total Time | Compute Speedup vs CPU | End-to-End Speedup vs CPU | NumPy Bit-Exact Parity |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **Sequential CPU** (`cpuSobel`) | `1.6438 ms` | `1.6438 ms` | `1.6951 ms` | `1.00x` | `1.00x` | **2,304 / 2,304** |
| **Naive CUDA** (`gpuSobelNaive`) | `0.0758 ms` (`0.0635` + `0.0123 ms`) | `0.2225 ms` | `0.2280 ms` | **21.69x** | **7.39x** | **2,304 / 2,304** |
| **Tiled CUDA** (`gpuSobelSharedMem`, `16×16`) | `0.0813 ms` (`0.0690` + `0.0123 ms`) | `0.2283 ms` | `0.2349 ms` | **20.23x** | **7.20x** | **2,304 / 2,304** |

### Performance Analysis & Nsight Compute Profiling
Why does `gpuSobelNaive` slightly outperform `gpuSobelSharedMem` at `696 × 520`?
- A `696 × 520` `uint16` frame is only **~707 KB**, fitting comfortably inside the RTX 5050's L2 cache (`80.42%` L2 hit rate observed in NVIDIA Nsight Compute).
- Because neighboring threads hit L1/L2 cache lines directly, avoiding `18×18` shared-memory halo branching and `__syncthreads()` yields a ~`5.5 µs` edge in Sobel kernel execution (`0.0635 ms` vs `0.0690 ms`).
- PCIe transfer overhead (~`0.147 ms` per frame) dominates total GPU latency on small frames, bounding end-to-end speedup to **7.39x** despite a **21.69x** raw compute speedup.

<details>
<summary><strong>NVIDIA Nsight Compute Profiling Capture (gpuSobelSharedMem on RTX 5050 Laptop GPU)</strong></summary>
<br/>
<img src="docs/images/nsight_compute_profile.png" alt="Nsight Compute Profiling" />
</details>

---

## Architecture

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for full details on:
- 3×3 Sobel Tenengrad formulation & `BORDER_POLICY=replicate` clamping
- Two-pass `afReduce` shared-memory parallel reduction
- UWP AppContainer $\leftrightarrow$ `AutofocusBridge.exe` (`LocalState` IPC) design
- 16-bit contrast stretch & Magma LUT rendering pipeline

```text
[UWP AppContainer: MicroscopyAutofocusUWP.exe]
       │  writes manifest.tsv & job_request.txt -> LocalState
       │  invokes FullTrustProcessLauncher
       ▼
[Silent Win32 GUI Bridge: AutofocusBridge.exe]
       │  spawns Kernel.exe hidden, streams stdout -> job_status.txt
       ▼
[CUDA Compute Backend: Kernel.exe]
       └─ cpuSobel | gpuSobelNaive | gpuSobelSharedMem -> outputs/autofocus/*.csv
```

---

## Repository Structure

```text
MicroscopyAutofocus/
├── Kernel.cu                         # CPU, Naive CUDA, and 16x16 Shared-Memory Tiled Sobel kernels
├── autofocus_extension.cuh           # CUDA tree reduction, benchmark runner & NumPy exact parity verifier
├── focus_math.py                     # Ground-truth NumPy Tenengrad energy reference
├── prepare_dataset.py                # BBBC006 TIFF/ZIP extractor -> prepared/*.u16 & manifest.tsv
├── verify_borders.py                 # Synthetic border-clamping unit test across CPU, CUDA, and NumPy
├── autofocus_viewer.py               # Python/Tkinter reference viewer
├── MicroscopyAutofocus.cs            # Legacy Windows Forms desktop viewer
├── show_autofocus.py                 # Matplotlib figure & benchmark chart generator
├── export_selected.py                # Selected in-focus image exporter
├── docs/
│   ├── ARCHITECTURE.md               # Deep-dive system & kernel architecture documentation
│   └── images/                       # Benchmark charts, stack reviews, icon preview & Nsight capture
└── AutofocusUWP/
    ├── App.xaml / App.xaml.cs        # UWP lifecycle & HostBackdrop AcrylicBrush resources
    ├── MainPage.xaml / .cs           # Windows 10 Settings UI, Magma heatmaps, vector plot & LocalState IPC
    ├── AutofocusBridge.cs            # Silent Full-Trust Desktop Bridge (/target:winexe)
    ├── AutofocusUWP.csproj           # UAP 10.0.19041.0 project configured for .NET Native Release x64
    ├── Package.appxmanifest          # AppContainer manifest (runFullTrust, broadFileSystemAccess)
    ├── generate_icons.py             # Microscope + autofocus reticle UWP tile asset generator
    ├── launch.ps1                    # AppId launcher helper
    └── Assets/                       # Generated UWP tile, taskbar, splash, and store assets
```

---

## Building from Source

### Prerequisites
- **Windows 10** (Build `19041` / `19044` or newer, x64)
- **Windows 10 SDK `10.0.19041.0`**
- **Visual Studio 2019** (or Build Tools) with **Universal Windows Platform development** & **.NET Native**
- **NVIDIA CUDA Toolkit (`nvcc`)** and a CUDA-capable GPU
- **Python 3.9+** with `numpy`, `tifffile`, and `matplotlib` (optional, for dataset preparation & chart scripts)

### 1. Build the CUDA Engine
```powershell
nvcc -O3 Kernel.cu -o Kernel.exe
```

### 2. Build the Silent Full-Trust Bridge
```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe `
  /target:winexe /platform:x64 `
  /out:AutofocusUWP\AutofocusBridge.exe `
  AutofocusUWP\AutofocusBridge.cs
```

### 3. Build the Native Windows 10 UWP App (`.NET Native` Release x64)
```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\2019\Professional\MSBuild\Current\Bin\MSBuild.exe" `
  AutofocusUWP\AutofocusUWP.csproj `
  /p:Configuration=Release /p:Platform=x64 /p:UseDotNetNativeToolchain=true
```
To sideload the loose `.NET Native` layout locally during development:
```powershell
Add-AppxPackage -Register "AutofocusUWP\bin\x64\Release\ilc\AppxManifest.xml" -ForceApplicationShutdown
powershell -ExecutionPolicy Bypass -File AutofocusUWP\launch.ps1
```

### 4. Dataset Preparation & Verification (BBBC006)
Raw microscopy images (~9 GB) are intentionally excluded via `.gitignore`. Place the BBBC006 Z-stack directories/ZIPs under `BloodReportProjectData/`, then run:
```powershell
python prepare_dataset.py
python verify_borders.py
.\Kernel.exe --autofocus prepared\manifest.tsv 20
python show_autofocus.py
```

---

## Pre-Built `.msixbundle` Installation (GitHub Releases)

Pre-packaged **Release x64 `.msixbundle`** binaries and the public signing certificate (`AutofocusDev.cer`) are available on the [Releases](../../releases) page:

```powershell
# Run in an elevated PowerShell prompt to trust the self-signed publisher certificate
Import-Certificate -FilePath .\AutofocusDev.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Add-AppxPackage .\MicroscopyAutofocusUWP_1.0.0.0_x64.msixbundle
```
