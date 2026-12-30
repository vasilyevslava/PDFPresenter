#include "pdf.hpp"
#include <windowsx.h>
#include <commdlg.h>
#include <shellapi.h>
#include <dwmapi.h>
#include <cwctype>
#include <optional>

using std::clamp;
using std::max;
using std::min;
using std::to_wstring;
using std::wstring;

namespace {
constexpr wchar_t windowClass[] = L"PDFPresenter.Native";
constexpr wchar_t appName[] = L"PDFPresenter";
constexpr UINT receive = WM_APP + 2;
constexpr ULONG_PTR requestTag = 0x50504631;
HINSTANCE instance;
HWND broker;
std::unique_ptr<pdf::Renderer> renderer;
struct Monitor {
    wstring device;
    RECT area, work;
    bool primary;
};
std::vector<Monitor> monitors() {
    std::vector<Monitor> list;
    EnumDisplayMonitors(
        nullptr, nullptr,
        [](HMONITOR h, HDC, LPRECT, LPARAM data) -> BOOL {
            MONITORINFOEXW info{};
            info.cbSize = sizeof(info);
            if (GetMonitorInfoW(h, &info))
                reinterpret_cast<std::vector<Monitor> *>(data)->push_back(
                    {info.szDevice, info.rcMonitor, info.rcWork, (info.dwFlags & MONITORINFOF_PRIMARY) != 0});
            return TRUE;
        },
        reinterpret_cast<LPARAM>(&list));
    return list;
}
int width(RECT r) { return int(r.right - r.left); }
int height(RECT r) { return int(r.bottom - r.top); }
RECT client(HWND h) {
    RECT r{};
    GetClientRect(h, &r);
    return r;
}
RECT bounds(HWND h) {
    RECT r{};
    GetWindowRect(h, &r);
    return r;
}
int px(HWND h, int dip) { return MulDiv(dip, GetDpiForWindow(h), 96); }
void refresh(HWND h) {
    if (h)
        InvalidateRect(h, nullptr, FALSE);
}
void activate(HWND h) {
    if (IsIconic(h))
        ShowWindow(h, SW_RESTORE);
    SetForegroundWindow(h);
}
wstring preferred;
Monitor target(HWND origin) {
    auto list = monitors();
    for (auto &m : list)
        if (m.device == preferred)
            return m;
    for (auto &m : list)
        if (!m.primary)
            return m;
    if (!list.empty())
        return list.front();
    return {L"", bounds(origin), bounds(origin), true};
}
void chooseMonitor(HWND h) {
    auto list = monitors();
    HMENU menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING | (preferred.empty() ? MF_CHECKED : 0), 1, L"Автоматически");
    for (size_t i = 0; i < list.size(); ++i) {
        auto &m = list[i];
        auto text = L"Экран " + to_wstring(i + 1) + (m.primary ? L" · Основной" : L"") + L"   " +
                    to_wstring(width(m.area)) + L" × " + to_wstring(height(m.area));
        AppendMenuW(menu, MF_STRING | (preferred == m.device ? MF_CHECKED : 0), i + 2, text.c_str());
    }
    POINT p{};
    GetCursorPos(&p);
    int id = TrackPopupMenu(menu, TPM_RETURNCMD, p.x, p.y, 0, h, nullptr);
    DestroyMenu(menu);
    if (id)
        preferred = id == 1 ? L"" : list.at(id - 2).device;
}

enum Action { None, Open, Screen, Start, Current, Prev, Next, Jump, End, Loop, Resume, TabPage = 100 };
struct Button {
    RECT box;
    int command;
};
struct View {
    std::vector<Button> buttons;
    int hover = None, pressed = None, focus = None;
    int hit(POINT p) const {
        for (auto &b : buttons)
            if (PtInRect(&b.box, p))
                return b.command;
        return None;
    }
};
struct Document {
    int id{}, count{}, page{}, railWidth{}, row{}, viewport{}, wheel{};
    // Half a row per detent. Keep precision even for one-unit touchpad events.
    static constexpr int units = 2 * WHEEL_DELTA;
    long long scroll{};
    long long limit() const { return row ? max(0LL, 1LL * count * units - 1LL * viewport * units / row) : 0; }
    void invalidateRail(HWND h) const {
        RECT r = client(h);
        r.right = railWidth;
        InvalidateRect(h, &r, FALSE);
    }
    wstring path, message;
    View view;
};
std::map<HWND, Document> docs;
SIZE lastSize{980, 680};
int serial = 0;
HWND control{}, audience{}, owner{}, pending{};
int startPage{}, shown{}, wanted{};
bool consecutive{};
RECT lastControl{};
Monitor display;
pdf::Image frame;
ULONGLONG started{};
bool loop{}, paused{}, yielded{}, front{}, jumping{}, dragging{};
wstring digits, feedback;
View remote;
double zoom = 1, offsetX = 0, offsetY = 0;
POINT previous{};
pdf::Image slide(int, int, RECT, int);
void updateShow();
void stopShow();
void command(HWND, int);
void navigate(int);
void load(wstring);
void start(HWND, int);
void resetZoom() {
    zoom = 1;
    offsetX = offsetY = 0;
    dragging = false;
    if (audience && GetCapture() == audience)
        ReleaseCapture();
}

COLORREF gray(int v) { return RGB(v, v, v); }
struct Canvas {
    HWND h;
    PAINTSTRUCT ps{};
    HDC dest, dc;
    HBITMAP buffer{};
    HGDIOBJ original;
    int w, hgt;
    View *view;
    bool dark;
    Canvas(HWND window, View *view = nullptr, bool dark = false) : h(window), view(view), dark(dark) {
        auto r = client(h);
        w = width(r);
        hgt = height(r);
        dest = BeginPaint(h, &ps);
        // The entire slide is already buffered. Copy it once, drawing only
        // the letterbox bars around it, never clearing the slide itself.
        if (h == audience && zoom == 1 && frame && frame->w) {
            dc = dest;
            return;
        }
        dc = CreateCompatibleDC(dest);
        buffer = CreateCompatibleBitmap(dest, max(1, width(ps.rcPaint)), max(1, height(ps.rcPaint)));
        original = SelectObject(dc, buffer);
        SetViewportOrgEx(dc, -ps.rcPaint.left, -ps.rcPaint.top, nullptr);
        SetBkMode(dc, TRANSPARENT);
        if (view)
            view->buttons.clear();
    }
    ~Canvas() {
        if (dc == dest) {
            EndPaint(h, &ps);
            return;
        }
        auto r = ps.rcPaint;
        BitBlt(dest, r.left, r.top, width(r), height(r), dc, r.left, r.top, SRCCOPY);
        SelectObject(dc, original);
        DeleteObject(buffer);
        DeleteDC(dc);
        EndPaint(h, &ps);
    }
    int d(int n) const { return px(h, n); }
    void fill(RECT r, int color, int radius = 0) {
        auto brush = CreateSolidBrush(gray(color));
        if (radius) {
            auto old = SelectObject(dc, brush), pen = SelectObject(dc, GetStockObject(NULL_PEN));
            RoundRect(dc, r.left, r.top, r.right, r.bottom, d(radius * 2), d(radius * 2));
            SelectObject(dc, pen);
            SelectObject(dc, old);
        } else
            FillRect(dc, &r, brush);
        DeleteObject(brush);
    }
    void text(RECT r, const wstring &s, int size, int color, bool bold = false, int align = DT_CENTER) {
        auto font = CreateFontW(-d(size), 0, 0, 0, bold ? 600 : 400, 0, 0, 0, DEFAULT_CHARSET, 0, 0,
                                CLEARTYPE_QUALITY, 0, L"Segoe UI");
        auto old = SelectObject(dc, font);
        SetTextColor(dc, gray(color));
        DrawTextW(dc, s.c_str(), -1, &r, align | DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS);
        SelectObject(dc, old);
        DeleteObject(font);
    }
    void button(RECT r, int id, const wstring &label, bool accent = false, bool enabled = true,
                int size = 13) {
        if (enabled)
            view->buttons.push_back({r, id});
        int bg = accent ? (dark ? 244 : 32) : (dark ? 36 : 255);
        if (enabled && (view->hover == id || view->focus == id))
            bg = accent ? (dark ? 212 : 62) : (dark ? 58 : 239);
        if (enabled && view->pressed == id)
            bg = accent ? (dark ? 190 : 83) : (dark ? 78 : 220);
        fill(r, bg, 7);
        text(r, label, size, !enabled ? 145 : (dark != accent ? 244 : 32), true);
    }
    void image(RECT r, const pdf::Image &img, bool transform = false) {
        if (!img || width(r) <= 0 || height(r) <= 0)
            return;
        if (!img->w) {
            text(r, L"Ошибка чтения страницы", 13, 125);
            return;
        }
        double scale = min(double(width(r)) / img->w, double(height(r)) / img->h) * (transform ? zoom : 1);
        int x = max(1, int(round(img->w * scale))), y = max(1, int(round(img->h * scale)));
        if (transform) {
            double mx = max(0, x - width(r)) * .5, my = max(0, y - height(r)) * .5;
            offsetX = clamp(offsetX, -mx, mx);
            offsetY = clamp(offsetY, -my, my);
        }
        int left = r.left + (width(r) - x) / 2 + (transform ? int(offsetX) : 0);
        int top = r.top + (height(r) - y) / 2 + (transform ? int(offsetY) : 0);
        if (dc == dest) {
            if (top > 0)
                fill({0, 0, w, top}, 0);
            if (top + y < hgt)
                fill({0, top + y, w, hgt}, 0);
            if (left > 0)
                fill({0, top, left, top + y}, 0);
            if (left + x < w)
                fill({left + x, top, w, top + y}, 0);
        }
        BITMAPINFO info{};
        info.bmiHeader = {sizeof(BITMAPINFOHEADER), img->w, -img->h, 1, 32, BI_RGB, 0, 0, 0, 0, 0};
        if (x == img->w && y == img->h) {
            SetDIBitsToDevice(dc, left, top, x, y, 0, 0, 0, y, img->pixels.data(), &info, DIB_RGB_COLORS);
            return;
        }
        SetStretchBltMode(dc, dc == dest && scale > 1 ? COLORONCOLOR : HALFTONE);
        SetBrushOrgEx(dc, 0, 0, nullptr);
        StretchDIBits(dc, left, top, x, y, 0, 0, img->w, img->h, img->pixels.data(), &info, DIB_RGB_COLORS,
                      SRCCOPY);
    }
};
void selectPage(HWND h, int page) {
    auto &doc = docs.at(h);
    if (doc.count <= 0)
        return;
    doc.page = clamp(page, 0, doc.count - 1);
    if (h != owner)
        renderer->cancel(doc.id, 1);
    if (doc.row)
        doc.scroll = max(0, doc.page - doc.viewport / doc.row / 2) * 1LL * Document::units;
    refresh(h);
}
void paintDocument(HWND h, Document &doc) {
    Canvas c(h, &doc.view);
    int w = c.w, H = c.hgt;
    bool mini = w < c.d(600) || H < c.d(210);
    int bar = c.d(mini ? 35 : 60), top = mini ? 0 : bar, bottom = mini ? H - bar : H;
    int rail = doc.railWidth = min(c.d(174), w / 5);
    int row = doc.row = min(c.d(124), max(c.d(50), rail * 3 / 4));
    int pad = c.d(mini ? 3 : 16);
    c.fill({0, 0, w, H}, 242);
    c.fill({0, top, rail, bottom}, 247);
    c.fill({rail - 1, top, rail, bottom}, 222);
    if (doc.count > 0) {
        doc.viewport = max(1, bottom - top);
        doc.scroll = clamp(doc.scroll, 0LL, doc.limit());
        if (c.ps.rcPaint.right > rail) {
            auto img =
                h == owner && shown == doc.page && frame
                    ? frame
                    : renderer->request({doc.id, doc.page, w - rail - 2 * pad, bottom - top - 2 * pad}, 1);
            if (img && img->w && !owner && !pending && GetForegroundWindow() == h) {
                auto r = target(h).area;
                slide(doc.id, doc.page, r, 2);
                renderer->warm({doc.id, doc.page, width(r), height(r)});
            }
            c.image({rail + pad, top + pad, w - pad, bottom - pad}, img);
        }
        int saved = SaveDC(c.dc);
        IntersectClipRect(c.dc, 0, top, rail, bottom);
        int first = int(doc.scroll / Document::units);
        int startY = top - int(doc.scroll % Document::units * row / Document::units);
        for (int i = first, y = startY; i < doc.count && y < bottom; ++i, y += row) {
            int g = c.d(4);
            RECT slot{g, y + g, rail - g, y + row - g};
            RECT hit{}, clip{0, top, rail, bottom};
            if (IntersectRect(&hit, &slot, &clip))
                doc.view.buttons.push_back({hit, TabPage + i});
            if (i == doc.page)
                c.fill(slot, 229, 7);
            else if (doc.view.hover == TabPage + i)
                c.fill(slot, 237, 7);
            RECT thumb{g * 2, y + 2 * g, rail - 2 * g, y + row - c.d(21)};
            c.image(thumb, renderer->request({doc.id, i, width(thumb), height(thumb)}, 3));
            c.text({0, thumb.bottom, rail, y + row - g}, to_wstring(i + 1), 11, 80, i == doc.page);
        }
        RestoreDC(c.dc, saved);
        if (doc.limit() > 0) {
            int track = bottom - top, len = max(c.d(8), int(double(track) * track / row / doc.count));
            int y = top + int(double(track - len) * doc.scroll / doc.limit());
            c.fill({rail - c.d(3), y, rail, y + len}, 170);
        }
    } else {
        c.text({rail + pad, top, w - pad, bottom}, doc.message.empty() ? L"Перетащите PDF сюда" : doc.message,
               mini ? 11 : 16, 96);
    }
    int y = mini ? bottom : 0;
    c.fill({0, y, w, y + bar}, 255);
    c.fill({0, mini ? y : bar - 1, w, mini ? y + 1 : bar}, 222);
    bool ok = doc.count > 0;
    if (mini) {
        int gap = c.d(2), fs = w < c.d(365) ? 11 : 12;
        auto btn = [&](int a, int b, int id, const wchar_t *name) {
            c.button({a * w / 100 + gap, y + gap, b * w / 100 - gap, H - gap}, id, name, id == Start,
                     id <= Screen || ok, fs);
        };
        btn(0, 24, Open, L"Открыть");
        btn(24, 44, Screen, L"Экран");
        btn(44, 68, Start, L"С начала");
        btn(68, 100, Current, L"С текущего");
    } else {
        c.button({c.d(12), c.d(12), c.d(132), c.d(48)}, Open, L"Открыть PDF");
        c.button({c.d(138), c.d(12), c.d(302), c.d(48)}, Screen, L"Настройки экрана ▾");
        c.button({w - c.d(270), c.d(12), w - c.d(146), c.d(48)}, Start, L"▶  С начала", true, ok);
        c.button({w - c.d(140), c.d(12), w - c.d(10), c.d(48)}, Current, L"С текущего", false, ok);
    }
}
void pick(HWND h) {
    std::vector<wchar_t> paths(65536);
    OPENFILENAMEW dialog{};
    dialog.lStructSize = sizeof(dialog);
    dialog.hwndOwner = h;
    dialog.lpstrFilter = L"PDF (*.pdf)\0*.pdf\0";
    dialog.lpstrFile = paths.data();
    dialog.nMaxFile = paths.size();
    dialog.Flags = OFN_EXPLORER | OFN_ALLOWMULTISELECT | OFN_FILEMUSTEXIST | OFN_NOCHANGEDIR;
    if (!GetOpenFileNameW(&dialog))
        return;
    wstring first = paths.data();
    auto p = paths.data() + first.size() + 1;
    if (!*p)
        load(first);
    else
        for (int i = 0; *p && i < 64; ++i, p += wcslen(p) + 1)
            load(first + L"\\" + p);
}
HWND makeWindow(const wchar_t *name, DWORD style, RECT r, DWORD ex = 0) {
    return CreateWindowExW(ex, windowClass, name, style, r.left, r.top, width(r), height(r), nullptr, nullptr,
                           instance, nullptr);
}
void load(wstring path) {
    if (!path.empty()) {
        wchar_t full[32768];
        DWORD n = GetFullPathNameW(path.c_str(), 32768, full, nullptr);
        if (!n || n >= 32768)
            return;
        path = full;
        if (path.size() < 5 || _wcsicmp(path.c_str() + path.size() - 4, L".pdf"))
            return;
        if (path.starts_with(L"\\\\.\\") || path.starts_with(L"\\\\?\\"))
            return;
        HANDLE input = CreateFileW(path.c_str(), FILE_READ_ATTRIBUTES,
                                   FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
                                   OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (input != INVALID_HANDLE_VALUE) {
            DWORD size = GetFinalPathNameByHandleW(input, full, 32768, FILE_NAME_NORMALIZED);
            CloseHandle(input);
            if (size && size < 32768)
                path = full;
        }
    }
    HWND empty{};
    for (auto &[hw, d] : docs) {
        if (!path.empty() && !_wcsicmp(d.path.c_str(), path.c_str())) {
            activate(hw);
            return;
        }
        if (d.path.empty())
            empty = hw;
    }
    HWND h = empty;
    if (!h) {
        int scale = GetDpiForSystem();
        int w = MulDiv(lastSize.cx, scale, 96), H = MulDiv(lastSize.cy, scale, 96);
        RECT area{};
        SystemParametersInfoW(SPI_GETWORKAREA, 0, &area, 0);
        w = min(w, width(area));
        H = min(H, height(area));
        int x = area.left + (width(area) - w) / 2, y = area.top + (height(area) - H) / 2;
        h = makeWindow(appName, WS_OVERLAPPEDWINDOW, {x, y, x + w, y + H});
        if (!h)
            return;
        docs.try_emplace(h);
        DragAcceptFiles(h, TRUE);
    }
    if (!path.empty()) {
        auto &d = docs.at(h);
        d.id = ++serial;
        d.path = path;
        d.count = -2;
        d.message = L"Открытие…";
        SetWindowTextW(h, path.substr(path.find_last_of(L"\\/") + 1).c_str());
        renderer->open(d.id, path);
    }
    ShowWindow(h, SW_SHOW);
    activate(h);
    refresh(h);
}
bool powerPoint() {
    HWND found{};
    EnumWindows(
        [](HWND h, LPARAM data) -> BOOL {
            wchar_t name[64]{};
            if (!IsWindowVisible(h) || IsIconic(h) || !GetClassNameW(h, name, 64) ||
                _wcsicmp(name, L"screenClass"))
                return TRUE;
            auto r = bounds(h), a = display.area;
            if (r.left > a.left + 2 || r.top > a.top + 2 || r.right < a.right - 2 || r.bottom < a.bottom - 2)
                return TRUE;
            DWORD pid{}, hidden{};
            if (SUCCEEDED(DwmGetWindowAttribute(h, DWMWA_CLOAKED, &hidden, sizeof hidden)) && hidden)
                return TRUE;
            GetWindowThreadProcessId(h, &pid);
            auto proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
            if (!proc)
                return TRUE;
            wchar_t exe[32768];
            DWORD n = 32768;
            bool ok = QueryFullProcessImageNameW(proc, 0, exe, &n) && n > 12 &&
                      !_wcsicmp(exe + n - 12, L"POWERPNT.EXE");
            CloseHandle(proc);
            if (!ok)
                return TRUE;
            *reinterpret_cast<HWND *>(data) = h;
            return FALSE;
        },
        reinterpret_cast<LPARAM>(&found));
    return found != nullptr;
}
void layer() {
    if (!audience || paused)
        return;
    const bool ppt = powerPoint();
    auto r = display.area;
    if (ppt) {
        if (!yielded)
            SetWindowPos(audience, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    } else {
        SetWindowPos(audience, front ? HWND_NOTOPMOST : HWND_TOPMOST, r.left, r.top, width(r), height(r),
                     SWP_NOACTIVATE);
        if (yielded && control && !IsIconic(control))
            activate(control);
    }
    yielded = ppt;
}
void rememberControl() {
    if (control && !IsIconic(control) && !IsZoomed(control))
        lastControl = bounds(control);
}
void placeControl() {
    auto list = monitors();
    RECT r = display.work;
    for (auto &m : list)
        if (m.device != display.device) {
            r = m.work;
            break;
        }
    RECT intersection{};
    if (IntersectRect(&intersection, &lastControl, &r) && width(intersection) >= 100 &&
        height(intersection) >= 50) {
        r = lastControl;
    } else {
        int w = min(width(r), width(lastControl) > 0 ? width(lastControl) : px(control, 950));
        int h = min(height(r), height(lastControl) > 0 ? height(lastControl) : px(control, 580));
        r.left += (width(r) - w) / 2;
        r.top += (height(r) - h) / 2;
        r.right = r.left + w;
        r.bottom = r.top + h;
    }
    if (!IsIconic(control) && !IsZoomed(control))
        MoveWindow(control, r.left, r.top, width(r), height(r), TRUE);
}
void stopShow() {
    pending = nullptr;
    rememberControl();
    auto a = audience, c = control;
    audience = control = owner = nullptr;
    frame.reset();
    renderer->warm({});
    if (a)
        DestroyWindow(a);
    if (c)
        DestroyWindow(c);
    paused = front = yielded = jumping = dragging = false;
    digits.clear();
    feedback.clear();
}
void start(HWND h, int page) {
    if (!docs.contains(h) || docs.at(h).count <= 0)
        return;
    pending = h;
    startPage = page;
    updateShow();
}
pdf::Image slide(int id, int index, RECT r, int priority) {
    return renderer->request({id, index, width(r), height(r)}, priority);
}
void updateShow() {
    if (pending) {
        auto monitor = target(pending);
        auto &d = docs.at(pending);
        auto next = slide(d.id, startPage, monitor.area, 0);
        if (!next)
            return;
        if (!next->w) {
            pending = nullptr;
            MessageBoxW(owner, L"Не удалось подготовить слайд.", appName, MB_ICONERROR);
            return;
        }
        auto a = makeWindow(L"PDFPresenter — Экран", WS_POPUP, monitor.area, WS_EX_TOOLWINDOW);
        if (!a) {
            pending = nullptr;
            return;
        }
        if (!control) {
            control = makeWindow(L"PDFPresenter — Докладчик", WS_OVERLAPPEDWINDOW, {20, 20, 900, 570});
            if (!control) {
                DestroyWindow(a);
                pending = nullptr;
                return;
            }
        }
        if (audience)
            rememberControl();
        auto old = audience;
        audience = a;
        owner = pending;
        pending = nullptr;
        display = monitor;
        consecutive = false;
        shown = wanted = startPage;
        frame = next;
        started = GetTickCount64();
        paused = front = yielded = jumping = false;
        digits.clear();
        feedback.clear();
        resetZoom();
        selectPage(owner, shown);
        layer();
        ShowWindow(audience, SW_SHOWNOACTIVATE);
        UpdateWindow(audience);
        if (old)
            DestroyWindow(old);
        placeControl();
        if (!IsIconic(control)) {
            ShowWindow(control, SW_SHOW);
            activate(control);
        }
        refresh(control);
    }
    if (!owner || paused)
        return;
    auto &d = docs.at(owner);
    pdf::Key goal{d.id, wanted, width(display.area), height(display.area)};
    auto next = renderer->request(goal, 0, consecutive);
    if (!next && consecutive)
        next = renderer->between(goal, shown);
    if (next && !next->w) {
        feedback = L"Ошибка страницы";
        wanted = shown;
        refresh(control);
        return;
    }
    if (next && next != frame) {
        if (shown != goal.page) {
            shown = goal.page;
            resetZoom();
            selectPage(owner, shown);
        }
        frame = next;
        refresh(audience);
        UpdateWindow(audience);
        refresh(control);
    }
    if (next && shown == wanted) {
        int n = shown + 1 < d.count ? shown + 1 : (loop ? 0 : -1);
        if (n >= 0 && width(display.area) * double(height(display.area)) < 19000000)
            slide(d.id, n, display.area, 2);
        renderer->warm({d.id, shown, width(display.area), height(display.area)});
    }
}
void navigate(int index) {
    if (!owner || paused)
        return;
    auto &d = docs.at(owner);
    if (index < 0 || index >= d.count) {
        feedback = L"Номер вне диапазона";
        refresh(control);
        return;
    }
    digits.clear();
    feedback.clear();
    jumping = false;
    consecutive = std::abs(index - wanted) == 1 && (index - wanted) * (index - shown) > 0;
    wanted = index;
    renderer->cancel(d.id, 0);
    updateShow();
    refresh(control);
}
void tick() {
    if (!owner)
        return;
    if (!paused) {
        bool exists = false;
        for (auto &m : monitors())
            if (m.device == display.device) {
                exists = true;
                if (!EqualRect(&m.area, &display.area)) {
                    display = m;
                    updateShow();
                }
                break;
            }
        if (!exists) {
            paused = true;
            ShowWindow(audience, SW_HIDE);
            display = target(owner);
            placeControl();
            activate(control);
        } else
            layer();
    }
    static ULONGLONG second = 0;
    ULONGLONG now = (GetTickCount64() - started) / 1000;
    if (second != now || paused) {
        second = now;
        refresh(control);
    }
}
void paintControl() {
    Canvas c(control, &remote, true);
    auto &d = docs.at(owner);
    int w = c.w, H = c.hgt;
    bool tiny = w < c.d(530) || H < c.d(280);
    int pad = c.d(tiny ? 5 : 18), bar = c.d(tiny ? 32 : 62), foot = c.d(tiny ? 32 : 54);
    int button = c.d(tiny ? 28 : 38), y = (bar - button) / 2;
    int end = w - pad - (tiny ? button : c.d(130));
    c.fill({0, 0, w, H}, 24);
    c.button({end, y, w - pad, y + button}, End, tiny ? L"□" : L"□  Завершить", false, true, tiny ? 18 : 13);
    c.button({end - button - pad, y, end - pad, y + button}, Loop, L"↻", loop, true, tiny ? 16 : 21);
    auto secs = (GetTickCount64() - started) / 1000;
    wchar_t time[40]{};
    swprintf(time, 40, L"%02llu:%02llu", secs / 60, secs % 60);
    int edge = end - button - 2 * pad;
    c.text({pad, 0, edge, bar}, time, tiny ? 15 : 24, 244, true, DT_RIGHT);
    if (paused) {
        c.button({pad, y, min(edge - c.d(52), pad + c.d(150)), y + button}, Resume, L"Продолжить", true, true,
                 12);
    } else if (!tiny || w > c.d(320)) {
        c.fill({pad, bar / 2 - c.d(4), pad + c.d(8), bar / 2 + c.d(4)}, 238, 4);
        c.text({pad + c.d(16), 0, edge - c.d(90), bar}, L"Идёт показ", 13, 230, false, DT_LEFT);
    }
    RECT current{pad, bar, tiny ? w - pad : w * 2 / 3, H - foot};
    c.fill(current, 17, 6);
    c.image(current, frame);
    if (!tiny) {
        RECT box{current.right + pad, bar, w - pad, H - foot};
        c.fill(box, 17, 6);
        int index = shown + 1 < d.count ? shown + 1 : (loop ? 0 : -1);
        if (index < 0)
            c.text(box, L"Последний слайд", 13, 180);
        else
            c.image(box, renderer->request({d.id, index, width(box), height(box)}, 2));
    }
    int t = H - foot + (foot - button) / 2, x = pad;
    c.button({x, t, x + button, t + button}, Prev, L"←", false, wanted > 0, 17);
    x += button + c.d(4);
    int len = c.d(tiny ? 78 : 110);
    c.button({x, t, x + len, t + button}, Jump, to_wstring(shown + 1) + L" из " + to_wstring(d.count),
             jumping, true, tiny ? 11 : 13);
    x += len + c.d(4);
    c.button({x, t, x + button, t + button}, Next, L"→", false, loop || wanted + 1 < d.count, 17);
    x += button + c.d(6);
    c.text({x, t, w - pad, t + button},
           jumping ? (digits.empty() ? L"№ …" : digits + (tiny ? L"" : L" · Enter")) : feedback, 12, 215,
           false, DT_LEFT);
}
void command(HWND h, int action) {
    if (docs.contains(h)) {
        auto &d = docs.at(h);
        if (action >= TabPage) {
            if (h == owner)
                navigate(action - TabPage);
            else
                selectPage(h, action - TabPage);
        } else if (action == Open)
            pick(h);
        else if (action == Screen)
            chooseMonitor(h);
        else if (action == Start || action == Current)
            start(h, action == Start ? 0 : d.page);
        return;
    }
    if (!owner)
        return;
    auto &doc = docs.at(owner);
    switch (action) {
    case End:
        stopShow();
        break;
    case Loop:
        loop = !loop;
        refresh(control);
        break;
    case Prev:
        if (wanted > 0)
            navigate(wanted - 1);
        break;
    case Next:
        if (wanted + 1 < doc.count)
            navigate(wanted + 1);
        else if (loop)
            navigate(0);
        break;
    case Jump:
        digits.clear();
        jumping = true;
        refresh(control);
        break;
    case Resume:
        chooseMonitor(control);
        if (owner)
            start(owner, shown);
        break;
    }
}
// Do not seek on each digit. Wait until the number is unambiguous or typing pauses.
void anticipate() {
    KillTimer(broker, 2);
    if (!owner || !jumping || paused || digits.empty() || wanted != shown)
        return;
    auto &doc = docs.at(owner);
    int index = _wtoi(digits.c_str()) - 1;
    if (index >= 0 && index < doc.count && index != shown)
        slide(doc.id, index, display.area, 1);
}
void key(HWND h, int code) {
    bool main = docs.contains(h);
    if (code == VK_ESCAPE) {
        if (pending) {
            pending = nullptr;
            return;
        }
        if (jumping) {
            digits.clear();
            jumping = false;
            refresh(control);
            return;
        }
        if (owner)
            stopShow();
        return;
    }
    if (code == VK_F6 && owner && !paused) {
        front = !front;
        layer();
        activate(front ? control : audience);
        return;
    }
    if (main && code == VK_F5) {
        command(h, GetKeyState(VK_SHIFT) < 0 ? Current : Start);
        return;
    }
    if (main && code == 'O' && GetKeyState(VK_CONTROL) < 0) {
        pick(h);
        return;
    }
    View *v = main ? &docs.at(h).view : h == control ? &remote : nullptr;
    if (v && code == VK_TAB && !v->buttons.empty()) {
        auto &items = v->buttons;
        size_t i = 0;
        while (i < items.size() && items[i].command != v->focus)
            i++;
        bool back = GetKeyState(VK_SHIFT) < 0;
        v->focus = items[(i == items.size() ? (back ? i - 1 : 0)
                                            : (i + items.size() + (back ? -1 : 1)) % items.size())]
                       .command;
        refresh(h);
        return;
    }
    if (v && v->focus && code == VK_RETURN && !jumping) {
        int id = v->focus;
        v->focus = None;
        command(h, id);
        return;
    }
    bool live = owner && (!main || h == owner);
    if (!live && !main)
        return;
    int count = docs.at(live ? owner : h).count;
    if (count <= 0)
        return;
    if (live) {
        if (code >= VK_NUMPAD0 && code <= VK_NUMPAD9)
            code += int('0') - VK_NUMPAD0;
        if (code >= '0' && code <= '9') {
            jumping = true;
            if (digits.size() < 9)
                digits += wchar_t(code);
            if (_wtoi(digits.c_str()) > count / 10)
                anticipate();
            else
                SetTimer(broker, 2, 100, nullptr);
            refresh(control);
            return;
        }
        if (code == VK_BACK && jumping) {
            if (!digits.empty())
                digits.pop_back();
            SetTimer(broker, 2, 100, nullptr);
            refresh(control);
            return;
        }
        if (code == VK_RETURN && jumping) {
            int index = _wtoi(digits.c_str()) - 1;
            digits.clear();
            jumping = false;
            navigate(index);
            return;
        }
    }
    int cur = live ? wanted : docs.at(h).page;
    switch (code) {
    case VK_LEFT:
    case VK_UP:
    case VK_PRIOR:
        cur = max(0, cur - 1);
        break;
    case VK_RIGHT:
    case VK_DOWN:
    case VK_NEXT:
    case VK_SPACE:
        cur = cur < count - 1 ? cur + 1 : (live && loop ? 0 : cur);
        break;
    case VK_HOME:
        cur = 0;
        break;
    case VK_END:
        cur = count - 1;
        break;
    default:
        return;
    }
    if (live)
        navigate(cur);
    else
        selectPage(h, cur);
}
std::list<wstring> inbox;
void completed(int completedId, bool thumbnail) {
    if (thumbnail) {
        for (auto &[hw, d] : docs)
            if (d.id == completedId && !IsIconic(hw))
                d.invalidateRail(hw);
        return;
    }
    for (auto &[hw, d] : docs) {
        if (d.count == -2) {
            d.count = renderer->count(d.id);
            if (d.count == -2)
                continue;
            if (d.count <= 0) {
                renderer->close(d.id);
                d.id = 0;
                d.path.clear();
                d.message = d.count < 0 ? L"PDF защищён паролем" : L"Не удалось прочитать PDF";
                SetWindowTextW(hw, appName);
            } else
                d.message.clear();
        }
        if (d.id == completedId && !IsIconic(hw)) {
            if (hw == owner && shown == d.page)
                d.invalidateRail(hw);
            else
                refresh(hw);
        }
    }
    updateShow();
    refresh(control);
}
LRESULT CALLBACK messages(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    if (h == broker) {
        if (msg == WM_APP + 1) {
            completed(int(wp), lp == 3);
            return 0;
        }
        if (msg == WM_TIMER) {
            if (wp == 2)
                anticipate();
            else
                tick();
            return 0;
        }
        if (msg == WM_CLOSE)
            return 0;
        if (msg == WM_COPYDATA) {
            auto *data = reinterpret_cast<COPYDATASTRUCT *>(lp);
            if (!data || data->dwData != requestTag || !data->lpData || data->cbData < 2 ||
                data->cbData > 65536 || data->cbData % 2 || inbox.size() >= 64)
                return FALSE;
            wstring path(static_cast<wchar_t *>(data->lpData), data->cbData / 2);
            if (path.find(L'\0') != path.size() - 1)
                return FALSE;
            path.pop_back();
            inbox.push_back(std::move(path));
            PostMessageW(h, receive, 0, 0);
            return TRUE;
        }
        if (msg == receive) {
            while (!inbox.empty()) {
                auto path = std::move(inbox.front());
                inbox.pop_front();
                if (path.empty() && !docs.empty())
                    activate(docs.begin()->first);
                else
                    load(path);
            }
            return 0;
        }
        return DefWindowProcW(h, msg, wp, lp);
    }
    bool main = docs.contains(h);
    bool screen = h == audience;
    View *v = main ? &docs.at(h).view : h == control ? &remote : nullptr;
    POINT p{GET_X_LPARAM(lp), GET_Y_LPARAM(lp)};
    switch (msg) {
    case WM_ERASEBKGND:
        return 1;
    case WM_PAINT:
        if (main)
            paintDocument(h, docs.at(h));
        else if (screen) {
            Canvas c(h);
            if (c.dc != c.dest)
                c.fill(client(h), 0);
            c.image(client(h), frame, true);
        } else if (h == control && owner)
            paintControl();
        else
            break;
        return 0;
    case WM_GETMINMAXINFO: {
        if (screen)
            return 0;
        auto m = reinterpret_cast<MINMAXINFO *>(lp);
        RECT r{0, 0, px(h, h == control ? 240 : 290), px(h, h == control ? 140 : 112)};
        AdjustWindowRectExForDpi(&r, WS_OVERLAPPEDWINDOW, FALSE, 0, GetDpiForWindow(h));
        m->ptMinTrackSize = {width(r), height(r)};
        return 0;
    }
    case WM_DPICHANGED: {
        if (!screen) {
            auto r = *reinterpret_cast<RECT *>(lp);
            SetWindowPos(h, nullptr, r.left, r.top, width(r), height(r), SWP_NOZORDER | SWP_NOACTIVATE);
        }
        refresh(h);
        return 0;
    }
    case WM_DISPLAYCHANGE:
        if (h == control)
            tick();
        return 0;
    case WM_SIZE:
        if (main && wp == SIZE_RESTORED) {
            auto r = bounds(h);
            int dpi = GetDpiForWindow(h);
            lastSize = {MulDiv(width(r), 96, dpi), MulDiv(height(r), 96, dpi)};
            renderer->cancel(docs.at(h).id, 1);
        }
        if (h == control && wp == SIZE_MINIMIZED) {
            front = false;
            layer();
        }
        refresh(h);
        return 0;
    case WM_DROPFILES: {
        HDROP drop = reinterpret_cast<HDROP>(wp);
        if (main) {
            auto num = min(64u, DragQueryFileW(drop, 0xffffffff, nullptr, 0));
            for (unsigned i = 0; i < num; i++) {
                wchar_t file[32768];
                if (DragQueryFileW(drop, i, file, 32768))
                    load(file);
            }
        }
        DragFinish(drop);
        return 0;
    }
    case WM_KEYDOWN:
        if (v || screen)
            key(h, int(wp));
        return 0;
    case WM_MOUSEWHEEL: {
        int delta = GET_WHEEL_DELTA_WPARAM(wp);
        if (screen) {
            ScreenToClient(h, &p);
            auto r = client(h);
            double x = p.x - width(r) * .5, y = p.y - height(r) * .5;
            double z = clamp(zoom * pow(1.25, delta / 120.), 1., 4.);
            offsetX = x - (x - offsetX) * z / zoom;
            offsetY = y - (y - offsetY) * z / zoom;
            zoom = z;
            refresh(h);
        } else if (main) {
            auto &d = docs.at(h);
            ScreenToClient(h, &p);
            if (!delta || d.count <= 0 || !d.row)
                return 0;
            if (p.x < d.railWidth) {
                d.wheel = 0;
                auto old = d.scroll;
                d.scroll = clamp(old - delta, 0LL, d.limit());
                if (old / Document::units != d.scroll / Document::units)
                    renderer->cancel(d.id, 3);
                if (old * d.row / Document::units != d.scroll * d.row / Document::units) {
                    d.view.hover = None;
                    d.invalidateRail(h);
                }
            } else {
                d.wheel += delta;
                int steps = d.wheel / WHEEL_DELTA;
                d.wheel %= WHEEL_DELTA;
                if (steps)
                    selectPage(h, d.page - steps);
            }
        }
        return 0;
    }
    case WM_MBUTTONDOWN:
        if (screen) {
            resetZoom();
            refresh(h);
        }
        return 0;
    case WM_LBUTTONDOWN:
        if (screen && zoom > 1) {
            dragging = true;
            previous = p;
            SetCapture(h);
        }
        if (v) {
            v->focus = None;
            v->pressed = v->hit(p);
            if (v->pressed)
                SetCapture(h);
            refresh(h);
        }
        return 0;
    case WM_MOUSEMOVE:
        if (screen && dragging) {
            offsetX += p.x - previous.x;
            offsetY += p.y - previous.y;
            previous = p;
            refresh(h);
        }
        if (v) {
            int id = v->hit(p);
            if (id != v->hover) {
                v->hover = id;
                refresh(h);
            }
            TRACKMOUSEEVENT track{sizeof(track), TME_LEAVE, h, 0};
            TrackMouseEvent(&track);
        }
        return 0;
    case WM_MOUSELEAVE:
        if (v) {
            v->hover = None;
            refresh(h);
        }
        return 0;
    case WM_CAPTURECHANGED:
        if (screen)
            dragging = false;
        if (v) {
            v->pressed = None;
            refresh(h);
        }
        return 0;
    case WM_LBUTTONUP: {
        int id = v ? v->pressed : 0;
        if (GetCapture() == h)
            ReleaseCapture();
        if (id && v && v->hit(p) == id)
            command(h, id);
        return 0;
    }
    case WM_CLOSE:
        if (main) {
            if (pending == h)
                pending = nullptr;
            if (owner == h)
                stopShow();
            if (docs.at(h).id)
                renderer->close(docs.at(h).id);
            docs.erase(h);
            DestroyWindow(h);
            if (docs.empty())
                PostQuitMessage(0);
        } else if (h == control || screen)
            stopShow();
        return 0;
    }
    return DefWindowProcW(h, msg, wp, lp);
}
} // namespace

int WINAPI wWinMain(HINSTANCE module, HINSTANCE, LPWSTR, int) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_APPLICATION_DIR);
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    instance = module;
    int argc = 0;
    auto args = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!args)
        return 1;
    if (argc == 7 && !wcscmp(args[1], L"--prepare-slides")) {
        int result = 1;
        try {
            result = pdf::prepareSlides(args);
        } catch (const std::exception &) {
        }
        LocalFree(args);
        return result;
    }
    std::vector<wstring> paths;
    for (int i = 1; i < argc && i <= 64; i++) {
        wchar_t full[32768];
        DWORD n = GetFullPathNameW(args[i], 32768, full, nullptr);
        if (n && n < 32768)
            paths.emplace_back(full);
    }
    LocalFree(args);
    // Session-local singleton. COPYDATA only carries bounded, copied file names.
    wchar_t user[512];
    DWORD length = 512;
    if (!GetUserNameW(user, &length))
        return 1;
    const wstring identity = wstring(L"PDFPresenter.Native.Activation.2.") + user;
    auto marker = identity.c_str();
    HANDLE single = CreateMutexW(nullptr, FALSE, marker);
    if (!single)
        return 1;
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        HWND peer{};
        for (int i = 0; !peer && i < 100; i++) {
            peer = FindWindowExW(HWND_MESSAGE, nullptr, windowClass, marker);
            if (!peer)
                Sleep(25);
        }
        if (!peer)
            return 2;
        DWORD pid{};
        GetWindowThreadProcessId(peer, &pid);
        auto process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
        if (!process)
            return 2;
        wchar_t local[32768], remotePath[32768];
        DWORD capacity = 32768;
        bool same = QueryFullProcessImageNameW(process, 0, remotePath, &capacity) &&
                    GetModuleFileNameW(nullptr, local, 32768) && !_wcsicmp(local, remotePath);
        CloseHandle(process);
        if (!same)
            return 2;
        AllowSetForegroundWindow(pid);
        if (paths.empty())
            paths.emplace_back();
        for (auto &path : paths) {
            COPYDATASTRUCT data{requestTag, DWORD((path.size() + 1) * 2), path.data()};
            DWORD_PTR result{};
            if (!SendMessageTimeoutW(peer, WM_COPYDATA, 0, reinterpret_cast<LPARAM>(&data), SMTO_ABORTIFHUNG,
                                     3000, &result) ||
                !result)
                return 2;
        }
        return 0;
    }
    OleInitialize(nullptr);
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = messages;
    wc.hInstance = module;
    wc.lpszClassName = windowClass;
    wc.hIcon = LoadIconW(module, MAKEINTRESOURCEW(1));
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    if (!RegisterClassExW(&wc))
        return 1;
    broker = CreateWindowExW(0, windowClass, marker, 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, module, nullptr);
    if (!broker)
        return 1;
    try {
        renderer = std::make_unique<pdf::Renderer>(broker);
    } catch (...) {
        MessageBoxW(nullptr, L"Не удалось загрузить PDFium. Переустановите PDFPresenter.", appName,
                    MB_ICONERROR);
        return 1;
    }
    SetTimer(broker, 1, 250, nullptr);
    for (auto &path : paths)
        load(path);
    if (docs.empty())
        load({});
    MSG msg{};
    while (!docs.empty() && GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    renderer.reset();
    DestroyWindow(broker);
    CloseHandle(single);
    OleUninitialize();
    return 0;
}
