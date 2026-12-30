#pragma once
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <list>
#include <map>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

namespace pdf {
using std::wstring;
using Handle = void *;
// IFSDK_PAUSE v1 from PDFium's fpdf_progressive.h.
struct Pause {
    int version;
    int (*check)(Pause *);
    void *user;
};
struct Api {
    HMODULE module{};
    template <class T> T symbol(const char *name) {
        auto p = GetProcAddress(module, name);
        if (!p)
            throw std::runtime_error(name);
        return reinterpret_cast<T>(p);
    }
    void (*init)(), (*destroy)();
    Handle (*load)(const void *, size_t, const char *), (*page)(Handle, int);
    unsigned long (*error)();
    int (*count)(Handle);
    float (*width)(Handle), (*height)(Handle);
    Handle (*bitmap)(int, int, int, void *, int);
    int (*begin)(Handle, Handle, int, int, int, int, int, int, Pause *);
    int (*resume)(Handle, Pause *);
    void (*finish)(Handle);
    void (*close)(Handle), (*closePage)(Handle), (*closeBitmap)(Handle);

    Api() {
        wchar_t exe[32768];
        DWORD n = GetModuleFileNameW(nullptr, exe, 32768);
        if (!n || n >= 32768)
            throw std::runtime_error("path");
        auto path = wstring(exe).substr(0, wstring(exe).rfind(L'\\') + 1) + L"pdfium.dll";
        module = LoadLibraryExW(path.c_str(), nullptr,
                                LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR);
        if (!module)
            throw std::runtime_error("pdfium");
#define BIND(key, name) key = symbol<decltype(key)>(#name)
        BIND(init, FPDF_InitLibrary);
        BIND(destroy, FPDF_DestroyLibrary);
        BIND(load, FPDF_LoadMemDocument64);
        BIND(error, FPDF_GetLastError);
        BIND(count, FPDF_GetPageCount);
        BIND(page, FPDF_LoadPage);
        BIND(width, FPDF_GetPageWidthF);
        BIND(height, FPDF_GetPageHeightF);
        BIND(bitmap, FPDFBitmap_CreateEx);
        BIND(begin, FPDF_RenderPageBitmap_Start);
        BIND(resume, FPDF_RenderPage_Continue);
        BIND(finish, FPDF_RenderPage_Close);
        BIND(close, FPDF_CloseDocument);
        BIND(closePage, FPDF_ClosePage);
        BIND(closeBitmap, FPDFBitmap_Destroy);
#undef BIND
        init();
    }
    ~Api() {
        destroy();
        FreeLibrary(module);
    }
};
struct Frame {
    int w{}, h{};
    std::vector<unsigned> pixels;
};
using Image = std::shared_ptr<Frame>;
struct Key {
    int doc{}, page{}, w{}, h{};
    bool operator==(const Key &) const = default;
};
struct File {
    Api &api;
    HANDLE file{INVALID_HANDLE_VALUE}, mapping{};
    void *bytes{};
    Handle doc{};
    size_t sizeBytes{};
    int draws{};
    bool recycle{};
    explicit File(Api &api) : api(api) {}
    File(const File &) = delete;
    ~File() {
        if (doc)
            api.close(doc);
        if (bytes)
            UnmapViewOfFile(bytes);
        if (mapping)
            CloseHandle(mapping);
        if (file != INVALID_HANDLE_VALUE)
            CloseHandle(file);
    }
    int open(const wstring &path) {
        file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                           FILE_ATTRIBUTE_NORMAL, nullptr);
        LARGE_INTEGER size{};
        if (file == INVALID_HANDLE_VALUE || GetFileType(file) != FILE_TYPE_DISK ||
            !GetFileSizeEx(file, &size) || size.QuadPart <= 0)
            return 0;
        mapping = CreateFileMappingW(file, nullptr, PAGE_READONLY, 0, 0, nullptr);
        if (!mapping || !(bytes = MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 0)))
            return 0;
        sizeBytes = size.QuadPart;
        auto started = GetTickCount64();
        doc = api.load(bytes, sizeBytes, nullptr);
        if (!doc)
            return api.error() == 4 ? -1 : 0;
        int count = std::max(0, api.count(doc));
        recycle = sizeBytes >= (256u << 20) && GetTickCount64() - started < 50;
        return count;
    }
    Image draw(Key key, std::atomic_bool *interrupt = nullptr) {
        // PDFium can retain entire embedded streams beyond FPDF_ClosePage.
        // Recreate only the lightweight document handle on the same mapping,
        // never the file or completed frames. Skip expensive-to-parse files.
        if (recycle && ++draws >= 3) {
            auto started = GetTickCount64();
            if (auto fresh = api.load(bytes, sizeBytes, nullptr)) {
                if (api.count(fresh) == api.count(doc)) {
                    api.close(doc);
                    doc = fresh;
                } else {
                    api.close(fresh);
                    recycle = false;
                }
            } else {
                recycle = false;
            }
            if (GetTickCount64() - started >= 50)
                recycle = false;
            draws = 0;
        }
        auto f = std::make_shared<Frame>();
        std::unique_ptr<void, void (*)(Handle)> page(api.page(doc, key.page), api.closePage);
        if (!page)
            return f;
        const double w = api.width(page.get()), h = api.height(page.get());
        if (!std::isfinite(w) || !std::isfinite(h) || w <= 0 || h <= 0)
            return f;
        double scale = std::min(key.w / w, key.h / h);
        int x = std::clamp(int(std::round(scale * w)), 1, 4096);
        int y = std::clamp(int(std::round(scale * h)), 1, 4096);
        f->pixels.assign(size_t(x) * y, 0xffffffff);
        auto bmp = api.bitmap(x, y, 3, f->pixels.data(), 4 * x);
        if (bmp) {
            Pause pause{
                1,
                [](Pause *p) -> int { return p->user && static_cast<std::atomic_bool *>(p->user)->load(); },
                interrupt};
            constexpr int flags = 0x01 | 0x200; // FPDF_ANNOT | FPDF_RENDER_LIMITEDIMAGECACHE
            int status = api.begin(bmp, page.get(), 0, 0, x, y, 0, flags, &pause);
            while (status == 1 && !pause.check(&pause))
                status = api.resume(page.get(), &pause);
            api.finish(page.get());
            api.closeBitmap(bmp);
            if (status == 1)
                return {}; // Cancelled. Never publish a partial bitmap.
            if (status != 2)
                return std::make_shared<Frame>();
            f->w = x;
            f->h = y;
        }
        return f;
    }
};

} // namespace pdf
#include "prefetch.hpp"
namespace pdf {
// The primary worker owns all foreground documents. Helpers only prefetch idle frames.
class Renderer {
    struct Job {
        Key key;
        int priority;
        wstring path;
    };
    struct Entry {
        Key key;
        Image frame;
    };
    Api api;
    std::mutex gate;
    std::condition_variable wake;
    std::list<Job> queue;
    std::list<Entry> cache;
    std::map<int, int> counts;
    size_t used = 0;
    bool stop = false;
    Key active{};
    int activePriority{};
    std::atomic_bool interrupt{};
    size_t budget = 192u << 20;
    ULONGLONG nextCheck{};
    Key warming{};
    int direction = 1;
    static constexpr int idle = 5;

    static bool covers(const Entry &e, Key k) {
        return e.key == k || (e.key.doc == k.doc && e.key.page == k.page && e.frame->w &&
                              (e.frame->w >= k.w || e.frame->h >= k.h));
    }

    void trim() {
        auto now = GetTickCount64();
        if (now >= nextCheck) {
            MEMORYSTATUSEX m{};
            m.dwLength = sizeof(m);
            if (GlobalMemoryStatusEx(&m)) {
                // Memory-mapped PDF pages and transient decoders consume available
                // RAM during warming. Avoid evicting and decoding the same frames
                // on each temporary dip. Shrink aggressively only under pressure.
                auto normal = std::clamp<ULONGLONG>(m.ullTotalPhys / 12, 128ull << 20, 768ull << 20);
                if (m.ullAvailPhys < (320ull << 20))
                    budget = std::max<size_t>(128u << 20, budget / 2);
                else if (m.ullAvailPhys >= (768ull << 20))
                    budget = size_t(normal);
            }
            nextCheck = now + 1000;
        }
        while (used > budget || cache.size() > 512) {
            auto victim = std::prev(cache.end());
            // The currently projected page must survive speculative rendering.
            if (warming.doc && covers(*victim, warming) && cache.size() > 1)
                --victim;
            used -= victim->frame->pixels.size() * 4;
            cache.erase(victim);
        }
    }
    HWND notify;
    struct Input {
        HANDLE mapping;
        size_t length;
    };
    struct Slot {
        Key key{};
        bool requested{};
    };
    Slot slots[2]{};
    std::map<int, Input> inputs;
    std::thread worker;
    std::vector<std::thread> helpers;

    void storeFrame(Key k, Image image) {
        cache.push_front({k, image});
        used += image->pixels.size() * 4;
        trim();
    }
    void assist(Slot &slot) {
        std::unique_ptr<Helper> child;
        int id = 0;
        std::unique_lock guard(gate);
        auto eligible = [&](const Job &j) {
            return j.priority == idle && j.key.doc == warming.doc && inputs.contains(j.key.doc) &&
                   j.key.w <= 4096 && j.key.h <= 4096 && size_t(j.key.w) * j.key.h <= 4096u * 2160;
        };
        while (!stop) {
            wake.wait(guard, [&] {
                return stop || (id && id != warming.doc) || std::any_of(queue.begin(), queue.end(), eligible);
            });
            if (stop)
                break;
            if (id && id != warming.doc) {
                child.reset();
                id = 0;
                continue;
            }
            auto it = std::find_if(queue.begin(), queue.end(), eligible);
            if (it == queue.end())
                continue;
            Key k = it->key;
            Input input = inputs.at(k.doc);
            Resource mapping;
            if (!child || !child->alive()) {
                child.reset();
                if (!DuplicateHandle(GetCurrentProcess(), input.mapping, GetCurrentProcess(), &mapping.value,
                                     FILE_MAP_READ, TRUE, 0))
                    break;
            }
            queue.erase(it);
            slot = {k, false};
            id = k.doc;
            guard.unlock();
            Image frame;
            try {
                if (!child) {
                    child = std::make_unique<Helper>();
                    if (!child->launch(mapping.value, input.length))
                        child.reset();
                }
                if (child)
                    frame = child->draw(k);
            } catch (const std::exception &) {
                frame.reset();
            }
            guard.lock();
            bool requested = slot.requested;
            slot = {};
            if (stop)
                break;
            if (counts.contains(k.doc)) {
                if (frame)
                    storeFrame(k, frame);
                if (requested)
                    PostMessageW(notify, WM_APP + 1, k.doc, 0);
            }
            if (!frame)
                break; // Let the primary worker handle remaining jobs.
        }
    }

    void run() {
        std::map<int, std::unique_ptr<File>> files;
        std::unique_lock lock(gate);
        while (true) {
            wake.wait(lock, [&] { return stop || !queue.empty(); });
            if (stop)
                break;
            auto next = std::min_element(queue.begin(), queue.end(),
                                         [](auto &a, auto &b) { return a.priority < b.priority; });
            Job job = std::move(*next);
            queue.erase(next);
            auto k = active = job.key;
            activePriority = job.priority;
            interrupt = false;
            lock.unlock();
            if (k.page == -2)
                files.erase(k.doc);
            else if (k.page == -1) {
                auto file = std::make_unique<File>(api);
                int n = file->open(job.path);
                if (n > 0)
                    files[k.doc] = std::move(file);
                std::lock_guard guard(gate);
                if (counts.contains(k.doc)) {
                    counts[k.doc] = n;
                    if (n > 0 && files.at(k.doc)->sizeBytes >= (256u << 20))
                        inputs[k.doc] = {files.at(k.doc)->mapping, files.at(k.doc)->sizeBytes};
                }
            } else if (files.contains(k.doc)) {
                Image image;
                try {
                    image = files.at(k.doc)->draw(k, &interrupt);
                } catch (const std::bad_alloc &) {
                    image = std::make_shared<Frame>();
                }
                std::lock_guard guard(gate);
                if (image && counts.contains(k.doc)) {
                    storeFrame(k, image);
                }
            }
            lock.lock();
            active = {};
            if (!stop && activePriority != idle)
                PostMessageW(notify, WM_APP + 1, k.doc, activePriority);
        }
    }

  public:
    explicit Renderer(HWND window) : notify(window), worker([this] { run(); }) {
        SYSTEM_INFO sys{};
        GetSystemInfo(&sys);
        MEMORYSTATUSEX m{};
        m.dwLength = sizeof(m);
        if (!window || sys.dwNumberOfProcessors < 4 || !GlobalMemoryStatusEx(&m) ||
            m.ullAvailPhys < (2ull << 30))
            return;
        try {
            for (auto &slot : slots)
                helpers.emplace_back([this, &slot] { assist(slot); });
        } catch (const std::exception &) { /* Primary rendering remains available. */
        }
    }
    ~Renderer() {
        {
            std::lock_guard lock(gate);
            stop = true;
            interrupt = true;
        }
        wake.notify_all();
        for (auto &t : helpers)
            t.join();
        worker.join();
    }
    // Schedule full display frames only. Leave room for thumbnails and other windows.
    void warm(Key focus) {
        std::lock_guard lock(gate);
        focus.w = std::min(focus.w, 4096);
        focus.h = std::min(focus.h, 4096);
        if (warming == focus)
            return;
        if (warming.doc != focus.doc)
            direction = 1;
        else if (std::abs(focus.page - warming.page) == 1)
            direction = focus.page > warming.page ? 1 : -1;
        warming = focus;
        wake.notify_all();
        queue.remove_if([](auto &j) { return j.priority == idle; });
        if (!counts.contains(focus.doc) || focus.w <= 0 || focus.h <= 0)
            return;
        const int n = counts.at(focus.doc);
        const size_t bytes = size_t(focus.w) * focus.h * 4;
        const int capacity = std::min({n, 64, int(budget * 7 / 8 / bytes)});
        std::vector<int> pages{focus.page};
        auto schedule = [&](int page) {
            if (page < 0 || page >= n || int(pages.size()) >= capacity ||
                std::find(pages.begin(), pages.end(), page) != pages.end())
                return;
            pages.push_back(page);
            Key k{focus.doc, page, focus.w, focus.h};
            if (active == k || slots[0].key == k || slots[1].key == k ||
                std::any_of(queue.begin(), queue.end(), [&](auto &j) { return j.key == k; }) ||
                std::any_of(cache.begin(), cache.end(), [&](auto &e) { return covers(e, k); }))
                return;
            // The same full frame can serve the filmstrip without a second decode.
            queue.remove_if([&](auto &j) {
                return j.key.doc == focus.doc && j.key.page == page && j.priority == 3 && k.w >= j.key.w &&
                       k.h >= j.key.h;
            });
            queue.push_back({k, idle, {}});
        };
        // Fill ahead in reading order. Don't seek back to both ends on each key.
        schedule(focus.page + direction);
        schedule(focus.page - direction);
        if (focus.page == 0)
            schedule(n - 1);
        if (focus.page == n - 1)
            schedule(0);
        for (int i = 2; i < capacity; ++i)
            schedule(focus.page + i * direction);
        for (int i = 2; i < capacity; ++i)
            schedule(focus.page - i * direction);
    }
    void open(int id, const wstring &path) {
        std::lock_guard lock(gate);
        if (activePriority >= 2)
            interrupt = true;
        counts[id] = -2;
        queue.push_back({{id, -1}, 1, path});
        wake.notify_all();
    }
    int count(int id) {
        std::lock_guard lock(gate);
        return counts.at(id);
    }
    void cancel(int id, int fromPriority) {
        std::lock_guard lock(gate);

        queue.remove_if([&](auto &j) {
            return j.key.doc == id && j.key.page >= 0 && (j.priority != idle || fromPriority == 0) &&
                   j.priority >= fromPriority;
        });
    }
    void close(int id) {
        std::lock_guard lock(gate);
        counts.erase(id);
        inputs.erase(id);
        if (warming.doc == id)
            warming = {};
        if (active.doc == id)
            interrupt = true;
        queue.remove_if([&](auto &j) { return j.key.doc == id; });
        cache.remove_if([&](auto &e) {
            if (e.key.doc != id)
                return false;
            used -= e.frame->pixels.size() * 4;
            return true;
        });
        queue.push_front({{id, -2}, -1, {}});
        wake.notify_all();
    }
    // While keys repeat, show only complete frames between the last visible
    // page and the current destination. Never enqueue work for skipped pages.
    Image between(Key &goal, int shown) {
        std::lock_guard lock(gate);
        Image result;
        int closest = shown;
        for (auto &e : cache) {
            int p = e.key.page;
            if (!(shown < goal.page ? closest < p && p < goal.page : goal.page < p && p < closest))
                continue;
            if (e.frame->w && covers(e, {goal.doc, p, goal.w, goal.h})) {
                closest = p;
                result = e.frame;
            }
        }
        goal.page = closest;
        return result;
    }

    Image request(Key k, int priority, bool consecutive = false) {
        std::lock_guard lock(gate);
        k.w = std::clamp(k.w, 1, 4096);
        k.h = std::clamp(k.h, 1, 4096);
        if (!counts.contains(k.doc) || k.page < 0 || k.page >= counts.at(k.doc))
            return {};
        // A larger rendering of this page can serve smaller windows too.
        // Match actual fitted dimensions, including portrait pages.
        // Never expose an undersized frame, including on a pending or promoted request.
        for (auto it = cache.begin(); it != cache.end(); ++it) {
            if (it->key.doc != k.doc || it->key.page != k.page)
                continue;
            if (covers(*it, k)) {
                cache.splice(cache.begin(), cache, it);
                return cache.front().frame;
            }
        }
        for (auto &slot : slots)
            if (slot.key.doc == k.doc && slot.key.page == k.page && slot.key.w >= k.w && slot.key.h >= k.h) {
                slot.requested = true;
                return {};
            }
        if (active == k) {
            activePriority = std::min(activePriority, priority);
            if (priority == 0)
                interrupt = false;
            return {};
        }
        if (priority == 0 && active.page >= 0 && active.doc &&
            (active.doc != k.doc || active.page != k.page)) {
            bool onWay = consecutive && active.doc == k.doc && active.w == k.w && active.h == k.h &&
                         ((warming.page < active.page && active.page < k.page) ||
                          (k.page < active.page && active.page < warming.page));
            if (onWay)
                activePriority = 0;
            else
                interrupt = true;
        }
        for (auto &q : queue)
            if (q.key == k) {
                q.priority = std::min(priority, q.priority);
                return {};
            }
        // Avoid decoding the same page twice while a larger job is pending.
        if (priority > 0) {
            auto pendingCovers = [&](Key other) {
                return other.doc == k.doc && other.page == k.page && other.w >= k.w && other.h >= k.h;
            };
            if (pendingCovers(active)) {
                activePriority = std::min(activePriority, priority);
                return {};
            }
            for (auto &q : queue)
                if (pendingCovers(q.key)) {
                    q.priority = std::min(q.priority, priority);
                    return {};
                }
        }
        if (queue.size() < 512 || priority <= 1) {
            queue.push_back({k, priority, {}});
            wake.notify_all();
        }
        return {};
    }
};
} // namespace pdf
