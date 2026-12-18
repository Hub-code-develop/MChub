#!/usr/bin/env bash
#
# 针对本仓库随应用分发的 Wine(WineGDK,x86_64)就地构建 DXMT(D3D10/11 -> Metal)。
#
# 为什么不能直接用上游预编译包:DXMT 的 winemetal 是一个 Wine unixlib,
# winemetal.so 的入口协议(ntdll 传给 unixlib 的 struct unix_funcs)与 Wine
# 版本绑定。上游 release 是对 Wine 8.16 编译的,放进本运行时(Wine 11.14 的
# WineGDK 分支)后 LoadLibrary("d3d11.dll") 直接返回 STATUS_DLL_NOT_FOUND
# (0xC0000135),基岩版只好退回 OpenGL 并在图形初始化阶段 abort。因此必须用
# 本仓库自己构建出来的 Wine 树作为 wine_install_path 重新编译 DXMT。
#
# 环境变量:
#   WORKDIR      工作目录(默认 <repo>/.work)
#   DXMT_VERSION DXMT 版本标签(默认 0.81)
#   WINE_INSTALL 本仓库构建出的 Wine 安装树(默认 artifacts/runtime/wine)
#   OUT          产物目录(默认 artifacts/runtime/render/dxmt)
#   LLVM_PATH    x86_64 LLVM 15 安装前缀(airconv 需要它的静态库)

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
WORKDIR="${WORKDIR:-$REPO_ROOT/.work}"
DXMT_VERSION="${DXMT_VERSION:-0.81}"
WINE_INSTALL="${WINE_INSTALL:-$REPO_ROOT/artifacts/runtime/wine}"
# DXMT 的 meson 对相对 wine_install_path 会按「源码目录」解析(见 winemetal/meson.build),
# 而调用方传的是相对 repo root 的 artifacts/runtime/wine —— 必须转成绝对路径,
# 否则 meson 会去 .work/dxmt/artifacts/... 找 libwinecrt0.a 并报 "not found"。
case "$WINE_INSTALL" in /*) ;; *) WINE_INSTALL="$REPO_ROOT/$WINE_INSTALL" ;; esac
OUT="${OUT:-$REPO_ROOT/artifacts/runtime/render/dxmt}"
SRC="$WORKDIR/dxmt"
BUILD="$SRC/build64"
BREW="$(brew --prefix)"
LLVM_PATH="${LLVM_PATH:-$BREW/opt/llvm@15}"

log() { printf '\n==> %s\n' "$*"; }
die() { printf '错误:%s\n' "$*" >&2; exit 1; }

[ -d "$WINE_INSTALL" ] || die "Wine 安装树不存在:$WINE_INSTALL"
[ -x "$WINE_INSTALL/bin/winebuild" ] || die "缺少 $WINE_INSTALL/bin/winebuild(DXMT 生成 builtin 模块需要它)"
[ -f "$WINE_INSTALL/lib/wine/x86_64-windows/libwinecrt0.a" ] ||
  die "缺少 libwinecrt0.a:build-wine.sh 的裁剪逻辑必须保留 lib/wine/x86_64-windows/*.a"
[ -d "$LLVM_PATH" ] || die "缺少 LLVM:$LLVM_PATH(brew install llvm@15)"

export PATH="$BREW/opt/mingw-w64/bin:$BREW/opt/bison/bin:$BREW/bin:$PATH"
command -v meson >/dev/null || die "缺少 meson(brew install meson ninja)"
command -v ninja >/dev/null || die "缺少 ninja(brew install meson ninja)"
command -v x86_64-w64-mingw32-gcc >/dev/null || die "缺少 mingw-w64 交叉编译器"

log "获取 DXMT $DXMT_VERSION(含子模块)"
mkdir -p "$WORKDIR"
rm -rf "$SRC"
# DXMT 的 include/native 是子模块,缺了 meson 会拒绝配置,必须 --recurse-submodules。
git clone --quiet --depth 1 --branch "v$DXMT_VERSION" --recurse-submodules \
  --shallow-submodules https://github.com/3Shain/dxmt.git "$SRC"
echo "HEAD: $(git -C "$SRC" rev-parse HEAD)"

# airconv 的 meson 固定从 <dxmt>/toolchains/llvm 取 LLVM 头文件与静态库。
# 上游 DXMT v0.81 的仓库里不一定带 toolchains/ 目录(浅克隆下更常见缺失),
# ln -sfn 的目标父目录不存在会直接报 "No such file or directory",先建好。
mkdir -p "$SRC/toolchains"
ln -sfn "$LLVM_PATH" "$SRC/toolchains/llvm"

log "配置(交叉编译 win64,链接本仓库 Wine 的 winecrt0/ntdll/dbghelp)"
rm -rf "$BUILD"
meson setup "$BUILD" "$SRC" \
  --cross-file "$SRC/build-win64.txt" \
  -Dbuildtype=release \
  -Dwine_install_path="$WINE_INSTALL" \
  -Dnative_llvm_path="$LLVM_PATH"

log "编译"
ninja -C "$BUILD"

log "收集产物"
mkdir -p "$OUT"
find_dll() { find "$BUILD" -name "$1" -type f | grep -v '\.so$' | head -1; }
for module in d3d11 dxgi d3d10core winemetal; do
  dll="$(find_dll "$module.dll")"
  [ -n "$dll" ] || die "未找到 $module.dll"
  cp "$dll" "$OUT/$module.dll"
done
# winemetal 的 unixlib 可能是 winemetal.so 或 winemetal.dll.so,两种情况都接受。
so="$(find "$BUILD" -name 'winemetal.so' -type f | head -1)"
[ -n "$so" ] || so="$(find "$BUILD" -name 'winemetal.dll.so' -type f | head -1)"
[ -n "$so" ] || die "未找到 winemetal 的 unixlib(.so)"
cp "$so" "$OUT/winemetal.so"

cp "$SRC/LICENSE" "$OUT/../licenses/DXMT-LICENSE" 2>/dev/null || true

log "完成"
ls -la "$OUT"
