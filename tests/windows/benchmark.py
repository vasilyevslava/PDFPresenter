"""Instrument a disposable source copy. Run from repository root after Windows/build.sh."""
from pathlib import Path
import subprocess, sys
root = Path('artifacts/native')
dest = root/'speed'/sys.argv[1]
src = Path(sys.argv[2])
dest.mkdir(exist_ok=True, parents=True)
def patch(s, old, new):
    assert s.count(old)==1, old
    return s.replace(old,new)
pdf = (src/'pdf.hpp').read_text()
pdf = patch(pdf, 'namespace pdf {\nusing std::wstring;', r'''
#include <cstdio>
#include <psapi.h>
#include <chrono>
using Clock = std::chrono::steady_clock;
inline auto epoch = Clock::now();
inline double elapsed(){return std::chrono::duration<double,std::milli>(Clock::now()-epoch).count();}
inline void mark(const char* type,int page,int width=0){
    printf("%.3f %s %d %d\n",elapsed(),type,page+1,width);
}
namespace pdf {
using std::wstring;''')
pdf = patch(pdf,'lock.unlock();','lock.unlock(); mark("begin",k.page,k.w);')
pdf = patch(pdf,'active = {};','mark("done",k.page,k.w); active = {};')
pdf = patch(pdf,'queue.push_back({k, priority, {}});','mark("queue",k.page,k.w); queue.push_back({k, priority, {}});')
(dest/'pdf.hpp').write_text(pdf)
if (src/'prefetch.hpp').exists():
    (dest/'prefetch.hpp').write_bytes((src/'prefetch.hpp').read_bytes())
s=(src/'main.cpp').read_text().replace('PDFPresenter.Native','PDFPresenter.Speed2')
s=patch(s,'void paintDocument(HWND h, Document &doc) {','bool ready=false;\nvoid paintDocument(HWND h, Document &doc) {')
s=patch(s,'c.image({rail + pad, top + pad, w - pad, bottom - pad}, img);','if(img && img->w) ready=true; c.image({rail + pad, top + pad, w - pad, bottom - pad}, img);')
s=patch(s,'case WM_PAINT:', 'case WM_PAINT:\n        if(main && !ready) mark("window",0);')

s=patch(s,'            paintControl();\n        else\n            break;','''            paintControl();
        else
            break;
        if(screen) {GdiFlush(); mark("screen",shown,frame->w);}
        if(main && ready) {GdiFlush();mark("document",0);}
''')
s=patch(s,'    MSG msg{};', '''    MSG msg{};
    SetTimer(broker, 42, 10, nullptr);
    int step=-1, targetPage=-1;
    double due=0;
    bool caughtUp=false;''')
s=patch(s,'        TranslateMessage(&msg);','''        if(elapsed()>100000) return 4;
        if(msg.hwnd==broker && msg.message==WM_TIMER && msg.wParam==42){
            if(!ready) continue;
            if(step<0){
                mark("start",0);
                key(docs.begin()->first,VK_F5);
                targetPage=0; step=0;
            }
            if(!owner || !frame || shown!=targetPage) continue;
            if(GetUpdateRect(audience,nullptr,FALSE)) continue;
            if(!caughtUp){
                due=elapsed()+(step==1 ? 2500 : step==31 ? 800 : step>31 ? 30 : 80);
                caughtUp=true;
            }
            if(elapsed()<due) continue;
            if(step==61) {
                PROCESS_MEMORY_COUNTERS pm{};
                GetProcessMemoryInfo(GetCurrentProcess(), &pm, sizeof(pm));
                mark("workingMiB",shown,int(pm.PeakWorkingSetSize >> 20));
                mark("commitMiB",shown,int(pm.PeakPagefileUsage >> 20));
                mark("finish",shown);
                break;
            }
            targetPage=step==0 ? 49 : step<=30 ? (step*17)%47 : (step%2 ? 0 : 1);
            if(targetPage==shown) targetPage=3;
            for(auto ch:to_wstring(targetPage+1)) key(control,ch);
            mark("jump",targetPage);
            key(control,VK_RETURN);
            step++; caughtUp=false;
            continue;
        }
        TranslateMessage(&msg);''')
if '--sequence' in sys.argv:
    start = s.index('            if(!owner || !frame')
    end = s.index('        TranslateMessage(&msg);',start)
    s=s[:start]+'''            if(!owner || !frame) continue;
            if(docs.at(owner).count < 20) return 6;
            if(step==0) {
                mark("direct",19); key(control,'2'); key(control,'0'); key(control,VK_RETURN);
                step=1;
            } else if(step==1 && shown==19) {
                key(control,VK_HOME); step=2;
            } else if(step==2 && shown==0) {
                step=3;
                std::thread([h=control]{
                    Sleep(1800);
                    for(int i=1;i<=19;i++){
                        mark("press",i);
                        PostMessageW(h,WM_KEYDOWN,VK_RIGHT,0);
                        Sleep(100);
                    }
                }).detach();
            } else if(step==3 && shown==19) {
                mark("finish",shown); break;
            }
            continue;
        }
''' +s[end:]
    s=s.replace('    double due=0;', '').replace('    bool caughtUp=false;', '').replace('int step=-1, targetPage=-1;', 'int step=-1;').replace('targetPage=0; step=0;', 'step=0;')
    s=patch(s,'void navigate(int index) {','void navigate(int index) { mark("navigate",index);')
    if '--straight' in sys.argv:
        s=patch(s, 'key(docs.begin()->first,VK_F5);\n                step=0;', 'key(docs.begin()->first,VK_F5);\n                step=2;')
    if '--immediate' in sys.argv:
        s=patch(s, 'Sleep(1800);','Sleep(100);')
if '--warm' in sys.argv:
    s = patch(s, 'step==1 ? 2500 : step==31 ? 800 : step>31 ? 30 : 80', 'step==0 ? 6000 : 250')
    s = patch(s, 'step==61', 'step==3')
    s = patch(s, 'step==0 ? 49 : step<=30 ? (step*17)%47 : (step%2 ? 0 : 1)', 'step%2 ? 0 : 49')
(dest/'main.cpp').write_text(s)
compiler=next(root.glob('llvm-mingw-*/bin/aarch64-w64-mingw32-clang++'))
subprocess.run([compiler,dest/'main.cpp',root/'arm64.res.o','-o',dest/'bench.exe',*'-std=c++20 -DUNICODE -D_UNICODE -D_WIN32_WINNT=0x0A00 -O2 -Wall -Wextra -Werror -static -municode -lcomdlg32 -lgdi32 -lshell32 -lole32 -ldwmapi -ladvapi32'.split()],check=True)
