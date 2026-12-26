// Direct UnityFS view. Input is the validated, flattened index from unity_mount.py.
#include <algorithm>
#include <array>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <list>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <unordered_map>
#include <vector>
#include <lz4.h>
#include <lzma.h>
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>

namespace {
using Bytes = std::vector<uint8_t>;
using Buffer = std::shared_ptr<Bytes>;
constexpr size_t budget = 48u << 20;
constexpr size_t prefetchLimit = 128u << 10;
constexpr size_t window = 4;

void check(bool ok) {
    if (!ok) throw std::runtime_error("Invalid DCU range or data");
}

struct Cursor {
    const uint8_t *p;
    size_t remaining;
    uint32_t word() {
        check(remaining >= 4);
        uint32_t value;
        std::memcpy(&value, p, 4);
        remaining -= 4;
        p += 4;
        return value;
    }
    uint64_t word64() {
        check(remaining >= 8);
        uint64_t value;
        std::memcpy(&value, p, 8);
        remaining -= 8;
        p += 8;
        return value;
    }
};

struct Change { uint32_t local; uint64_t ref; uint32_t length; };
struct Block {
    uint64_t raw, stored, visible;
    uint32_t size, packed, codec;
    bool rebuild, seen = false;
    std::vector<Change> changes;
};

struct Stats {
    uint64_t active = 0, requests = 0, bytes = 0, rebuilt = 0, delta = 0,
             peak = 0, hits = 0, errors = 0;
};

bool decodeXZ(const Bytes& input, Bytes& output, uint64_t limit) {
    size_t read = 0, written = 0;
    return lzma_stream_buffer_decode(&limit, 0, nullptr, input.data(), &read, input.size(),
                                     output.data(), &written, output.size()) == LZMA_OK
        && read == input.size() && written == output.size();
}

// The host serializes file access and XOR. Workers only see their own buffers,
// so waiting for one never depends on the session lock or on another block.
struct DecodeJob {
    PTP_WORK work = nullptr;
    const Block *block = nullptr;
    Bytes input;
    Buffer output;
    std::atomic<bool> done{false};

    static void CALLBACK run(PTP_CALLBACK_INSTANCE, void *context, PTP_WORK) noexcept {
        auto& job = *static_cast<DecodeJob*>(context);
        // Larger dictionaries and failed predictions use the normal demand path.
        if (!decodeXZ(job.input, *job.output, 4u << 20)) job.output.reset();
        job.done.store(true);
    }

    Buffer take() {
        WaitForThreadpoolWorkCallbacks(work, FALSE);
        block = nullptr;
        return std::move(output);
    }

    void close() {
        if (!work) return;
        WaitForThreadpoolWorkCallbacks(work, TRUE);
        CloseThreadpoolWork(work);
        work = nullptr;
        block = nullptr;
        output.reset();
    }
};

struct Cache {
    std::mutex lock;
    Stats stats;
    size_t used = 0;
    using Entry = std::pair<const Block*, Buffer>;
    std::list<Entry> recent;
    std::unordered_map<const Block*, std::list<Entry>::iterator> index;
    std::array<DecodeJob, window> pending;

    void insert(const Block& block, Buffer data) {
        while (used + data->size() > budget) {
            used -= recent.back().second->size();
            index.erase(recent.back().first);
            recent.pop_back();
        }
        used += data->size();
        stats.peak = std::max<uint64_t>(stats.peak, used);
        recent.emplace_front(&block, std::move(data));
        index.emplace(&block, recent.begin());
    }
};

struct Archive {
    Bytes header;
    std::vector<Block> blocks;
    uint64_t size;
    std::wstring path;
    using File = std::unique_ptr<FILE, decltype(&fclose)>;
    bool active = false;
    uint64_t lastEnd = 0;

    Archive(const wchar_t *name, Cursor in, uint64_t expected) : path(name) {
        const auto first = in.word();
        const bool wide = first == 0xffffffffu;
        const auto count = wide ? in.word() : first;
        uint64_t stored = wide ? in.word64() : in.word();
        uint64_t raw = 0, visible = in.word();
        check(visible <= in.remaining && count && count <= 1000000);
        header.assign(in.p, in.p + visible);
        in.p += visible;
        in.remaining -= visible;
        blocks.reserve(count);
        for (uint32_t i = 0; i < count; ++i) {
            Block block{raw, stored, visible, in.word(), in.word(), in.word(), in.word() != 0};
            check(block.size && block.size <= (4u << 20) && block.packed && block.packed <= (8u << 20));
            const auto changes = in.word();
            check(!changes || block.rebuild);
            uint32_t end = 0;
            for (uint32_t j = 0; j < changes; ++j) {
                Change c{in.word(), wide ? in.word64() : uint64_t(in.word()), in.word()};
                check(c.local >= end && c.length && c.length <= block.size && c.local <= block.size-c.length);
                check(uint64_t(c.ref) + c.length <= raw + c.local);
                end = c.local + c.length;
                block.changes.push_back(c);
            }
            raw += block.size;
            stored += block.packed;
            visible += block.rebuild ? block.size : block.packed;
            blocks.push_back(std::move(block));
        }
        check(!in.remaining && visible == expected);
        size = visible;
    }

    void copy(uint64_t offset, uint8_t *out, size_t count) {
        // All reads hold the session lock. Bound open descriptors even for
        // titles with thousands of small bundles.
        static std::list<std::pair<const Archive*, File>> handles;
        auto entry = std::find_if(handles.begin(), handles.end(),
            [this](const auto& item){return item.first == this;});
        if (entry == handles.end()) {
            File opened(_wfopen(path.c_str(), L"rb"), fclose);
            check(bool(opened));
            handles.emplace_front(this, std::move(opened));
            if (handles.size() > 16) handles.pop_back();
        } else {
            handles.splice(handles.begin(), handles, entry);
        }
        auto& file = handles.front().second;
        check(file && !_fseeki64(file.get(), offset, SEEK_SET));
        check(fread(out, 1, count, file.get()) == count);
    }

    Block* baseAt(uint64_t ref) {
        return std::upper_bound(blocks.data(), blocks.data()+blocks.size(), ref,
            [](uint64_t pos, const Block& candidate){return pos < candidate.raw;}) - 1;
    }

    void schedule(const Block& b, Cache& cache) {
        if (b.codec != 1 || b.size > prefetchLimit || b.packed > prefetchLimit || cache.index.count(&b)) return;
        DecodeJob *slot = nullptr;
        for (auto& job : cache.pending) {
            if (job.block == &b) return;
            if (!job.block) slot = &job;
        }
        if (!slot) return;
        if (!slot->work) slot->work = CreateThreadpoolWork(DecodeJob::run, slot, nullptr);
        if (!slot->work) return;
        slot->input.resize(b.packed);
        copy(b.stored, slot->input.data(), b.packed);
        slot->output = std::make_shared<Bytes>(b.size);
        slot->block = &b;
        slot->done.store(false);
        SubmitThreadpoolWork(slot->work);
    }

    void predict(Block& current, Cache& cache, bool sequential) noexcept {
        // Keep in-flight work for the current block, its neighbours and their bases.
        std::array<const Block*, 2 * (window + 1)> wanted;
        auto end = wanted.begin();
        auto limit = blocks.data() + blocks.size();
        // On a seek, only parallelize blocks already covered by the request.
        for (auto next = &current; next != limit && next - &current <= int(window); ++next) {
            if (!sequential && next->visible >= lastEnd) break;
            *end++ = next;
            // A random delta read often needs a second, distant XZ block.
            if (!sequential && !next->changes.empty() && !cache.index.count(next)) {
                auto base = baseAt(next->changes.front().ref);
                if (base < &current) *end++ = base;
            }
        }
        for (auto& job : cache.pending) {
            if (!job.block || !job.done.load()) continue;
            if (std::find(wanted.begin(), end, job.block) == end) job.take();
        }
        try {
            // Decode the current block on the caller when it isn't already pending.
            for (auto next = wanted.begin()+1; next != end; ++next) schedule(**next, cache);
        } catch (...) {
            // Only a requested block can cause a read error.
        }
    }

    Buffer decode(const Block& b, Cache& cache) {
        if (b.codec == 1) {
            for (auto& job : cache.pending) {
                if (job.block == &b) {
                    if (auto ready = job.take()) return ready;
                    break;
                }
            }
        }
        auto data = std::make_shared<Bytes>(b.size);
        if (b.codec == 0) {
            check(b.size == b.packed);
            copy(b.stored, data->data(), b.size);
            return data;
        }
        Bytes input(b.packed);
        copy(b.stored, input.data(), input.size());
        if (b.codec == 1) {
            check(decodeXZ(input, *data, 64u << 20));
        } else {
            check(b.codec == 2 || b.codec == 3);
            check(LZ4_decompress_safe(reinterpret_cast<const char*>(input.data()),
                reinterpret_cast<char*>(data->data()), b.packed, b.size) == int(b.size));
        }
        return data;
    }

    Buffer get(Block& b, Cache& cache, bool baseOnly = false) {
        auto hit = cache.index.find(&b);
        if (hit != cache.index.end()) {
            ++cache.stats.hits;
            cache.recent.splice(cache.recent.begin(), cache.recent, hit->second);
            return hit->second->second;
        }
        auto data = decode(b, cache);
        // Base ranges never overlap deltas. A mixed block may supply a base
        // without resolving its own deltas, but only cache completed blocks.
        if (baseOnly && !b.changes.empty()) return data;
        for (auto change : b.changes) {
            auto base = baseAt(change.ref);
            while (change.length) {
                check(base != blocks.data()+blocks.size() && change.ref >= base->raw);
                const auto offset = change.ref - base->raw;
                check(offset < base->size);
                const auto start = uint32_t(offset);
                const auto count = std::min(change.length, base->size - start);
                auto source = &*base == &b ? data : get(*base, cache, true);
                auto *dst = data->data() + change.local;
                const auto *src = source->data() + start;
                for (uint32_t j = 0; j < count; ++j) dst[j] ^= src[j];
                change.local += count;
                change.ref += count;
                change.length -= count;
                ++base;
            }
        }
        if (!b.changes.empty()) {
            ++cache.stats.rebuilt;
            if (!b.seen) ++cache.stats.delta;
            b.seen = true;
        }
        cache.insert(b, data);
        return data;
    }

    void read(Cache& cache, uint64_t pos, uint8_t *out, size_t count) {
        check(pos <= size && count <= size-pos);
        const bool sequential = active && pos == lastEnd;
        lastEnd = pos + count;
        if (!active) ++cache.stats.active;
        active = true;
        ++cache.stats.requests;
        cache.stats.bytes += count;
        if (pos < header.size()) {
            const auto n = std::min(count, header.size()-pos);
            std::memcpy(out, header.data()+pos, n);
            pos += n;
            out += n;
            count -= n;
        }
        if (!count) return;
        auto block = std::upper_bound(blocks.begin(), blocks.end(), pos,
            [](uint64_t offset, const Block& b){return offset < b.visible;}) - 1;
        while (count) {
            check(block != blocks.end());
            const auto local = pos - block->visible;
            const size_t length = block->rebuild ? block->size : block->packed;
            check(local < length);
            const auto n = std::min(count, length-local);
            if (block->codec == 1) predict(*block, cache, sequential);
            if (block->rebuild) std::memcpy(out, get(*block, cache)->data()+local, n);
            else copy(block->stored+local, out, n);
            out += n;
            pos += n;
            count -= n;
            ++block;
        }
    }
};

// Each mount owns a separate host process. WinFsp drains callbacks before shutdown.
Cache cache;
std::vector<std::unique_ptr<Archive>> files;
}

extern "C" __declspec(dllexport) int RegisterArchive(const wchar_t *path, const uint8_t *index,
                                                       uint32_t length, uint64_t size) noexcept {
    try {
        files.push_back(std::make_unique<Archive>(path, Cursor{index,length}, size));
        return int(files.size()-1);
    } catch (...) { return -1; }
}

extern "C" __declspec(dllexport) int ReadArchive(uint32_t id, uint64_t offset, uint8_t *out, uint32_t count) noexcept {
    std::lock_guard<std::mutex> guard(cache.lock);
    try {
        files.at(id)->read(cache, offset, out, count);
        return 1;
    } catch (...) { ++cache.stats.errors; return 0; }
}

extern "C" __declspec(dllexport) void ReadStats(Stats *result) {
    std::lock_guard<std::mutex> guard(cache.lock);
    // Called by UnityMount after all WinFsp callbacks have drained.
    for (auto& job : cache.pending) job.close();
    *result = cache.stats;
}
