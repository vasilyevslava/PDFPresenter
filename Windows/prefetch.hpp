#pragma once
// Included after pdf::File. Each process owns its PDFium state; the only
// shared data are a read-only PDF mapping and one bounded bitmap mailbox.
namespace pdf {
struct Resource {
    HANDLE value{};
    Resource() = default;
    Resource(const Resource &) = delete;
    ~Resource() {
        if (value)
            CloseHandle(value);
    }
};
struct Mailbox {
    Key key;
    int w, h;
    unsigned pixels[4096 * 2160];
};
struct MailView {
    Mailbox *data{};
    ~MailView() {
        if (data)
            UnmapViewOfFile(data);
    }
};

inline int prepareSlides(wchar_t **args) {
    auto handle = [&](int i) { return reinterpret_cast<HANDLE>(_wcstoui64(args[i], nullptr, 10)); };
    HANDLE request = handle(4), ready = handle(5);
    MailView mailbox{static_cast<Mailbox *>(MapViewOfFile(handle(3), FILE_MAP_WRITE, 0, 0, sizeof(Mailbox)))};
    if (!mailbox.data)
        return 1;
    Api api;
    File file(api);
    file.mapping = handle(2);
    file.sizeBytes = _wcstoui64(args[6], nullptr, 10);
    if (!file.sizeBytes)
        return 1;
    file.bytes = MapViewOfFile(file.mapping, FILE_MAP_READ, 0, 0, file.sizeBytes);
    if (!file.bytes || !(file.doc = api.load(file.bytes, file.sizeBytes, nullptr)))
        return 1;
    file.recycle = true;
    auto &m = *mailbox.data;
    while (WaitForSingleObject(request, 30000) == WAIT_OBJECT_0) {
        auto k = m.key;
        if (k.page < 0)
            break;
        if (k.page >= api.count(file.doc) || k.w < 1 || k.h < 1 || k.w > 4096 || k.h > 4096 ||
            size_t(k.w) * k.h > std::size(m.pixels))
            return 1;
        auto frame = file.draw(k);
        if (!frame || !frame->w || frame->pixels.size() > std::size(m.pixels))
            return 1;
        m.w = frame->w;
        m.h = frame->h;
        std::copy(frame->pixels.begin(), frame->pixels.end(), m.pixels);
        if (!SetEvent(ready))
            return 1;
    }
    return 0;
}

class Helper {
    Resource process, request, ready, output;
    MailView view;

  public:
    bool launch(HANDLE mapping, size_t length) {
        SECURITY_ATTRIBUTES sa{sizeof(sa), nullptr, TRUE};
        request.value = CreateEventW(&sa, FALSE, FALSE, nullptr);
        ready.value = CreateEventW(&sa, FALSE, FALSE, nullptr);
        output.value =
            CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(Mailbox), nullptr);
        if (!request.value || !ready.value || !output.value)
            return false;
        view.data =
            static_cast<Mailbox *>(MapViewOfFile(output.value, FILE_MAP_WRITE, 0, 0, sizeof(Mailbox)));
        if (!view.data)
            return false;

        HANDLE handles[]{mapping, output.value, request.value, ready.value};
        wchar_t exe[32768];
        DWORD n = GetModuleFileNameW(nullptr, exe, std::size(exe));
        if (!n || n >= std::size(exe))
            return false;
        wstring cmd = L"\"" + wstring(exe) + L"\" --prepare-slides";
        for (auto h : handles)
            cmd += L" " + std::to_wstring(reinterpret_cast<ULONG_PTR>(h));
        cmd += L" " + std::to_wstring(length);

        STARTUPINFOEXW si{};
        si.StartupInfo.cb = sizeof(si);
        SIZE_T bytes{};
        InitializeProcThreadAttributeList(nullptr, 1, 0, &bytes);
        std::vector<unsigned char> storage(bytes);
        si.lpAttributeList = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
        if (!InitializeProcThreadAttributeList(si.lpAttributeList, 1, 0, &bytes))
            return false;
        PROCESS_INFORMATION pi{};
        bool ok =
            UpdateProcThreadAttribute(si.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles,
                                      sizeof(handles), nullptr, nullptr) &&
            CreateProcessW(exe, cmd.data(), nullptr, nullptr, TRUE,
                           EXTENDED_STARTUPINFO_PRESENT | CREATE_NO_WINDOW | BELOW_NORMAL_PRIORITY_CLASS,
                           nullptr, nullptr, &si.StartupInfo, &pi);
        DeleteProcThreadAttributeList(si.lpAttributeList);
        if (!ok)
            return false;
        CloseHandle(pi.hThread);
        process.value = pi.hProcess;
        return true;
    }
    bool alive() const { return process.value && WaitForSingleObject(process.value, 0) == WAIT_TIMEOUT; }
    Image draw(Key key) {
        auto &m = *view.data;
        m.key = key;
        HANDLE events[]{ready.value, process.value};
        if (!SetEvent(request.value) || WaitForMultipleObjects(2, events, FALSE, 30000) != WAIT_OBJECT_0)
            return {};
        int w = m.w, h = m.h;
        if (w < 1 || h < 1 || w > key.w || h > key.h || size_t(w) * h > std::size(m.pixels))
            return {};
        auto f = std::make_shared<Frame>();
        f->w = w;
        f->h = h;
        f->pixels.assign(m.pixels, m.pixels + size_t(w) * h);
        return f;
    }
    ~Helper() {
        if (alive()) {
            view.data->key.page = -1;
            SetEvent(request.value);
        }
    }
};
} // namespace pdf
