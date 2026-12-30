#include "../../Windows/pdf.hpp"
#include <chrono>
#include <cstdio>

int wmain(int argc, wchar_t **argv) {
    if (argc == 7 && !wcscmp(argv[1], L"--prepare-slides"))
        return pdf::prepareSlides(argv);
    if (argc != 2)
        return 1;
    using namespace std::chrono;
    for (int w : {1280, 1920, 3840}) {
        int h = w * 9 / 16;
        pdf::Image reference;
        {
            pdf::Api api;
            pdf::File file(api);
            if (file.open(argv[1]) != 50)
                return 2;
            reference = file.draw({1, 31, w, h});
            if (!reference || reference->w != w || reference->h != h)
                return 3;
            pdf::Resource copy;
            auto current = GetCurrentProcess();
            if (!DuplicateHandle(current, file.mapping, current, &copy.value, FILE_MAP_READ, TRUE, 0))
                return 10;
            pdf::Helper helper;
            if (!helper.launch(copy.value, file.sizeBytes))
                return 11;
            for (int i = 0; i < 3; ++i) {
                auto pixels = helper.draw({1, 31, w, h});
                if (!pixels || pixels->pixels != reference->pixels)
                    return 12;
            }
        }
        pdf::Renderer renderer(nullptr);
        renderer.open(1, argv[1]);
        auto awaitFrame = [&](int page) -> pdf::Image {
            auto deadline = steady_clock::now() + seconds(20);
            do {
                auto img = renderer.request({1, page, w, h}, 0);
                if (img && img->w == w && img->h == h)
                    return img;
                Sleep(1);
            } while (steady_clock::now() < deadline);
            return {};
        };
        if (!awaitFrame(0))
            return 4;
        // Seed an undersized cached frame, then request the actual audience size.
        auto deadline = steady_clock::now() + seconds(10);
        while (!renderer.request({1, 49, 640, 360}, 1)) {
            if (steady_clock::now() >= deadline)
                return 8;
            Sleep(1);
        }
        if (renderer.request({1, 49, w, h}, 0))
            return 9;
        renderer.warm({1, 0, w, h});
        for (int i = 0; i < 3; ++i) {
            for (int index : {49, 6, 31}) {
                renderer.cancel(1, 0);
                renderer.request({1, index, w, h}, 0);
                Sleep(5);
            }
            auto chosen = awaitFrame(31);
            if (!chosen || chosen->pixels != reference->pixels)
                return 5;
        }
        if (!awaitFrame(49))
            return 6;
        renderer.close(1);
        if (renderer.request({1, 31, w, h}, 0))
            return 7;
        printf("PASS %dx%d 1-50-7-32 pixel comparison and close\n", w, h);
    }
}
