
#pragma once
#include <algorithm>
#include <chrono>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <map>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>

using AFScore = unsigned long long;
using AFClock = std::chrono::steady_clock;

#define AF_CUDA(call) do { \
    cudaError_t error = (call); \
    if (error != cudaSuccess) \
        throw std::runtime_error(std::string(#call) + ": " + cudaGetErrorString(error)); \
} while (0)

double afElapsed(AFClock::time_point start) {
    return std::chrono::duration<double, std::milli>(
        AFClock::now() - start).count();
}

double afMedian(std::vector<double> values) {
    std::sort(values.begin(), values.end());
    size_t n = values.size();
    return n % 2 ? values[n / 2]
                 : (values[n / 2 - 1] + values[n / 2]) / 2;
}

// New operation: reduce YOUR Sobel energy output to one focus score.
__global__ void afReduce(
    const AFScore* input, AFScore* output, size_t count
) {
    __shared__ AFScore partial[256];
    unsigned t = threadIdx.x;
    size_t i = size_t(blockIdx.x) * 512 + t;

    AFScore value = i < count ? input[i] : 0;
    if (i + 256 < count)
        value += input[i + 256];

    partial[t] = value;
    __syncthreads();

    for (unsigned step = 128; step; step /= 2) {
        if (t < step)
            partial[t] += partial[t + step];
        __syncthreads();
    }

    if (t == 0)
        output[blockIdx.x] = partial[0];
}

struct AFRow {
    std::string stack;
    int z, width, height;
    std::filesystem::path file;
    AFScore reference;
};

struct AFBest {
    int z;
    AFScore score;
    bool tie;
};

void afUpdate(
    std::map<std::string, AFBest>& best,
    const AFRow& row, AFScore score
) {
    auto it = best.find(row.stack);
    if (it == best.end() || score > it->second.score) {
        best[row.stack] = {row.z, score, false};
    } else if (score == it->second.score) {
        it->second.tie = true;
        it->second.z = std::min(it->second.z, row.z);
    }
}

struct AFResources {
    uint16_t* input = nullptr;
    AFScore *energy = nullptr, *a = nullptr, *b = nullptr;
    cudaEvent_t start = nullptr, middle = nullptr, end = nullptr;

    ~AFResources() {
        cudaFree(input);
        cudaFree(energy);
        cudaFree(a);
        cudaFree(b);
        if (start) cudaEventDestroy(start);
        if (middle) cudaEventDestroy(middle);
        if (end) cudaEventDestroy(end);
    }
};

struct AFSample {
    AFScore score;
    double sobel, reduction, compute, total;
};

int autofocusMain(int argc, char** argv) {
    try {
        if (argc < 3) {
            std::cout <<
                "Usage: Kernel.exe --autofocus prepared\\manifest.tsv [runs=20]\n";
            return 1;
        }

        int runs = argc > 3 ? std::stoi(argv[3]) : 20;
        if (runs < 1)
            throw std::runtime_error("Runs must be positive.");

        namespace fs = std::filesystem;
        fs::path manifest = argv[2];
        std::ifstream input(manifest);
        if (!input)
            throw std::runtime_error("Cannot open manifest.");

        std::string line;
        std::getline(input, line);
        if (line.find(
            "stack\tz\twidth\theight\traw_file\treference_score"
        ) != 0)
            throw std::runtime_error("Unexpected manifest header.");

        std::vector<AFRow> rows;
        std::map<std::string, std::pair<int,int>> shapes;
        std::map<std::string, std::vector<int>> depths;
        size_t maximumPixels = 0;

        while (std::getline(input, line)) {
            if (line.empty()) continue;
            std::stringstream stream(line);
            std::vector<std::string> fields;
            std::string field;
            while (std::getline(stream, field, '\t'))
                fields.push_back(field);

            if (fields.size() < 6)
                throw std::runtime_error("Malformed manifest row.");

            AFRow row {
                fields[0],
                std::stoi(fields[1]),
                std::stoi(fields[2]),
                std::stoi(fields[3]),
                manifest.parent_path() / fields[4],
                std::stoull(fields[5])
            };

            if (row.width < 3 || row.height < 3 ||
                uint64_t(row.width) * row.height > 100000000ULL)
                throw std::runtime_error("Unsupported image dimensions.");

            auto shape = std::make_pair(row.width, row.height);
            if (shapes.count(row.stack) && shapes[row.stack] != shape)
                throw std::runtime_error("Mismatched dimensions within stack.");
            shapes[row.stack] = shape;

            auto& zs = depths[row.stack];
            if (std::find(zs.begin(), zs.end(), row.z) != zs.end())
                throw std::runtime_error("Duplicate stack/depth.");
            zs.push_back(row.z);

            maximumPixels = std::max(
                maximumPixels, size_t(row.width) * row.height);
            rows.push_back(row);
        }

        if (rows.empty())
            throw std::runtime_error("Manifest contains no images.");

        fs::create_directories("outputs/autofocus");

        std::ofstream scores("outputs/autofocus/scores.csv");
        std::ofstream timings("outputs/autofocus/timings.csv");
        std::ofstream selections("outputs/autofocus/selections.csv");

        if (!scores || !timings || !selections)
            throw std::runtime_error("Cannot create output files.");

        scores <<
            "stack,z,cpu_score,python_score,naive_score,tiled_score,valid\n";
        timings <<
            "stack,z,method,sobel_ms,reduction_ms,compute_ms,total_ms,"
            "min_total_ms,max_total_ms\n";
        selections << "stack,method,selected_z,score,tie\n";
        timings.precision(10);

        AFResources gpu;
        size_t partialCount = (maximumPixels + 511) / 512;

        AF_CUDA(cudaMalloc(
            (void**)&gpu.input, maximumPixels * sizeof(uint16_t)));
        AF_CUDA(cudaMalloc(
            (void**)&gpu.energy, maximumPixels * sizeof(AFScore)));
        AF_CUDA(cudaMalloc(
            (void**)&gpu.a, partialCount * sizeof(AFScore)));
        AF_CUDA(cudaMalloc(
            (void**)&gpu.b, partialCount * sizeof(AFScore)));
        AF_CUDA(cudaEventCreate(&gpu.start));
        AF_CUDA(cudaEventCreate(&gpu.middle));
        AF_CUDA(cudaEventCreate(&gpu.end));

        std::map<std::string, AFBest> cpuBest, naiveBest, tiledBest;

        std::cout <<
            "\nYOUR SOBEL KERNELS + TENENGRAD AUTOFOCUS\n"
            "Native 16-bit input; exact 64-bit energy sums.\n"
            "Outputs: outputs\\autofocus\n\n";

        for (const auto& row : rows) {
            size_t n = size_t(row.width) * row.height;
            std::vector<uint16_t> pixels(n);
            std::vector<AFScore> cpuEnergy(n);

            std::ifstream raw(
                row.file, std::ios::binary | std::ios::ate);
            if (!raw || raw.tellg() !=
                std::streamoff(n * sizeof(uint16_t)))
                throw std::runtime_error(
                    "Missing/wrong-size input: " + row.file.string());

            raw.seekg(0);
            raw.read(reinterpret_cast<char*>(pixels.data()),
                     n * sizeof(uint16_t));
            if (!raw)
                throw std::runtime_error("Input read failed.");

            // Calls YOUR existing CPU Sobel function.
            auto runCPU = [&]() {
                cpuSobel(
                    pixels.data(), cpuEnergy.data(),
                    row.width, row.height);
                AFScore sum = 0;
                for (AFScore value : cpuEnergy)
                    sum += value;
                return sum;
            };

            AFScore cpuScore = runCPU();
            if (cpuScore != row.reference)
                throw std::runtime_error(
                    "CPU/NumPy mismatch: " + row.stack);

            std::vector<double> cpuTimes;
            volatile AFScore cpuSink = 0;

            for (int j = 0; j < 3; j++)
                cpuSink = runCPU();

            for (int j = 0; j < runs; j++) {
                auto start = AFClock::now();
                cpuSink = runCPU();
                cpuTimes.push_back(afElapsed(start));
            }

            if (cpuSink != cpuScore)
                throw std::runtime_error("CPU score changed.");

            double cpuMs = afMedian(cpuTimes);
            timings << row.stack << ',' << row.z
                    << ",cpu,,," << cpuMs << ',' << cpuMs << ','
                    << *std::min_element(cpuTimes.begin(), cpuTimes.end())
                    << ','
                    << *std::max_element(cpuTimes.begin(), cpuTimes.end())
                    << '\n';

            dim3 block(TILE_SIZE, TILE_SIZE);
            dim3 grid(
                (row.width + TILE_SIZE - 1) / TILE_SIZE,
                (row.height + TILE_SIZE - 1) / TILE_SIZE);

            auto runGPU = [&](bool tiled) -> AFSample {
                auto wall = AFClock::now();

                AF_CUDA(cudaMemcpy(
                    gpu.input, pixels.data(),
                    n * sizeof(uint16_t), cudaMemcpyHostToDevice));

                AF_CUDA(cudaEventRecord(gpu.start));

                // Calls YOUR existing CUDA Sobel functions.
                if (tiled)
                    gpuSobelSharedMem<<<grid, block>>>(
                        gpu.input, gpu.energy, row.width, row.height);
                else
                    gpuSobelNaive<<<grid, block>>>(
                        gpu.input, gpu.energy, row.width, row.height);

                AF_CUDA(cudaGetLastError());
                AF_CUDA(cudaEventRecord(gpu.middle));

                size_t count = n;
                AFScore* source = gpu.energy;
                AFScore* destination = gpu.a;

                while (count > 1) {
                    unsigned blocks = unsigned((count + 511) / 512);
                    afReduce<<<blocks, 256>>>(
                        source, destination, count);
                    AF_CUDA(cudaGetLastError());

                    source = destination;
                    destination =
                        destination == gpu.a ? gpu.b : gpu.a;
                    count = blocks;
                }

                AF_CUDA(cudaEventRecord(gpu.end));

                AFScore score = 0;
                AF_CUDA(cudaMemcpy(
                    &score, source, sizeof(score),
                    cudaMemcpyDeviceToHost));

                double totalMs = afElapsed(wall);
                float sobelMs, reductionMs, computeMs;

                AF_CUDA(cudaEventElapsedTime(
                    &sobelMs, gpu.start, gpu.middle));
                AF_CUDA(cudaEventElapsedTime(
                    &reductionMs, gpu.middle, gpu.end));
                AF_CUDA(cudaEventElapsedTime(
                    &computeMs, gpu.start, gpu.end));

                if (score != cpuScore)
                    throw std::runtime_error(
                        "GPU score mismatch: " + row.stack +
                        " z=" + std::to_string(row.z));

                return {score, sobelMs, reductionMs, computeMs, totalMs};
            };

            for (int j = 0; j < 3; j++) {
                runGPU(false);
                runGPU(true);
            }

            std::vector<double> sobel[2], reduction[2];
            std::vector<double> compute[2], total[2];
            AFScore gpuScores[2] = {};

            for (int j = 0; j < runs; j++) {
                for (int k = 0; k < 2; k++) {
                    int variant = j % 2 ? 1 - k : k;
                    AFSample sample = runGPU(variant == 1);

                    gpuScores[variant] = sample.score;
                    sobel[variant].push_back(sample.sobel);
                    reduction[variant].push_back(sample.reduction);
                    compute[variant].push_back(sample.compute);
                    total[variant].push_back(sample.total);
                }
            }

            for (int k = 0; k < 2; k++) {
                timings << row.stack << ',' << row.z << ','
                        << (k ? "tiled" : "naive") << ','
                        << afMedian(sobel[k]) << ','
                        << afMedian(reduction[k]) << ','
                        << afMedian(compute[k]) << ','
                        << afMedian(total[k]) << ','
                        << *std::min_element(total[k].begin(), total[k].end())
                        << ','
                        << *std::max_element(total[k].begin(), total[k].end())
                        << '\n';
            }

            scores << row.stack << ',' << row.z << ','
                   << cpuScore << ',' << row.reference << ','
                   << gpuScores[0] << ',' << gpuScores[1] << ",1\n";

            afUpdate(cpuBest, row, cpuScore);
            afUpdate(naiveBest, row, gpuScores[0]);
            afUpdate(tiledBest, row, gpuScores[1]);

            std::cout << row.stack << " z=" << row.z
                      << " | CPU " << cpuMs
                      << " ms | naive total " << afMedian(total[0])
                      << " ms | tiled total " << afMedian(total[1])
                      << " ms | EXACT MATCH\n";
        }

        auto writeSelections = [&](
            const std::map<std::string, AFBest>& best,
            const char* method
        ) {
            for (const auto& item : best) {
                selections << item.first << ',' << method << ','
                           << item.second.z << ','
                           << item.second.score << ','
                           << item.second.tie << '\n';
            }
        };

        writeSelections(cpuBest, "cpu");
        writeSelections(naiveBest, "naive");
        writeSelections(tiledBest, "tiled");

        std::cout << "\nSELECTED FOCUS POSITIONS\n";
        for (const auto& item : cpuBest) {
            std::cout << item.first
                      << ": CPU z=" << item.second.z
                      << ", naive z=" << naiveBest.at(item.first).z
                      << ", tiled z=" << tiledBest.at(item.first).z
                      << (item.second.tie ? " [TIED MAXIMUM]" : "")
                      << '\n';
        }

        std::ofstream info("outputs/autofocus/run_info.txt");
        info << "STATUS=PASS\n"
             << "CPU, naive CUDA and tiled CUDA scores matched NumPy.\n"
             << "Runs per image/method: " << runs << "\n"
             << "Warmups: 3. Block: " << TILE_SIZE << 'x' << TILE_SIZE << "\n"
             << "Compute = Sobel + reduction.\n"
             << "Total = in-memory scoring, including GPU transfers.\n"
             << "File loading and allocation excluded from per-image times.\n"
             << "Native uint16, uint64 sums, replicated boundaries.\nBORDER_POLICY=replicate\n"
             << "Selection is among supplied depths, not a full focus search.\n";

        std::cout <<
            "\nSUCCESS: results saved in outputs\\autofocus\n";
        return 0;

    } catch (const std::exception& error) {
        // Remove any success marker from an earlier run.
        std::ofstream info("outputs/autofocus/run_info.txt");
        info << "STATUS=FAILED\n" << error.what() << '\n';
        std::cerr << "\nAUTOFOCUS ERROR: " << error.what() << '\n';
        return 1;
    }
}
