#!/usr/bin/env bash
#
# 汇总各来源的产物为统一的运行时树,并对整棵树做自检。
# 输入(默认均位于 <repo>/artifacts/runtime 之下):
#   wine/         由 scripts/build-wine.sh 产出
#   xodus/        由 scripts/build-xodus-service.sh 产出
#   render/       由 scripts/fetch-render-stack.sh 产出
#   winappsdk/    由 scripts/build-winappsdk-stub.sh 产出
#   vulkan-loader/由 scripts/build-vulkan-loader.sh 产出
#
# 产物:<repo>/artifacts/runtime/
#   wine/{bin,lib,share}            Wine(WineGDK) 安装树
#   xodus/xodus-service             原生 macOS Xbox 服务
#   render/{lib,vulkan,dxvk,vkd3d-proton}
#   winappsdk/Microsoft.WindowsAppRuntime.Bootstrap.dll  引导器桩(见 winappsdk-stub/bootstrap_stub.c)
#   RUNTIME-MANIFEST.txt

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
RUNTIME="${RUNTIME:-$REPO_ROOT/artifacts/runtime}"

log() { printf '\n==> %s\n' "$*"; }
fail() { echo "错误:$*" >&2; exit 1; }

log "自检运行时树:$RUNTIME"
[ -x "$RUNTIME/wine/bin/wine" ]                                   || fail "缺少 wine/bin/wine"
[ -f "$RUNTIME/wine/lib/wine/x86_64-windows/xgameruntime.dll" ]    || fail "缺少 xgameruntime.dll(PE)"
[ -f "$RUNTIME/wine/lib/wine/x86_64-unix/xgameruntime.so" ]        || fail "缺少 xgameruntime.so(unix)"
[ -x "$RUNTIME/xodus/xodus-service" ]                              || fail "缺少 xodus-service"
[ -f "$RUNTIME/render/lib/libMoltenVK.dylib" ]                     || fail "缺少 libMoltenVK.dylib"
[ -f "$RUNTIME/render/vulkan/icd.d/MoltenVK_icd.json" ]            || fail "缺少 MoltenVK ICD 清单"
[ -f "$RUNTIME/render/dxmt/d3d11.dll" ]                            || fail "缺少 DXMT d3d11.dll(基岩版的 D3D11 -> Metal 后端)"
[ -f "$RUNTIME/render/dxmt/dxgi.dll" ]                             || fail "缺少 DXMT dxgi.dll"
[ -f "$RUNTIME/render/dxmt/winemetal.dll" ]                        || fail "缺少 DXMT winemetal.dll"
[ -f "$RUNTIME/render/dxmt/winemetal.so" ]                         || fail "缺少 DXMT winemetal.so(unixlib)"
[ -f "$RUNTIME/render/dxvk/d3d11.dll" ]                            || fail "缺少 DXVK d3d11.dll"
[ -f "$RUNTIME/render/vkd3d-proton/d3d12.dll" ]                    || fail "缺少 vkd3d-proton d3d12.dll"
[ -f "$RUNTIME/winappsdk/Microsoft.WindowsAppRuntime.Bootstrap.dll" ] || fail "缺少 WinAppSDK Bootstrapper 桩"

log "收集 Wine 运行期依赖的 macOS dylib(Vulkan loader / FreeType)"
RENDER_LIB="$RUNTIME/render/lib"
mkdir -p "$RENDER_LIB"

# vulkan-loader 在 macOS Intel 上没有 bottle,由 build-vulkan-loader.sh 自建。
# macOS Intel 属于 Homebrew Tier 3:没有 bottle,gnutls 的依赖链(含 python@3.15)会从
# 源码编译,最后常常只因 /usr/local/bin 的符号链接冲突而让 brew 以 1 退出。
# 我们只关心 Cellar 里的 dylib,链接失败不应中断打包,所以这里放宽为「尽力安装」。
brew install --quiet freetype gnutls || brew link --overwrite --force freetype gnutls 2>/dev/null || true
BREW="$(brew --prefix)"
if ! brew list --versions gnutls >/dev/null 2>&1; then
  fail "找不到 GnuTLS(brew gnutls 安装失败)"
fi

# Wine 的 unix 侧按 soname dlopen(win32u.so 里能看到确切名字)。把 dylib 及其
# Homebrew 依赖一并收进 render/lib。注意 dyld 的 DYLD_FALLBACK_LIBRARY_PATH 只对
# dlopen 传入的裸 soname 生效,不会把已加载 dylib 内部的绝对 install name
# (/usr/local/opt/...) 按 basename 回退;因此收集后必须统一改写成 @loader_path。
bundle_dylib() { # bundle_dylib <源 dylib>
  local src="$1"
  [ -f "$src" ] || return 1
  local queue=("$src")
  while [ ${#queue[@]} -gt 0 ]; do
    local lib="${queue[0]}"
    queue=("${queue[@]:1}")
    local base
    base="$(basename "$lib")"
    if [ ! -f "$RENDER_LIB/$base" ]; then
      cp -f "$lib" "$RENDER_LIB/$base"
      chmod u+w "$RENDER_LIB/$base"
    fi
    while IFS= read -r dep; do
      case "$dep" in
        "$BREW"/*|@rpath/*)
          local resolved=""
          local depbase
          depbase="$(basename "$dep")"
          # 先按 @rpath 的常见落点找,再按 Homebrew Cellar/opt 找
          for candidate in \
              "$(dirname "$lib")/$depbase" \
              "$BREW/lib/$depbase" \
              "$BREW"/opt/*/lib/"$depbase"; do
            if [ -f "$candidate" ]; then resolved="$candidate"; break; fi
          done
          [ -n "$resolved" ] || continue
          [ -f "$RENDER_LIB/$depbase" ] && continue
          queue+=("$resolved")
          ;;
        *) continue ;;
      esac
    done < <(otool -L "$lib" | tail -n +2 | awk '{print $1}')
  done
}

# 把 render/lib 内所有第三方 dylib 依赖改写为 @loader_path/<basename>,
# 保证脱离构建机的 /usr/local/opt 或 @rpath 后仍能加载。
relink_render_libs() {
  local lib dep base id changed
  for lib in "$RENDER_LIB"/*.dylib; do
    [ -f "$lib" ] || continue
    chmod u+w "$lib"
    changed=0
    base="$(basename "$lib")"
    id="$(otool -D "$lib" | tail -n +2 | head -1)"
    case "$id" in
      "$BREW"/*|/usr/local/opt/*|/usr/local/Cellar/*|/opt/homebrew/*)
        install_name_tool -id "@loader_path/$base" "$lib"
        changed=1
        ;;
    esac
    while IFS= read -r dep; do
      case "$dep" in
        "$BREW"/*|@rpath/*|/usr/local/opt/*|/usr/local/Cellar/*|/opt/homebrew/*)
          local depbase
          depbase="$(basename "$dep")"
          [ "$depbase" = "$base" ] && continue
          [ -f "$RENDER_LIB/$depbase" ] || continue
          install_name_tool -change "$dep" "@loader_path/$depbase" "$lib"
          changed=1
          ;;
      esac
    done < <(otool -L "$lib" | tail -n +2 | awk '{print $1}')
    if [ "$changed" -eq 1 ]; then
      codesign --force --sign - "$lib" 2>/dev/null || true
    fi
  done
}

soname_of() { # soname_of <dylib 名正则>;从 wine 的 unix 侧模块里找出它实际 dlopen 的 soname
  local found
  found="$(grep -ah -oE "$1" "$RUNTIME"/wine/lib/wine/x86_64-unix/*.so 2>/dev/null | head -1 || true)"
  printf '%s' "$found"
}

VULKAN_SONAME="$(soname_of 'libvulkan[.0-9]*\.dylib')"
VULKAN_SONAME="${VULKAN_SONAME:-libvulkan.1.dylib}"
VULKAN_SRC="$(ls "$RUNTIME"/vulkan-loader/lib/libvulkan.*.dylib 2>/dev/null | head -1 || true)"
[ -n "$VULKAN_SRC" ] || fail "找不到自建 Vulkan loader(build-vulkan-loader.sh 产物)"
cp -f "$VULKAN_SRC" "$RENDER_LIB/$VULKAN_SONAME"
chmod u+w "$RENDER_LIB/$VULKAN_SONAME"
echo "Vulkan loader:$VULKAN_SONAME"

FREETYPE_SONAME="$(soname_of 'libfreetype[.0-9]*\.dylib')"
FREETYPE_SONAME="${FREETYPE_SONAME:-libfreetype.6.dylib}"
FREETYPE_SRC="$(ls "$BREW"/opt/freetype/lib/libfreetype.*.dylib 2>/dev/null | head -1 || true)"
[ -n "$FREETYPE_SRC" ] || fail "找不到 FreeType(brew freetype)"
bundle_dylib "$FREETYPE_SRC"
[ -f "$RENDER_LIB/$FREETYPE_SONAME" ] || cp -f "$FREETYPE_SRC" "$RENDER_LIB/$FREETYPE_SONAME"
echo "FreeType:$FREETYPE_SONAME"

# Wine 的 secur32/bcrypt 在运行期 dlopen(libgnutls.<n>.dylib) 做 TLS。缺这份 dylib 时
# 启动日志里只有一句 "process_attach failed to load libgnutls, no support for pfx
# import/export",而后果是 winhttp 完全无法完成 TLS 握手:基岩版的 XCurl 正是 libcurl 的
# WinHTTP 后端,于是每个 https 请求都以 ERROR_WINHTTP_SECURE_FAILURE 失败,游戏随即在
# HTTP 失败处理路径上崩溃(Minecraft.Windows.exe+0x537caaf)。因此 GnuTLS 必须随运行时
# 一起分发,和 FreeType 一样把 Homebrew 依赖链一并收进 render/lib。
GNUTLS_SONAME="$(soname_of 'libgnutls[.0-9]*\.dylib')"
GNUTLS_SONAME="${GNUTLS_SONAME:-libgnutls.30.dylib}"
GNUTLS_SRC="$(ls "$BREW"/opt/gnutls/lib/libgnutls.*.dylib 2>/dev/null | head -1 || true)"
[ -n "$GNUTLS_SRC" ] || fail "找不到 GnuTLS(brew gnutls);缺少它 Wine 的 winhttp 无法完成 TLS 握手,基岩版所有 https 请求都会失败"
bundle_dylib "$GNUTLS_SRC"
[ -f "$RENDER_LIB/$GNUTLS_SONAME" ] || cp -f "$GNUTLS_SRC" "$RENDER_LIB/$GNUTLS_SONAME"
echo "GnuTLS:$GNUTLS_SONAME"

log "重写 render/lib 内第三方 dylib 依赖为 @loader_path"
relink_render_libs

log "把 DXMT 的 PE 模块装进 Wine builtin 目录(D3D11 -> Metal)"
# DXMT 的 d3d11/dxgi/d3d10core 由 build-dxmt.sh 用本运行时的 winebuild 链接
# libwinecrt0 产出,是带 .wine 标记的 builtin 风格 PE。Wine 对这种模块只能走
# builtin 加载:一旦把它们放到实例目录/前缀 system32 并配
# WINEDLLOVERRIDES="d3d11=n",load_dll 会在 open 之后直接返回
# STATUS_DLL_NOT_FOUND(实测 d3d11.dll/d3d12.dll 都是这个结果),基岩版于是退回
# OpenGL 并 abort。因此这里直接覆盖 Wine 自带的同名 builtin,让默认的
# "builtin 优先"顺序命中 DXMT。
for module in d3d11.dll d3d10core.dll dxgi.dll winemetal.dll; do
  [ -f "$RUNTIME/render/dxmt/$module" ] || continue
  cp -f "$RUNTIME/render/dxmt/$module" "$RUNTIME/wine/lib/wine/x86_64-windows/$module"
done
cp -f "$RUNTIME/render/dxmt/winemetal.so" "$RUNTIME/wine/lib/wine/x86_64-unix/winemetal.so"

log "关键检查:wine 内是否自带 GDK 组件"
ls -1 "$RUNTIME/wine/lib/wine/x86_64-windows" | grep -i -E 'xgameruntime|xgameruntime' || true
ls -1 "$RUNTIME/wine/lib/wine/x86_64-unix" | grep -i xgameruntime || true

log "检查 Wine 版本"
"$RUNTIME/wine/bin/wine" --version 2>/dev/null || echo "提示:无法在本机直接运行 wine(不影响打包)"

log "校验随包 dylib 已就位"
[ -f "$RENDER_LIB/$VULKAN_SONAME" ]   || fail "Vulkan loader 未收进 render/lib"

log "写入清单"
{
  echo "generated-at: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "wine-ref: ${WINE_GDK_REF:-unknown}"
  echo "xodus-ref: ${XODUS_REF:-unknown}"
  echo "moltenvk: ${MOLTENVK_VERSION:-unknown}"
  echo "dxmt: ${DXMT_VERSION:-unknown}"
  echo "dxvk: ${DXVK_VERSION:-unknown}"
  echo "vkd3d-proton: ${VKD3D_PROTON_VERSION:-unknown}"
  echo "vulkan-loader: $VULKAN_SONAME"
  echo "freetype: $FREETYPE_SONAME"
  echo
  echo "wine:"
  find "$RUNTIME/wine" -type f | wc -l | tr -d ' '
  echo "render:"
  find "$RUNTIME/render" -type f | wc -l | tr -d ' '
} > "$RUNTIME/RUNTIME-MANIFEST.txt"

cat "$RUNTIME/RUNTIME-MANIFEST.txt"
log "总计:$(du -sh "$RUNTIME" | cut -f1)"