#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
out=artifacts/native
mkdir -p "$out"
toolchain=$(echo "$out"/llvm-mingw-*/bin)
export PATH="$PWD/$toolchain:$PATH"
pkg="$out/pdfium.nupkg"
if [ ! -f "$pkg" ]; then
  curl -fsSL --retry 3 https://api.nuget.org/v3-flatcontainer/bblanchon.pdfium.win32/160.0.8193/bblanchon.pdfium.win32.160.0.8193.nupkg -o "$pkg"
fi
build_arch(){
 local cpu="$1" triple="$2-w64-mingw32" hash="$3" dest="$out/$1"
 mkdir -p "$dest"
 unzip -p "$pkg" "runtimes/win-$cpu/native/pdfium.dll" > "$dest/pdfium.dll"
 echo "$hash  $dest/pdfium.dll" | shasum -a 256 -c -
 local flags=(-std=c++20 -DUNICODE -D_UNICODE -D_WIN32_WINNT=0x0A00 -O2 -Wall -Wextra -Werror -static -municode -fstack-protector-strong -Wl,--dynamicbase,--high-entropy-va,--nxcompat -s)
 if [ "$mode" = core ] || [ "$mode" = stress ]; then
   "$triple-clang++" "tests/windows/${mode/core/pdf}.cpp" "${flags[@]}" -o "$out/$mode-$cpu.exe"
 else
   "$triple-windres" -I packaging/windows -I PdfPresenter Windows/resources.rc "$out/$cpu.res.o"
   "$triple-clang++" Windows/main.cpp "$out/$cpu.res.o" -mwindows -o "$dest/PdfPresenter.exe" "${flags[@]}" -lcomdlg32 -lgdi32 -lshell32 -lole32 -ldwmapi -ladvapi32
 fi
}
mode=${1:-app}
build_arch x64 x86_64 c77f05e64e9f096bf2f1259cb0223510463c895232e4aa4eca210a4f5c972341 &
pid=$!
build_arch arm64 aarch64 0f779e546b5675aa00044a43b8cbf96158f4f4e5d996a3ca0e73be64c9245567
wait "$pid"

licenses="$out/notices/licenses"
mkdir -p "$licenses"
cp packaging/psi/PDFium-160.0.8193-NOTICES.txt "$licenses/"
cp "$toolchain/../LICENSE.TXT" "$licenses/LLVM.txt"
cp "$toolchain"/../x86_64-w64-mingw32/share/mingw32/COPYING.*.txt "$licenses/"
sed 's/0\.1\.5/0.2.0/g' packaging/psi/LICENSE.txt > "$out/notices/LICENSE.txt"
cat > "$out/notices/THIRD-PARTY-NOTICES.txt" <<'NOTICES'
PDFPresenter 0.2.0
PDFium 160.0.8193 - licenses/PDFium-160.0.8193-NOTICES.txt
LLVM-MinGW 20261215 (libc++, libc++abi, compiler-rt and libunwind) - licenses/LLVM.txt
MinGW-w64 runtime and associated notices - licenses/COPYING.*.txt
NOTICES
