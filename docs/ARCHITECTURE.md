# System Architecture

This document details the compute, visualization, and process-isolation architecture of **MicroscopyAutofocus**.

---

## 1. Mathematical Formulation (16-Bit Tenengrad Focus Metric)

Given a raw little-endian `uint16` grayscale microscopy slice $I(x, y)$ of dimensions $W \times H$:

1. **Boundary Handling (`BORDER_POLICY = replicate`)**:
   Border coordinates clamp to $[0, W - 1] \times [0, H - 1]$ via `sobelReplicatedBorder`:
   ```cpp
   int left = x > 0 ? x - 1 : 0;
   int right = x + 1 < w ? x + 1 : w - 1;
   int top = y > 0 ? y - 1 : 0;
   int bottom = y + 1 < h ? y + 1 : h - 1;
   ```
   This matches `np.pad(image.astype(np.int64), 1, mode="edge")` in `focus_math.py`.

2. **3×3 Sobel Gradients**:
   $$G_x(x,y) = -I_{t,l} + I_{t,r} - 2I_{y,l} + 2I_{y,r} - I_{b,l} + I_{b,r}$$
   $$G_y(x,y) = -I_{t,l} - 2I_{t,x} - I_{t,r} + I_{b,l} + 2I_{b,x} + I_{b,r}$$

3. **Exact 64-Bit Energy Reduction**:
   Per-pixel energy $E(x,y) = G_x^2 + G_y^2$ is accumulated in `uint64` (`unsigned long long`) without floating-point rounding drift:
   $$S(z) = \sum_{y=0}^{H-1} \sum_{x=0}^{W-1} E_z(x,y), \qquad z^* = \arg\max_{z \in Z} S(z)$$

---

## 2. CUDA Compute Backend (`Kernel.cu` & `autofocus_extension.cuh`)

All GPU implementations execute across `16×16` (`TILE_SIZE = 16`) thread blocks:

| Kernel | Strategy | Memory & Sync Behavior |
|---|---|---|
| `cpuSobel` | Sequential host baseline | Interior fast-path + `sobelReplicatedBorder` edge fallback |
| `gpuSobelNaive` | Direct global memory loads | Relies on hardware L1/L2 texture cache; zero barrier overhead |
| `gpuSobelSharedMem` | `18×18` shared-memory tile (`__shared__ uint16_t smem[18][18]`) | Loads center pixels + horizontal/vertical/corner halos + `__syncthreads()` |
| `afReduce` | Two-pass parallel tree reduction | 256 threads/block (`512` elements per block via grid-stride pair load) |

### Timing Methodology
- Host-side warmups: `3` warmup runs before timing.
- Measured iterations: `20` runs per image and method; reports **median** to suppress OS/driver jitter.
- **Compute time**: `sobel_ms + reduction_ms` using CUDA events/steady clock.
- **Total time**: In-memory scoring including PCIe `cudaMemcpy` host-to-device (`uint16` frame) and device-to-host (`uint64` scalar score), excluding disk I/O and initial device allocation.

---

## 3. Windows 10 UWP Frontend & Full-Trust Desktop Bridge

Because Windows 10 UWP applications execute inside a restricted **AppContainer**, launching arbitrary Win32 CUDA executables (`Kernel.exe`) and writing files outside packaged storage requires an explicit Desktop Bridge architecture:

```
┌─────────────────────────────────────────────────────────────────────────┐
│  AppContainer: MicroscopyAutofocusUWP.exe (.NET Native AOT x64)         │
│  Capabilities: runFullTrust, broadFileSystemAccess                      │
│                                                                         │
│  MainPage.xaml.cs                                                       │
│   ├─ StorageFile reads prepared/manifest.tsv & raw .u16 focal stacks    │
│   ├─ Background Task.Run computes log1p Sobel energy + Magma LUT        │
│   ├─ Renders vector focus curve (Canvas) & speedup table                │
│   └─ Writes manifest.tsv + job_request.txt -> LocalFolder (LocalState)  │
└────────────────────────────────────┬────────────────────────────────────┘
                                     │ FullTrustProcessLauncher
┌────────────────────────────────────▼────────────────────────────────────┐
│  Full-Trust Helper: AutofocusBridge.exe (/target:winexe, Subsystem GUI) │
│   ├─ Discovers package LocalState directory automatically               │
│   ├─ Launches Kernel.exe with CreateNoWindow=true & Hidden WindowStyle  │
│   ├─ Streams stdout/stderr asynchronously to job_status.txt / job_log   │
│   └─ Writes exit code to job_done.txt (outputs saved in LocalState)     │
└─────────────────────────────────────────────────────────────────────────┘
```

### Why `LocalState` IPC?
Writing job manifests into arbitrary project folders from inside an AppContainer triggers kernel-level `0x80070005` (`E_ACCESSDENIED`) even with `broadFileSystemAccess` when accessed via standard Win32 `System.IO.File`. Routing the request/manifest/output exchange through `ApplicationData.Current.LocalFolder` (`%LOCALAPPDATA%\Packages\<FamilyName>\LocalState`) grants the UWP process unrestricted synchronous/async I/O while the Full-Trust `AutofocusBridge.exe` reads/writes the exact same path cleanly.

### UI & Rendering Pipeline
- **Pure Native `Windows.UI.Xaml`**: Compiled via .NET Native (`ilc.exe`) targeting UAP `10.0.19041.0`.
- **Windows 10 Settings Dark Mode**: Square geometry (`CornerRadius="0"`), `Segoe UI`, `Segoe MDL2 Assets`, explicit `ApplicationViewTitleBar` button styling, and `HostBackdrop` `AcrylicBrush` (`TintColor="#1F1F1F"`, `TintOpacity="0.65"`).
- **16-Bit Contrast & Heatmaps**:
  - Raw slices compute a stack-wide `99.8th` percentile upper bound over 16-bit intensities (`256`-bin quantized stretch) into `WriteableBitmap` BGRA buffers while preserving exact aspect ratio.
  - Sobel Energy view computes $\ln(1 + G_x^2 + G_y^2)$ and maps normalized intensities across a 256-entry interpolated **Magma** colormap (`0x000004` $\rightarrow$ `0xFCFDBF`).
