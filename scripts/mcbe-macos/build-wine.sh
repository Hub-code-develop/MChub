#!/usr/bin/env bash
#
# 在 macOS(x86_64)上构建 WineGDK 分支的 Wine,产出可重定位的 wine 运行时树。
#
# 产物:$OUT/{bin,lib,share} —— 即一份完整的 wine 安装树(bin/wine 与 lib/wine 必须保持同级)。
# 配方对齐上游 tools/gitlab/build-mac,但改为完整 install(上游只 install-lib 供测试用)。
#
# 环境变量:
#   WORKDIR       工作目录(默认 <repo>/.work)
#   WINE_GDK_REF  WineGDK 提交(默认钉住的 master SHA)
#   OUT           产物目录(默认 <repo>/artifacts/runtime/wine)
#   SKIP_DEPS     设为 1 跳过 brew install

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
WORKDIR="${WORKDIR:-$REPO_ROOT/.work}"
WINE_GDK_REPO="${WINE_GDK_REPO:-https://github.com/Weather-OS/WineGDK.git}"
WINE_GDK_REF="${WINE_GDK_REF:-b03ba49c4f326c36aa6930fbe6cf72841ef3738c}"
OUT="${OUT:-$REPO_ROOT/artifacts/runtime/wine}"
SRC="$WORKDIR/WineGDK"
STAGE="$WORKDIR/wine-stage"
BUILD="$SRC/build64"

log() { printf '\n==> %s\n' "$*"; }

BREW="$(brew --prefix)"
log "Homebrew 根目录:$BREW"

if [ "${SKIP_DEPS:-0}" != "1" ]; then
  log "安装构建依赖"
  # Vulkan:configure 对 vulkan 的检测是一次"无头链接检查"——它只编译一个声明了
  # vkGetInstanceProcAddr 的 conftest 再链接 -lvulkan(Wine 源码里所有 include 都走
  # 自带的 include/wine/vulkan.h,不需要系统头文件)。链接不上就转而试 -lMoltenVK;
  # 两者都没有时,因为传了 --with-vulkan,configure 会直接报错退出。
  # macOS 上 Wine 只在运行期 dlopen(darwin 分支把 SONAME_LIBVULKAN 定义成检测到的
  # soname,并不真的链接它),所以 loader 由 build-vulkan-loader.sh 自建,构建前通过
  # VULKAN_LOADER_DIR 提供,再随运行时分发。
  # freetype/fontconfig 供字体渲染(运行期 dylib 由 assemble-runtime.sh 收进 render/lib)。
  # 注意:macOS Intel 属于 Homebrew Tier 3,bottle 装完后 `brew link` 偶发失败
  # (含 8500+ 个文件、1.4GB,在 CI 上会超时)。这里的编译器和库都通过
  # $BREW/opt/<formula> 的固定路径引用,链接失败并不影响后续构建,因此
  # 装不上链接时退化为强制链接,仍然失败也继续往下走。
  brew install --quiet mingw-w64 autoconf automake libtool bison pkg-config \
    freetype fontconfig gnutls gettext zstd ||
    brew link --overwrite --force mingw-w64 autoconf automake libtool bison pkg-config \
      freetype fontconfig gnutls gettext zstd ||
    true
fi

MINGW="$BREW/opt/mingw-w64"
BISON_BIN="$BREW/opt/bison/bin/bison"

log "检查 mingw-w64 交叉编译器"
"$MINGW/bin/x86_64-w64-mingw32-gcc" --version | head -1
"$MINGW/bin/x86_64-w64-mingw32-g++" --version | head -1

export PATH="$MINGW/bin:$BREW/opt/bison/bin:$BREW/bin:$PATH"
export PKG_CONFIG_PATH="$BREW/opt/freetype/lib/pkgconfig:$BREW/opt/fontconfig/lib/pkgconfig:$BREW/opt/gnutls/lib/pkgconfig:$BREW/lib/pkgconfig:$BREW/share/pkgconfig"

# configure 的 vulkan 检测要求能链接到 libvulkan.dylib(见上面依赖段说明)。
# 自建 loader 由 CI 提前下载到这里;缺失就让 configure 立刻失败,而不是编译完才发现。
VULKAN_LDFLAGS=""
if [ -n "${VULKAN_LOADER_DIR:-}" ]; then
  [ -f "$VULKAN_LOADER_DIR/lib/libvulkan.dylib" ] || {
    echo "错误:VULKAN_LOADER_DIR=$VULKAN_LOADER_DIR 下缺少 lib/libvulkan.dylib" >&2; exit 1; }
  VULKAN_LDFLAGS="-L$VULKAN_LOADER_DIR/lib"
  log "Vulkan loader 参与 configure 检测:$VULKAN_LOADER_DIR/lib"
else
  log "警告:未提供 VULKAN_LOADER_DIR,configure 需自行找到 libvulkan/libMoltenVK"
fi

log "获取源码 WineGDK@$WINE_GDK_REF"
mkdir -p "$WORKDIR"
if [ ! -d "$SRC/.git" ]; then
  git init -q "$SRC"
  git -C "$SRC" remote add origin "$WINE_GDK_REPO"
fi
git -C "$SRC" remote set-url origin "$WINE_GDK_REPO"
# 先按 SHA 浅取;仓库以 master 头部为钉点时两种取法等价。
if ! git -C "$SRC" fetch --depth 1 -q origin "$WINE_GDK_REF" 2>/dev/null; then
  echo "按 SHA 取源码失败,回退到默认分支"
  git -C "$SRC" fetch --depth 1 -q origin master
fi
git -C "$SRC" checkout -q -f FETCH_HEAD
git -C "$SRC" fetch --depth 1 -q --tags origin || true
git config --global --add safe.directory "$SRC" || true
echo "HEAD: $(git -C "$SRC" rev-parse HEAD)"

# 上游 master 的 dlls/gameinput/padinput.c 没写进 dlls/gameinput/Makefile.in 的 SOURCES（WIP 文件，
# 引用了尚未定义的结构体 game_input_device / game_input_reading）。make_makefiles 会把目录下所有 .c
# 自动补进 SOURCES，于是它被编译并报 "invalid use of undefined type 'struct game_input_device'"。
# 该文件本不属于 gameinput.dll，构建前移除。
rm -f "$SRC/dlls/gameinput/padinput.c"

# 上游 xgameruntime 的 QueryApiImpl 只实现了 XSystem / XGameRuntimeFeature /
# XSystemAnalytics / XNetworking / XThreading,XUser 落到兜底分支返回 E_NOTIMPL。
# 基岩版启动早期就会 QueryApiImpl(CLSID_XUserImpl),拿不到接口时其 C++ 侧抛未处理
# 异常并 abort(退出码 3),表现为账户未登录时闪退。private.h 已声明
# `extern IXUserImpl *x_user;`(定义于 GDKComponent/System/XUser.cpp),补一个分支
# 直接返回它即可:未登录时该实现的各方法返回 E_NOTIMPL,但足以让游戏继续启动到
# 窗口出现,从而满足"未登录也允许启动"。
log "补丁:QueryApiImpl 支持 CLSID_XUserImpl(免登录启动)"
python3 - "$SRC/dlls/xgameruntime/main.c" <<'PYEOF'
import sys

path = sys.argv[1]
anchor = """    else if ( IsEqualGUID( runtimeClassId, &CLSID_XNetworkingImpl ) )
    {
        return IXNetworkingImpl_QueryInterface( x_networking, interfaceId, out );
    }
"""
addition = """    else if ( IsEqualGUID( runtimeClassId, &CLSID_XUserImpl ) )
    {
        return IXUserImpl_QueryInterface( x_user, interfaceId, out );
    }
"""
src = open(path).read()
if "CLSID_XUserImpl" in src:
    print("main.c 已含 XUser 分支,跳过")
elif anchor not in src:
    sys.exit("未找到 XNetworking 分支锚点,无法为 QueryApiImpl 打 XUser 补丁")
else:
    open(path, "w").write(src.replace(anchor, anchor + addition, 1))
    print("已为 QueryApiImpl 补上 CLSID_XUserImpl 分支")
PYEOF

# 上游 XUser.cpp 的 XUserAddAsync/XUserAddResult 是纯桩:直接返回 E_NOTIMPL,且
# 从不完成调用方传入的异步块。基岩版启动时以
# XUserAddOptions_AddDefaultUserSilently(0x01) 调 XUserAddAsync,紧接着调
# XUserAddResult 取结果;拿到 E_NOTIMPL 后它的 C++ 侧抛未处理异常并 abort
# (退出码 3,窗口虽已创建但随即退出:dwmapi/WTSRegisterSessionNotification 之后
# 连续 44 层 __processing_throw 再 raise)。GDK 的文档语义是:找不到默认用户时该
# 异步操作以 E_GAMEUSER_NO_DEFAULT_USER(0x89245106) 结束,标题据此进入未登录流程
# —— Windows 上基岩版"未登录也能玩"依赖的正是这条路径。WineGDK 自带完整的
# XAsync 实现(XAsyncBegin/Schedule/Complete/GetResult,XAsyncRunProvider 即范例),
# 因此按 provider 模式补上即可,无需在 MChub 侧另注入 QueryApiImpl hook。
log "补丁:XUser 未登录时按 GDK 语义完成 XUserAddAsync(免登录启动)"
python3 - "$SRC/dlls/xgameruntime/GDKComponent/System/XUser.cpp" <<'PYEOF'
import sys

path = sys.argv[1]
src = open(path).read()

provider = """/* Xbox GDK semantics: when AddDefaultUserSilently finds no default user, the async
 * operation completes with E_GAMEUSER_NO_DEFAULT_USER so the title can continue in a
 * "not signed in" state. The upstream stub returned E_NOTIMPL and never completed the
 * async block, which makes Bedrock Edition throw an unhandled C++ exception and abort
 * (exit code 3). */
static HRESULT __stdcall XUserAddProvider( XAsyncOp op, const XAsyncProviderData *data )
{
    switch (op)
    {
        case XAsyncOp::Begin:
            return XAsyncSchedule( data->async, 0 );

        case XAsyncOp::DoWork:
            XAsyncComplete( data->async, E_GAMEUSER_NO_DEFAULT_USER, 0 );
            return S_OK;

        case XAsyncOp::Cancel:
        case XAsyncOp::Cleanup:
        case XAsyncOp::GetResult:
            break;
    }

    return S_OK;
}

"""

class_anchor = "class XUserImpl :"

old_impl = """    HRESULT WINAPI XUserAddAsync( XUserAddOptions options, XAsyncBlock *async ) override
    {
        FIXME( "options %d, async %p stub!\\n", (int)options, async );
        return E_NOTIMPL;
    }

    HRESULT WINAPI XUserAddResult( XAsyncBlock *async, XUserHandle *newUser ) override
    {
        FIXME( "async %p, newUser %p stub!\\n", async, newUser );
        return E_NOTIMPL;
    }
"""

new_impl = """    HRESULT WINAPI XUserAddAsync( XUserAddOptions options, XAsyncBlock *async ) override
    {
        TRACE( "options %d, async %p.\\n", (int)options, async );

        /* No signed-in Xbox user exists in this runtime (a real session is handled
         * outside of Wine by MChub). Complete the async block with the documented
         * "no default user" result instead of leaving it pending, so the title can
         * start in a not-signed-in state. */
        if (!async)
            return E_POINTER;

        return XAsyncBegin( async, nullptr, (const void *)XUserAddProvider, "XUserAddAsync", XUserAddProvider );
    }

    HRESULT WINAPI XUserAddResult( XAsyncBlock *async, XUserHandle *newUser ) override
    {
        TRACE( "async %p, newUser %p.\\n", async, newUser );

        if (!newUser)
            return E_POINTER;

        *newUser = nullptr;

        return XAsyncGetResult( async, (const void *)XUserAddProvider, sizeof(XUserHandle), newUser, nullptr );
    }
"""

if "XUserAddProvider" in src:
    print("XUser.cpp 已含 XUserAddProvider,跳过")
elif class_anchor not in src or old_impl not in src:
    sys.exit("未找到 XUser.cpp 的补丁锚点,无法为 XUserAddAsync 打补丁")
else:
    src = src.replace(class_anchor, provider + class_anchor, 1)
    src = src.replace(old_impl, new_impl, 1)
    open(path, "w").write(src)
    print("已按 GDK 语义实现 XUserAddAsync/XUserAddResult(未登录返回 E_GAMEUSER_NO_DEFAULT_USER)")
PYEOF

# XAsyncSchedule 在 state.Detach() 之后仍打印 TRACE("Before completion, queue here
# was %p", state->queue):Detach() 已把智能指针置空,m_state 变为 nullptr,于是这条
# TRACE 读 nullptr + queue 偏移(0x78)。后果是**只要开启 gdkc 日志通道,任何走到
# XAsyncSchedule 的运行都会在 xgameruntime+0x5490 触发访问违例(info[1]=0x78)并
# 被杀掉** —— 表现为"开日志就崩,不开日志正常",极易被误判成业务缺陷。
# 把 TRACE 提到 Detach 之前即可消除空指针解引用,同时保留原有日志语义。
log "补丁:XAsyncSchedule 的 TRACE 移到 Detach 之前(修掉 gdkc 日志通道下的空指针崩溃)"
python3 - "$SRC/dlls/xgameruntime/GDKComponent/System/Threading/XAsync.cpp" <<'PYEOF'
import sys

path = sys.argv[1]
src = open(path).read()

marker = 'TRACE("Before completion, queue here was %p\\n", state->queue);'

old = """    state.Detach();

    TRACE("Before completion, queue here was %p\\n", state->queue);

    return S_OK;
}"""

new = """    TRACE("Before completion, queue here was %p\\n", state->queue);

    state.Detach();

    return S_OK;
}"""

if marker not in src:
    sys.exit("未找到 XAsyncSchedule 的 TRACE 锚点,无法打补丁")
elif new in src:
    print("XAsync.cpp 的 TRACE 已在 Detach 之前,跳过")
elif old in src:
    open(path, "w").write(src.replace(old, new, 1))
    print("已把 XAsyncSchedule 的 TRACE 移到 state.Detach() 之前(消除空指针解引用)")
else:
    sys.exit("XAsyncSchedule 结构与预期不符,无法安全打补丁")
PYEOF

# 基岩版会在网络/遥测回调里用**空句柄**调用任务队列 API。实测崩溃现场:
#   0128:trace:gdkc:XTaskQueueDispatch queue 0000000000000000, port 1, timeoutInMs 0
#   0128:trace:seh:dispatch_exception code=c0000005 info[0]=0 info[1]=0
#   rip=xgameruntime+0x5a31   ; GetQueue() 的首条指令 cmp dword ptr [rcx], 0x41515545
# 上游 WineGDK 的 GetQueue() 直接解引用传入句柄,空句柄立刻访问违例;该 SEH 异常在
# C++ 栈上被当作 foreign exception 交给 terminate,整个进程以退出码 3 结束。
#
# GDK 的语义是"无效句柄返回错误",不是崩溃:XTaskQueueDispatch 返回 FALSE,其余返回
# E_GAMERUNTIME_INVALID_HANDLE。这里在 GetQueue() 里挡掉空句柄(以及内部用来表示
# "没有进程队列"的 -1 哨兵),并补上 XTaskQueueTerminate 缺失的判空(它原本直接
# aq->Terminate())。WARN 里带上调用方返回地址,便于下次从日志定位是哪个模块传的空句柄。
log "补丁:XTaskQueue 对空/无效句柄返回错误而不是解引用(修任务队列空指针崩溃)"
python3 - "$SRC/dlls/xgameruntime/GDKComponent/System/Threading/XTaskQueue.cpp" <<'PYEOF'
import sys

path = sys.argv[1]
src = open(path).read()

old_getqueue = """inline ITaskQueue* GetQueue(XTaskQueueHandle handle)
{
    if (handle->m_signature != TASK_QUEUE_SIGNATURE)
    {"""

new_getqueue = """inline ITaskQueue* GetQueue(XTaskQueueHandle handle)
{
    /* Validate the handle before dereferencing it: a null handle (or the -1 sentinel that
     * marks "no process task queue") is an invalid handle, which every caller already maps
     * to FALSE / E_GAMERUNTIME_INVALID_HANDLE. Bedrock Edition does call
     * XTaskQueueDispatch( NULL, XTaskQueuePort::Completion, 0 ) from its networking code. */
    if (!handle || handle == (XTaskQueueHandle)(intptr_t)-1)
    {
        WARN("invalid queue handle %p, caller %p.\\n", handle, __builtin_return_address(0));
        return nullptr;
    }

    if (handle->m_signature != TASK_QUEUE_SIGNATURE)
    {"""

old_terminate = """    referenced_ptr<ITaskQueue> aq(GetQueue(queue));
    return aq->Terminate(wait, callbackContext, callback);"""

new_terminate = """    referenced_ptr<ITaskQueue> aq(GetQueue(queue));
    RETURN_HR_IF(E_GAMERUNTIME_INVALID_HANDLE, aq == nullptr);

    return aq->Terminate(wait, callbackContext, callback);"""

if "invalid queue handle %p" in src:
    print("XTaskQueue.cpp 已含空句柄保护,跳过")
elif old_getqueue not in src:
    sys.exit("未找到 XTaskQueue.cpp 的 GetQueue 锚点,无法打补丁")
elif old_terminate not in src:
    sys.exit("未找到 XTaskQueueTerminate 锚点,无法打补丁")
else:
    src = src.replace(old_getqueue, new_getqueue, 1)
    src = src.replace(old_terminate, new_terminate, 1)
    open(path, "w").write(src)
    print("已让 GetQueue/XTaskQueueTerminate 对空句柄返回错误")
PYEOF

# 基岩版的 HTTPS 走 libHttpClient(GDK) -> XCurl(libcurl 的 WinHTTP 后端) -> 本运行时的
# winhttp。在真正发请求之前,libHttpClient 会先向 xgameruntime 询问目标 URL 的"安全信息"
# (XNetworkingQuerySecurityInformationForUrl{,Utf16}Async)。上游 WineGDK 这三个函数是
# 纯桩:只打印 FIXME 后返回 E_NOTIMPL,**从不完成调用方的 XAsyncBlock**。于是每个 https
# 请求都以"平台网络错误"结束,基岩版随即进入 HTTP 失败处理路径——
#
#   崩溃现场:Minecraft.Windows.exe+0x537caaf
#     mov rax,[rbx] / mov rax,[rax+0x20] / call [__guard_dispatch_icall_fptr]
#   rbx 指向的对象 vtable 为空(读取 [rbx] 成功、再读 [rax+0x20] 时 rax=0)。
#   崩溃前最后两个导入调用是
#     libHttpClient.GDK!HCHttpCallResponseGetPlatformNetworkErrorMessage
#     libHttpClient.GDK!HCHttpCallGetId
#   即"记录 HTTP 失败"的分支,而此时它依赖的游戏内部对象还没建立(所以是空指针)。
#
# 因此按 GDK 语义把安全信息查询真正实现出来:正常完成异步操作,回填平台支持的 TLS
# 协议位(TLS 1.2)且不做证书固定(未配置 thumbprint)。这样 libHttpClient 能继续走
# 真正的 TLS 握手(由运行时的 GnuTLS 完成,见 assemble-runtime.sh 的 gnutls 打包)。
log "补丁:XNetworking 安全信息查询改为真正完成异步(修 HTTPS 请求全部失败导致的启动崩溃)"
python3 - "$SRC/dlls/xgameruntime/GDKComponent/System/XNetworking.cpp" <<'PYEOF'
import sys

path = sys.argv[1]
src = open(path, encoding="utf-8").read()

provider = """/* GDK: the security information query reports which TLS protocols the platform
 * permits for a URL and (optionally) certificate thumbprints a title wants to
 * pin. The upstream stubs returned E_NOTIMPL and never completed the caller's
 * async block, which makes libHttpClient fail every https request; Minecraft
 * Bedrock then faults while reporting that failure. Complete the operation the
 * way the GDK does: advertise TLS 1.2 and no certificate pinning. */
static HRESULT __stdcall XNetworkingSecurityInformationProvider( XAsyncOp op, const XAsyncProviderData *data )
{
    switch (op)
    {
        case XAsyncOp::Begin:
            return XAsyncSchedule( data->async, 0 );

        case XAsyncOp::DoWork:
            XAsyncComplete( data->async, S_OK, sizeof(XNetworkingSecurityInformation) );
            return S_OK;

        case XAsyncOp::GetResult:
            if (data->buffer && data->bufferSize >= sizeof(XNetworkingSecurityInformation))
            {
                XNetworkingSecurityInformation *info = (XNetworkingSecurityInformation *)data->buffer;

                memset( info, 0, sizeof(*info) );
                /* WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2 */
                info->enabledHttpSecurityProtocolFlags = 0x00000800;
                info->thumbprintCount = 0;
                info->thumbprints = nullptr;
            }
            return S_OK;

        case XAsyncOp::Cancel:
        case XAsyncOp::Cleanup:
            break;
    }

    return S_OK;
}

"""

class_anchor = "class XNetworkingImpl :"

replacements = [
    ("""    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlAsync( LPCSTR url, XAsyncBlock *asyncBlock ) override
    {
        FIXME( "url %p, asyncBlock %p stub!\\n", url, asyncBlock );
        return E_NOTIMPL;
    }
""",
     """    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlAsync( LPCSTR url, XAsyncBlock *asyncBlock ) override
    {
        TRACE( "url %s, asyncBlock %p.\\n", debugstr_a( url ), asyncBlock );

        if (!asyncBlock)
            return E_POINTER;

        return XAsyncBegin( asyncBlock, nullptr, (const void *)XNetworkingSecurityInformationProvider,
                            "XNetworkingQuerySecurityInformationForUrlAsync",
                            XNetworkingSecurityInformationProvider );
    }
"""),
    ("""    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlAsyncResultSize( XAsyncBlock *asyncBlock, SIZE_T *securityInformationBufferByteCount ) override
    {
        FIXME( "asyncBlock %p, securityInformationBufferByteCount %p stub!\\n", asyncBlock, securityInformationBufferByteCount );
        return E_NOTIMPL;
    }
""",
     """    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlAsyncResultSize( XAsyncBlock *asyncBlock, SIZE_T *securityInformationBufferByteCount ) override
    {
        TRACE( "asyncBlock %p, securityInformationBufferByteCount %p.\\n", asyncBlock, securityInformationBufferByteCount );

        if (!securityInformationBufferByteCount)
            return E_POINTER;

        return XAsyncGetResultSize( asyncBlock, securityInformationBufferByteCount );
    }
"""),
    ("""    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlAsyncResult( XAsyncBlock *asyncBlock, SIZE_T securityInformationBufferByteCount, SIZE_T *securityInformationBufferByteCountUsed, UINT8 *securityInformationBuffer, XNetworkingSecurityInformation **securityInformation ) override
    {
        FIXME( "asyncBlock %p, securityInformationBufferByteCount %lld, securityInformationBufferByteCountUsed %p, securityInformationBuffer %p, securityInformation %p stub!\\n", asyncBlock, securityInformationBufferByteCount, securityInformationBufferByteCountUsed, securityInformationBuffer, securityInformation );
        return E_NOTIMPL;
    }
""",
     """    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlAsyncResult( XAsyncBlock *asyncBlock, SIZE_T securityInformationBufferByteCount, SIZE_T *securityInformationBufferByteCountUsed, UINT8 *securityInformationBuffer, XNetworkingSecurityInformation **securityInformation ) override
    {
        HRESULT hr;

        TRACE( "asyncBlock %p, securityInformationBufferByteCount %lld, securityInformationBufferByteCountUsed %p, securityInformationBuffer %p, securityInformation %p.\\n", asyncBlock, securityInformationBufferByteCount, securityInformationBufferByteCountUsed, securityInformationBuffer, securityInformation );

        if (!securityInformationBuffer)
            return E_POINTER;

        hr = XAsyncGetResult( asyncBlock, (const void *)XNetworkingSecurityInformationProvider,
                              securityInformationBufferByteCount, securityInformationBuffer,
                              securityInformationBufferByteCountUsed );
        if (FAILED(hr))
            return hr;

        if (securityInformation)
            *securityInformation = (XNetworkingSecurityInformation *)securityInformationBuffer;

        return S_OK;
    }
"""),
    ("""    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlUtf16Async( LPCWSTR url, XAsyncBlock *asyncBlock ) override
    {
        FIXME( "url %p, asyncBlock %p stub!\\n", url, asyncBlock );
        return E_NOTIMPL;
    }
""",
     """    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlUtf16Async( LPCWSTR url, XAsyncBlock *asyncBlock ) override
    {
        TRACE( "url %s, asyncBlock %p.\\n", debugstr_w( url ), asyncBlock );

        if (!asyncBlock)
            return E_POINTER;

        return XAsyncBegin( asyncBlock, nullptr, (const void *)XNetworkingSecurityInformationProvider,
                            "XNetworkingQuerySecurityInformationForUrlUtf16Async",
                            XNetworkingSecurityInformationProvider );
    }
"""),
    ("""    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlUtf16AsyncResultSize( XAsyncBlock *asyncBlock, SIZE_T *securityInformationBufferByteCount ) override
    {
        FIXME( "asyncBlock %p, securityInformationBufferByteCount %p stub!\\n", asyncBlock, securityInformationBufferByteCount );
        return E_NOTIMPL;
    }
""",
     """    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlUtf16AsyncResultSize( XAsyncBlock *asyncBlock, SIZE_T *securityInformationBufferByteCount ) override
    {
        TRACE( "asyncBlock %p, securityInformationBufferByteCount %p.\\n", asyncBlock, securityInformationBufferByteCount );

        if (!securityInformationBufferByteCount)
            return E_POINTER;

        return XAsyncGetResultSize( asyncBlock, securityInformationBufferByteCount );
    }
"""),
    ("""    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlUtf16AsyncResult( XAsyncBlock *asyncBlock, SIZE_T securityInformationBufferByteCount, SIZE_T *securityInformationBufferByteCountUsed, UINT8 *securityInformationBuffer, XNetworkingSecurityInformation **securityInformation ) override
    {
        TRACE( "asyncBlock %p, securityInformationBufferByteCount %lld, securityInformationBufferByteCountUsed %p, securityInformationBuffer %p, securityInformation %p stub!\\n", asyncBlock, securityInformationBufferByteCount, securityInformationBufferByteCountUsed, securityInformationBuffer, securityInformation );
        return E_NOTIMPL;
    }
""",
     """    HRESULT WINAPI XNetworkingQuerySecurityInformationForUrlUtf16AsyncResult( XAsyncBlock *asyncBlock, SIZE_T securityInformationBufferByteCount, SIZE_T *securityInformationBufferByteCountUsed, UINT8 *securityInformationBuffer, XNetworkingSecurityInformation **securityInformation ) override
    {
        HRESULT hr;

        TRACE( "asyncBlock %p, securityInformationBufferByteCount %lld, securityInformationBufferByteCountUsed %p, securityInformationBuffer %p, securityInformation %p.\\n", asyncBlock, securityInformationBufferByteCount, securityInformationBufferByteCountUsed, securityInformationBuffer, securityInformation );

        if (!securityInformationBuffer)
            return E_POINTER;

        hr = XAsyncGetResult( asyncBlock, (const void *)XNetworkingSecurityInformationProvider,
                              securityInformationBufferByteCount, securityInformationBuffer,
                              securityInformationBufferByteCountUsed );
        if (FAILED(hr))
            return hr;

        if (securityInformation)
            *securityInformation = (XNetworkingSecurityInformation *)securityInformationBuffer;

        return S_OK;
    }
"""),
]

if "XNetworkingSecurityInformationProvider" in src:
    print("XNetworking.cpp 已实现安全信息查询,跳过")
elif class_anchor not in src:
    sys.exit("未找到 XNetworkingImpl 类定义,无法打安全信息查询补丁")
else:
    for old, new in replacements:
        if old not in src:
            sys.exit("XNetworking.cpp 的桩结构与预期不符,无法安全打补丁")
        src = src.replace(old, new, 1)
    src = src.replace(class_anchor, provider + class_anchor, 1)
    open(path, "w", encoding="utf-8").write(src)
    print("已实现 XNetworkingQuerySecurityInformationForUrl{,Utf16}Async(完成异步并回填 TLS 1.2/无证书固定)")
PYEOF

# Wine 前缀里的 GameInputRedistService.exe 从 ntdll.dll 导入 NtQueryWnfStateData,
# 上游 WineGDK 的 ntdll.spec 没有该导出,Wine loader 只能生成 unimplemented
# function stub,游戏启动早期一调用就 abort(exit code=3)。
#
# 这里把它做成 ntdll 的**普通 PE 导出**,而不是 -syscall:
#   - -syscall 会进入 ntsyscalls.h 的 ALL_SYSCALLS,于是 dlls/wow64/syscall.c 的表
#     也要引用同名的 wow64_NtQueryWnfStateData,而 Wine 里没有这个实现,链接期直接
#     报 `syscall.o:(.rdata+0xdb8): undefined reference to wow64_NtQueryWnfStateData`;
#   - 调用方是按名字从 ntdll.dll 导入的,普通 PE 导出足够,不需要系统调用号。
# 语义:没有 WNF 订阅/状态时返回 STATUS_WNF_NAME_NOT_FOUND(0xC0000277)。
log "补丁:ntdll 补 NtQueryWnfStateData 的 PE 导出与最小实现(WNF 状态不存在)"
python3 - "$SRC/dlls/ntdll" <<'PYEOF'
import os, sys

ntdll_dir = sys.argv[1]
spec = os.path.join(ntdll_dir, "ntdll.spec")
target = os.path.join(ntdll_dir, "sync.c")  # PE 侧实现
if not os.path.isfile(spec):
    sys.exit("找不到 dlls/ntdll/ntdll.spec,无法补 WNF 导出")
if not os.path.isfile(target):
    sys.exit("找不到 dlls/ntdll/sync.c,无法追加 WNF 实现")

decl = "@ stdcall NtQueryWnfStateData(ptr ptr ptr ptr ptr ptr)\n"
src = open(spec, encoding="utf-8").read()
if "NtQueryWnfStateData" not in src:
    if not src.endswith("\n"):
        src += "\n"
    open(spec, "w", encoding="utf-8").write(src + decl)
    print("已在 ntdll.spec 追加 NtQueryWnfStateData 导出")
else:
    print("ntdll.spec 已含 NtQueryWnfStateData,跳过")

stub = """
/* WineGDK: WNF state subscription is not backed by the Wine server on macOS.
 * Return STATUS_WNF_NAME_NOT_FOUND so callers (GameInput, Game Bar, ...) fall
 * back to their normal no-state path instead of aborting on a missing export. */
NTSTATUS WINAPI NtQueryWnfStateData( const void *state_name, const void *type_id,
                                     const void *explicit_scope, ULONG *change_stamp,
                                     void *buffer, ULONG *length )
{
    (void)state_name; (void)type_id; (void)explicit_scope;
    (void)change_stamp; (void)buffer; (void)length;
    return (NTSTATUS)0xC0000277; /* STATUS_WNF_NAME_NOT_FOUND */
}
"""
if "NtQueryWnfStateData(" in open(target, errors="ignore").read():
    print("dlls/ntdll/sync.c 已实现 NtQueryWnfStateData,跳过")
else:
    with open(target, "a", encoding="utf-8") as f:
        f.write(stub)
    print("已在 dlls/ntdll/sync.c 追加 NtQueryWnfStateData 实现")
PYEOF

# 上面只解决了 GameInputRedistService 的第一处调用。把实例目录里的 PE 逐个解析导入表、
# 再和本运行时 Wine 的导出表对比后,还能看到这些"游戏启动早期就会调用"的缺失导出
# (它们都属于 WinAppSDK / XAML / CoreMessaging 的框架层):
#
#   Microsoft.Internal.FrameworkUdk.dll : NtQueryWnfStateData(已补)、
#                                          RtlSubscribeWnfStateChangeNotification、
#                                          RtlUnsubscribeWnfStateChangeNotification
#   dwmcorei.dll                        : 同上三个 WNF 相关
#   Microsoft.UI.Input.dll              : RtlIsMultiSessionSku
#   CoreMessagingXP.dll                 : NtCreateWaitCompletionPacket、
#                                          NtAssociateWaitCompletionPacket、
#                                          NtCancelWaitCompletionPacket、NtAlpcQueryInformation
#   CoreMessagingXP.dll                 : shcore!UnsubscribeFeatureStateChangeNotification
#   Microsoft.WindowsAppRuntime.dll     : kernel32!OpenPackageInfoByFullName/GetPackageInfo/
#                                          ClosePackageInfo/FindPackagesByPackageFamily/
#                                          PackageFamilyNameFromFullName/PackageFamilyNameFromId/
#                                          SetThreadpoolWaitEx
#   Microsoft.ui.xaml.dll               : kernel32!OfferVirtualMemory/ReclaimVirtualMemory、
#                                          uxtheme!GetThemeAnimationTransform/
#                                          GetThemeTimingFunction/GetThemeAnimationProperty
#   Microsoft.UI.Input.dll              : user32!EvaluateProximityToPolygon
#
# Wine 对"有导入、无导出"的符号会生成 unimplemented stub,调用即
# `wine: Call from ... to unimplemented function ... aborting`,整局直接以退出码 3 结束,
# 所以这里按最小语义补齐:WNF 订阅按"没有状态"处理,等待完成包/ALPC 返回
# STATUS_NOT_IMPLEMENTED,包管理类返回 ERROR_NOT_FOUND,主题动画返回 E_NOTIMPL。
# 这些桩都放在各 DLL 目录下新建的 winegdk_stubs.c 里,避免改动上游既有文件带来的
# 合并冲突。注意:tools/make_makefiles 并不是扫描目录,而是用 `git ls-files -c` 取文件
# 列表,未加入索引的新文件不会被写进 SOURCES —— 那样 spec 里已声明导出、实现却根本不
# 参与链接,kernel32 会在链接期报一排 "undefined reference to PackageFamilyNameFromFullName"
# 之类的错误。因此写完桩文件后必须先 git add,再跑 make_makefiles。
log "补丁:补齐 WinAppSDK/XAML/CoreMessaging 依赖的 ntdll/shcore/kernel32/uxtheme/user32 导出"
python3 - "$SRC" <<'PYEOF'
import os, sys

src_root = sys.argv[1]

NTDLL_IMPL = """
/* --- WineGDK: GDK / WinAppSDK framework imports --- */

/* WNF subscriptions are not backed by the Wine server on macOS. Report
 * "no such state" so callers take their normal no-state path. */
unsigned long WINAPI RtlSubscribeWnfStateChangeNotification( void **subscription, void *state_name,
                                                             unsigned long change_stamp, void *callback,
                                                             void *context, unsigned long type_id,
                                                             unsigned long buffer_size, void *buffer )
{
    (void)state_name; (void)change_stamp; (void)callback; (void)context;
    (void)type_id; (void)buffer_size; (void)buffer;
    if (subscription) *subscription = NULL;
    return 0xC0000277; /* STATUS_WNF_NAME_NOT_FOUND */
}

unsigned long WINAPI RtlUnsubscribeWnfStateChangeNotification( void *subscription )
{
    (void)subscription;
    return 0; /* ERROR_SUCCESS */
}

int WINAPI RtlIsMultiSessionSku(void)
{
    return 0; /* FALSE: this is a single-session desktop */
}

/* Wait completion packets and ALPC are not implemented by this Wine; return an
 * error instead of aborting so CoreMessaging can fall back. */
long WINAPI NtCreateWaitCompletionPacket( void **handle, unsigned long access, void *attributes )
{
    (void)access; (void)attributes;
    if (handle) *handle = NULL;
    return 0xC0000002; /* STATUS_NOT_IMPLEMENTED */
}

long WINAPI NtAssociateWaitCompletionPacket( unsigned long packet, unsigned long io_object,
                                             unsigned long target, void *key, void *context,
                                             long status, unsigned long value, void *already_signaled )
{
    (void)packet; (void)io_object; (void)target; (void)key; (void)context;
    (void)status; (void)value; (void)already_signaled;
    return 0xC0000002;
}

long WINAPI NtCancelWaitCompletionPacket( unsigned long packet, int remove )
{
    (void)packet; (void)remove;
    return 0xC0000002;
}

long WINAPI NtAlpcQueryInformation( unsigned long port, long info_class, void *buffer,
                                    unsigned long length, unsigned long *return_length )
{
    (void)port; (void)info_class; (void)buffer; (void)length;
    if (return_length) *return_length = 0;
    return 0xC0000002;
}
"""

SHCORE_IMPL = """
#include "windef.h"

/* Feature-state subscriptions are not implemented; unsubscribing is a no-op. */
long WINAPI UnsubscribeFeatureStateChangeNotification( void *notification )
{
    (void)notification;
    return 0; /* S_OK */
}
"""

KERNEL32_IMPL = """
#include "windef.h"
#include "winerror.h"

/* 只包含 windef.h:winbase.h 会连带引入 mingw 的 memoryapi.h / threadpoolapiset.h,
 * 其中 OfferVirtualMemory / SetThreadpoolWaitEx 的原型与本文件的桩不一致(参数类型不同),
 * 会变成 "conflicting types" 编译错误。 */
/* The app model (MSIX packaging) is not available under Wine. Report "not found"
 * instead of aborting the process; WinAppSDK falls back to unpackaged mode. */
long WINAPI PackageFamilyNameFromFullName( const void *full_name, unsigned long *length, void *family_name )
{
    (void)full_name;
    if (length) *length = 0;
    (void)family_name;
    return ERROR_NOT_FOUND;
}

long WINAPI PackageFamilyNameFromId( const void *package_id, unsigned long *length, void *family_name )
{
    (void)package_id;
    if (length) *length = 0;
    (void)family_name;
    return ERROR_NOT_FOUND;
}

long WINAPI OpenPackageInfoByFullName( const void *full_name, unsigned long reserved, void **info_reference )
{
    (void)full_name; (void)reserved;
    if (info_reference) *info_reference = NULL;
    return ERROR_NOT_FOUND;
}

long WINAPI GetPackageInfo( void *info_reference, unsigned long flags, unsigned long info_class,
                            void *buffer, unsigned long *length )
{
    (void)info_reference; (void)flags; (void)info_class; (void)buffer;
    if (length) *length = 0;
    return ERROR_NOT_FOUND;
}

long WINAPI ClosePackageInfo( void *info_reference )
{
    (void)info_reference;
    return ERROR_SUCCESS;
}

long WINAPI FindPackagesByPackageFamily( const void *family_name, unsigned long flags,
                                         unsigned long *count, void *full_names,
                                         unsigned long *full_name_lengths, void *buffer,
                                         unsigned long *buffer_length )
{
    (void)family_name; (void)flags; (void)full_names; (void)full_name_lengths; (void)buffer;
    if (count) *count = 0;
    if (buffer_length) *buffer_length = 0;
    return ERROR_NOT_FOUND;
}

int WINAPI SetThreadpoolWaitEx( void *wait, void *handle, const void *timeout, void *reserved )
{
    (void)wait; (void)handle; (void)timeout; (void)reserved;
    return 1; /* TRUE */
}

long WINAPI OfferVirtualMemory( void *address, unsigned long size, int priority )
{
    (void)address; (void)size; (void)priority;
    return ERROR_SUCCESS;
}

long WINAPI ReclaimVirtualMemory( const void *address, unsigned long size )
{
    (void)address; (void)size;
    return ERROR_SUCCESS;
}
"""

UXTHEME_IMPL = """
#include "windef.h"

/* Storyboard animation properties are not implemented; XAML treats E_NOTIMPL as
 * "no animation" and falls back to instant transitions. */
long WINAPI GetThemeAnimationTransform( long theme, int storyboard, int transform_index,
                                        int timing_function_index, void *transform )
{
    (void)theme; (void)storyboard; (void)transform_index;
    (void)timing_function_index; (void)transform;
    return 0x80004001; /* E_NOTIMPL */
}

long WINAPI GetThemeTimingFunction( long theme, int timing_function, void *timing )
{
    (void)theme; (void)timing_function; (void)timing;
    return 0x80004001;
}

long WINAPI GetThemeAnimationProperty( long theme, int storyboard, int target, int property,
                                       int index, int sub_id, int unknown, void *value )
{
    (void)theme; (void)storyboard; (void)target; (void)property;
    (void)index; (void)sub_id; (void)unknown; (void)value;
    return 0x80004001;
}
"""

USER32_IMPL = """
#include "windef.h"

/* Touch hit-testing geometry is not implemented; report "not inside" so callers
 * skip proximity handling instead of aborting. */
int WINAPI EvaluateProximityToPolygon( unsigned long vertex_count, const void *vertices,
                                       const void *input, void *evaluation )
{
    (void)vertex_count; (void)vertices; (void)input; (void)evaluation;
    return 0; /* FALSE */
}
"""

# (dll 目录, spec 文件名, spec 追加行[(符号, 行)], 实现文件, 实现代码)
TARGETS = [
    (
        "ntdll", "ntdll.spec",
        [
            ("RtlSubscribeWnfStateChangeNotification",
             "@ stdcall RtlSubscribeWnfStateChangeNotification(ptr ptr long ptr ptr long long ptr)\n"),
            ("RtlUnsubscribeWnfStateChangeNotification",
             "@ stdcall RtlUnsubscribeWnfStateChangeNotification(ptr)\n"),
            ("RtlIsMultiSessionSku", "@ stdcall RtlIsMultiSessionSku()\n"),
            ("NtCreateWaitCompletionPacket", "@ stdcall NtCreateWaitCompletionPacket(ptr long ptr)\n"),
            ("NtAssociateWaitCompletionPacket",
             "@ stdcall NtAssociateWaitCompletionPacket(long long long ptr ptr long long ptr)\n"),
            ("NtCancelWaitCompletionPacket", "@ stdcall NtCancelWaitCompletionPacket(long long)\n"),
            ("NtAlpcQueryInformation", "@ stdcall NtAlpcQueryInformation(long long ptr long ptr)\n"),
        ],
        "sync.c", NTDLL_IMPL,
    ),
    (
        "shcore", "shcore.spec",
        [("UnsubscribeFeatureStateChangeNotification",
          "@ stdcall UnsubscribeFeatureStateChangeNotification(long)\n")],
        "winegdk_stubs.c", SHCORE_IMPL,
    ),
    (
        "kernel32", "kernel32.spec",
        [
            ("PackageFamilyNameFromFullName", "@ stdcall PackageFamilyNameFromFullName(ptr ptr ptr)\n"),
            ("PackageFamilyNameFromId", "@ stdcall PackageFamilyNameFromId(ptr ptr ptr)\n"),
            ("OpenPackageInfoByFullName", "@ stdcall OpenPackageInfoByFullName(ptr long ptr)\n"),
            ("GetPackageInfo", "@ stdcall GetPackageInfo(ptr long long ptr ptr)\n"),
            ("ClosePackageInfo", "@ stdcall ClosePackageInfo(ptr)\n"),
            ("FindPackagesByPackageFamily", "@ stdcall FindPackagesByPackageFamily(ptr long ptr ptr ptr ptr ptr)\n"),
            ("SetThreadpoolWaitEx", "@ stdcall SetThreadpoolWaitEx(ptr ptr ptr ptr)\n"),
            ("OfferVirtualMemory", "@ stdcall OfferVirtualMemory(ptr long long)\n"),
            ("ReclaimVirtualMemory", "@ stdcall ReclaimVirtualMemory(ptr long)\n"),
        ],
        "winegdk_stubs.c", KERNEL32_IMPL,
    ),
    (
        "uxtheme", "uxtheme.spec",
        [
            ("GetThemeAnimationTransform", "@ stdcall GetThemeAnimationTransform(long long long long ptr)\n"),
            ("GetThemeTimingFunction", "@ stdcall GetThemeTimingFunction(long long ptr)\n"),
            ("GetThemeAnimationProperty", "@ stdcall GetThemeAnimationProperty(long long long long long long long ptr)\n"),
        ],
        "winegdk_stubs.c", UXTHEME_IMPL,
    ),
    (
        "user32", "user32.spec",
        [("EvaluateProximityToPolygon", "@ stdcall EvaluateProximityToPolygon(long ptr ptr ptr)\n")],
        "winegdk_stubs.c", USER32_IMPL,
    ),
]

for dll, spec_name, symbols, impl_name, impl_code in TARGETS:
    dll_dir = os.path.join(src_root, "dlls", dll)
    spec = os.path.join(dll_dir, spec_name)
    if not os.path.isfile(spec):
        sys.exit("找不到 %s,无法补框架导出" % spec)

    spec_src = open(spec, encoding="utf-8").read()
    # 只看**生效的**导出行:上游把未实现的符号写成 `# @ stub Foo`,直接做子串判断会误
    # 认为已经导出(shcore 的 UnsubscribeFeatureStateChangeNotification、user32 的
    # EvaluateProximityToPolygon 都是这种),从而跳过补丁、运行时仍然 abort。
    active_lines = [ln for ln in spec_src.splitlines() if ln.lstrip().startswith("@")]
    added = []
    for symbol, line in symbols:
        if any(symbol in ln for ln in active_lines):
            continue
        spec_src += line
        added.append(symbol)
    if added:
        open(spec, "w", encoding="utf-8").write(spec_src)

    impl = os.path.join(dll_dir, impl_name)
    existing = open(impl, errors="ignore").read() if os.path.isfile(impl) else ""
    if all(symbol in existing for symbol, _ in symbols):
        print("%s: 实现已存在,跳过" % dll)
        continue
    with open(impl, "a", encoding="utf-8") as f:
        f.write(impl_code)
    print("%s: spec 追加 %d 个导出,实现写入 %s" % (dll, len(added), impl_name))
PYEOF

log "把新建的桩源文件加入 git 索引(make_makefiles 只认 git ls-files 里的文件)"
git -C "$SRC" add -A

log "生成 configure / Makefile / spec"
cd "$SRC"
./tools/make_requests
./tools/make_specfiles
./tools/make_makefiles
autoreconf -f

log "configure(win64 + mingw 交叉编译)"
rm -rf "$BUILD"
mkdir -p "$BUILD"
cd "$BUILD"
../configure -C --enable-win64 --with-mingw \
  --prefix=/usr/local \
  --with-vulkan \
  --disable-tests \
  --without-alsa --without-capi --without-cups --without-dbus --without-gphoto \
  --without-gssapi --without-gstreamer --without-hwloc --without-inotify \
  --without-krb5 --without-netapi --without-opencl --without-oss --without-pcap \
  --without-pcsclite --without-pulse --without-sane --without-sdl --without-udev \
  --without-usb --without-v4l2 --without-wayland \
  BISON="$BISON_BIN" \
  CPPFLAGS="-I$BREW/include" \
  LDFLAGS="-L$BREW/lib $VULKAN_LDFLAGS"

# 尽早确认 SONAME_LIBVULKAN 已定义。没定义的话 win32u 会编成
# "built without Vulkan support",而此时 make 还没跑,失败成本最低。
if ! grep -q '^#define SONAME_LIBVULKAN' "$BUILD/include/config.h"; then
  echo "错误:configure 未定义 SONAME_LIBVULKAN,说明 vulkan 检测失败。" >&2
  echo "      确认 VULKAN_LOADER_DIR 指向含 lib/libvulkan.dylib 的目录。" >&2
  grep -n -i 'vulkan' "$BUILD/config.log" | tail -20 >&2 || true
  exit 1
fi
log "configure 已定义 SONAME_LIBVULKAN:$(grep '^#define SONAME_LIBVULKAN' "$BUILD/include/config.h")"

log "make -j$(sysctl -n hw.activecpu)"
make -s -j"$(sysctl -n hw.activecpu)"

log "make install -> $STAGE"
rm -rf "$STAGE"
make -s install DESTDIR="$STAGE"

log "校验关键产物"
test -f "$STAGE/usr/local/lib/wine/x86_64-windows/xgameruntime.dll"
test -f "$STAGE/usr/local/lib/wine/x86_64-unix/xgameruntime.so"

if command -v strings >/dev/null 2>&1; then
  log "校验 Vulkan 支持已编入(DXVK/vkd3d-proton 依赖)"
  if strings "$STAGE/usr/local/lib/wine/x86_64-unix/win32u.so" | grep -q "built without Vulkan"; then
    echo "错误:Wine 未启用 Vulkan 支持(确认 vulkan-loader/vulkan-headers 已安装且 configure 未被跳过)" >&2
    exit 1
  fi
  # unix 侧按 soname dlopen,assemble-runtime.sh 会据此把对应 dylib 收进 render/lib。
  strings "$STAGE/usr/local/lib/wine/x86_64-unix/win32u.so" | grep -E '^libvulkan.*\.dylib$' | sort -u || true
  strings "$STAGE/usr/local/lib/wine/x86_64-unix/win32u.so" | grep -E '^libfreetype.*\.dylib$' | sort -u || true
fi

log "裁剪并组装到 $OUT"
rm -rf "$OUT"
mkdir -p "$OUT"
cp -a "$STAGE/usr/local/." "$OUT/"

# 去掉不需要的内容:开发头文件、静态库、man、桌面集成文件。
# include/ 与 lib/wine/x86_64-windows/*.a 必须保留:build-dxmt.sh 用这棵安装树作为
# DXMT 的 wine_install_path,需要 Wine 头文件、libwinecrt0.a / libntdll.a /
# libdbghelp.a,以及 bin/winebuild 来生成 builtin 模块。
rm -rf "$OUT/share/man" "$OUT/share/applications" "$OUT/share/icons"
find "$OUT/lib/wine/x86_64-unix" -name '*.a' -delete
find "$OUT" -name '*.la' -delete
find "$OUT" -name '*.def' -delete

log "strip"
find "$OUT/lib/wine/x86_64-unix" -type f -name '*.so' -exec strip -x {} + 2>/dev/null || true
find "$OUT/lib/wine/x86_64-windows" -type f -name '*.dll' \
  -exec "$MINGW/bin/x86_64-w64-mingw32-strip" --strip-unneeded {} + 2>/dev/null || true
strip -x "$OUT/bin/wine" 2>/dev/null || true
find "$OUT/bin" -type f ! -name 'wine' -exec strip -x {} + 2>/dev/null || true

log "完成,$(du -sh "$OUT" | cut -f1)"
"$OUT/bin/wine" --version || echo "警告:当前环境无法直接执行 wine(--version 失败),产物已生成"