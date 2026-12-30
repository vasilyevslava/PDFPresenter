#include "../../Windows/pdf.hpp"
#include <cstdio>
int wmain(int argc, wchar_t **argv) {
    if (argc != 5)
        return 1;
    pdf::Api api;
    for (int i = 1; i <= 4; i++) {
        pdf::File file(api);
        int n = file.open(argv[i]);
        printf("case %d: %d\n", i, n);
        if (i == 1) {
            if (n <= 0)
                return 2;
            auto f = file.draw({1, 0, 2048, 1024});
            if (!f->w || !f->h || f->pixels.size() != size_t(f->w * f->h))
                return 3;
        } else if (n != (i == 4 ? -1 : 0))
            return 4;
    }
    puts("PASS native PDFium");
}
