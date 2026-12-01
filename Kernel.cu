// Microscopy autofocus: uint16 input and uint64 Sobel energy.
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cuda_runtime.h>

#define TILE_SIZE 16

__host__ __device__ unsigned long long sobelReplicatedBorder(
    const uint16_t* a, int x, int y, int w, int h
) {
    int left = x > 0 ? x - 1 : 0;
    int right = x + 1 < w ? x + 1 : w - 1;
    int top = y > 0 ? y - 1 : 0;
    int bottom = y + 1 < h ? y + 1 : h - 1;

    int Gx = -int(a[top*w+left]) + int(a[top*w+right])
             -2*int(a[y*w+left]) + 2*int(a[y*w+right])
             -int(a[bottom*w+left]) + int(a[bottom*w+right]);

    int Gy = -int(a[top*w+left]) - 2*int(a[top*w+x])
             -int(a[top*w+right]) + int(a[bottom*w+left])
             +2*int(a[bottom*w+x]) + int(a[bottom*w+right]);

    return static_cast<unsigned long long>(1LL*Gx*Gx + 1LL*Gy*Gy);
}

void cpuSobel(const uint16_t* in, unsigned long long* out, int width, int height) {
    for (int y = 0; y < height; y++) {
        for (int x = 0; x < width; x++) {
            if (x == 0 || x == width - 1 || y == 0 || y == height - 1) {
                out[y * width + x] = sobelReplicatedBorder(in, x, y, width, height);
                continue;
            }

            int Gx = -1 * in[(y-1)*width + (x-1)] + 1 * in[(y-1)*width + (x+1)]
                     -2 * in[y*width + (x-1)]     + 2 * in[y*width + (x+1)]
                     -1 * in[(y+1)*width + (x-1)] + 1 * in[(y+1)*width + (x+1)];

            int Gy = -1 * in[(y-1)*width + (x-1)] - 2 * in[(y-1)*width + x] - 1 * in[(y-1)*width + (x+1)]
                     +1 * in[(y+1)*width + (x-1)] + 2 * in[(y+1)*width + x] + 1 * in[(y+1)*width + (x+1)];

            out[y * width + x] = static_cast<unsigned long long>(1LL * Gx * Gx + 1LL * Gy * Gy);
        }
    }
}

// Naive Global Memory Kernel
__global__ void gpuSobelNaive(const uint16_t* d_in, unsigned long long* d_out, int width, int height) {
    int x = blockIdx.x * blockDim.x + threadIdx.x;
    int y = blockIdx.y * blockDim.y + threadIdx.y;

    if (x < width && y < height) {
        if (x == 0 || x == width - 1 || y == 0 || y == height - 1) {
            d_out[y * width + x] = sobelReplicatedBorder(d_in, x, y, width, height);
            return;
        }

        int Gx = -1 * d_in[(y-1)*width + (x-1)] + 1 * d_in[(y-1)*width + (x+1)]
                 -2 * d_in[y*width + (x-1)]     + 2 * d_in[y*width + (x+1)]
                 -1 * d_in[(y+1)*width + (x-1)] + 1 * d_in[(y+1)*width + (x+1)];

        int Gy = -1 * d_in[(y-1)*width + (x-1)] - 2 * d_in[(y-1)*width + x] - 1 * d_in[(y-1)*width + (x+1)]
                 +1 * d_in[(y+1)*width + (x-1)] + 2 * d_in[(y+1)*width + x] + 1 * d_in[(y+1)*width + (x+1)];

        d_out[y * width + x] = static_cast<unsigned long long>(1LL * Gx * Gx + 1LL * Gy * Gy);
    }
}

// Custom CUDA kernel utilizing 2D shared memory tiling
__global__ void gpuSobelSharedMem(const uint16_t* d_in, unsigned long long* d_out, int width, int height) {
    __shared__ uint16_t smem[TILE_SIZE + 2][TILE_SIZE + 2];

    int x = blockIdx.x * TILE_SIZE + threadIdx.x;
    int y = blockIdx.y * TILE_SIZE + threadIdx.y;

    int lx = threadIdx.x + 1;
    int ly = threadIdx.y + 1;

    if (x < width && y < height) {
        smem[ly][lx] = d_in[y * width + x];
    } else {
        smem[ly][lx] = 0;
    }

    // Tile slots outside the image are unused; border outputs use replicated sampling.
    // Load horizontal halos
    if (threadIdx.x == 0 && y < height) {
        smem[ly][0] = (x > 0) ? d_in[y * width + (x - 1)] : 0;
        smem[ly][TILE_SIZE + 1] = (x + TILE_SIZE < width) ? d_in[y * width + (x + TILE_SIZE)] : 0;
    }
    // Load vertical halos
    if (threadIdx.y == 0 && x < width) {
        smem[0][lx] = (y > 0) ? d_in[(y - 1) * width + x] : 0;
        smem[TILE_SIZE + 1][lx] = (y + TILE_SIZE < height) ? d_in[(y + TILE_SIZE) * width + x] : 0;
    }

    // Load corner halos
    if (threadIdx.x == 0 && threadIdx.y == 0) {
        smem[0][0] = (x > 0 && y > 0) ? d_in[(y - 1) * width + (x - 1)] : 0;
        smem[0][TILE_SIZE + 1] = (x + TILE_SIZE < width && y > 0) ? d_in[(y - 1) * width + (x + TILE_SIZE)] : 0;
        smem[TILE_SIZE + 1][0] = (x > 0 && y + TILE_SIZE < height) ? d_in[(y + TILE_SIZE) * width + (x - 1)] : 0;
        smem[TILE_SIZE + 1][TILE_SIZE + 1] = (x + TILE_SIZE < width && y + TILE_SIZE < height) ? d_in[(y + TILE_SIZE) * width + (x + TILE_SIZE)] : 0;
    }

    __syncthreads();

    if (x < width && y < height) {
        if (x == 0 || x == width - 1 || y == 0 || y == height - 1) {
            d_out[y * width + x] = sobelReplicatedBorder(d_in, x, y, width, height);
            return;
        }

        int Gx = -1 * smem[ly - 1][lx - 1] + 1 * smem[ly - 1][lx + 1]
                 -2 * smem[ly][lx - 1]     + 2 * smem[ly][lx + 1]
                 -1 * smem[ly + 1][lx - 1] + 1 * smem[ly + 1][lx + 1];

        int Gy = -1 * smem[ly - 1][lx - 1] - 2 * smem[ly - 1][lx] - 1 * smem[ly - 1][lx + 1]
                 +1 * smem[ly + 1][lx - 1] + 2 * smem[ly + 1][lx] + 1 * smem[ly + 1][lx + 1];

        d_out[y * width + x] = static_cast<unsigned long long>(1LL * Gx * Gx + 1LL * Gy * Gy);
    }
}


#include "autofocus_extension.cuh"

int main(int argc, char** argv) {
    if (argc < 3 || std::strcmp(argv[1], "--autofocus") != 0) {
        std::fprintf(stderr,
            "Usage: %s --autofocus prepared/manifest.tsv [runs=20]\n", argv[0]);
        return 1;
    }
    return autofocusMain(argc, argv);
}
