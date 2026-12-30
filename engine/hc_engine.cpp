// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
// hc_engine.cpp - the HopCast engine as a DLL.
//   UxPlay --local socket--> receiver --> GPU decode (FFmpeg D3D11VA) --> shared texture --> WPF (D3DImage)
// It also decodes and plays the phone's sound. The window (WPF) only gets callbacks and a surface to show.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "live_rx.h"
#include <windows.h>
#include <mmsystem.h>
#include <d3d9.h>
#include <d3d11_4.h>
#include <dxgi1_5.h>
#include <wrl/client.h>
#include <mmdeviceapi.h>
#include <propsys.h>
#include <initguid.h>
#include <functiondiscoverykeys_devpkey.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <deque>
#include <map>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/hwcontext.h>
#include <libavutil/hwcontext_d3d11va.h>
}

using Microsoft::WRL::ComPtr;
#include "live_audio.h"
#include "wasapi_out.h"
#include "recorder.h"

#define HC_API extern "C" __declspec(dllexport)

// ------------------------------------------------------------------ public types (mirrored in C#)
typedef struct {
    int port;                 // local port UxPlay sends to
    int audio;                // 1 = play the phone's sound
    int video_delay_ms;       // hold each picture this long so it lines up with the sound
    int audio_prebuffer_ms;
    int phone_volume;         // 1 = follow the phone's volume buttons
} hc_config;

typedef struct {              // 5 doubles, 6 int64, 6 ints = 112 bytes (no padding)
    double fps, viewer_ms, arrival_median_ms, arrival_p95_ms, sound_peak_ms;
    long long packets, decoded, shown, skipped, audio_frames, audio_underruns;
    int state, width, height, codec_h265, connected, reserved;
} hc_stats;

static_assert(sizeof(hc_stats) == 112, "hc_stats must be 112 bytes (the C# side expects exactly that)");
static_assert(sizeof(hc_config) == 20, "hc_config must be 20 bytes (the C# side expects exactly that)");

enum { HC_WAITING = 0, HC_CONNECTED = 1, HC_STREAMING = 2, HC_STALLED = 3, HC_ERROR = 4 };

typedef void (*hc_state_fn)(int state, int w, int h);
typedef void (*hc_size_fn)(int w, int h);
typedef void (*hc_frame_fn)(void);

// ------------------------------------------------------------------ state
static std::mutex g_mx;   // guards the shared surface pointers and the statistics
static HWND g_hwnd = nullptr;
static ComPtr<IDirect3D9Ex> g_d3d9;
static ComPtr<IDirect3DDevice9Ex> g_dev9;
static ComPtr<ID3D11Device> g_dev;
static ComPtr<ID3D11DeviceContext> g_ctx;
static ComPtr<ID3D11VideoDevice> g_vdev;
static ComPtr<ID3D11VideoContext> g_vctx;
static ComPtr<ID3D11VideoContext1> g_vctx1;
static ComPtr<ID3D11Query> g_query;
static ComPtr<ID3D11Texture2D> g_shared;
static ComPtr<ID3D11RenderTargetView> g_rtv;
static ComPtr<IDirect3DTexture9> g_tex9;
static ComPtr<IDirect3DSurface9> g_surf9;
static int g_w = 0, g_h = 0;
static ComPtr<ID3D11VideoProcessorEnumerator> g_vpe;
static ComPtr<ID3D11VideoProcessor> g_vp;
static ComPtr<ID3D11VideoProcessorOutputView> g_outView;
static int g_vpInW = 0, g_vpInH = 0, g_vpOutW = 0, g_vpOutH = 0;
static std::map<std::pair<ID3D11Texture2D*, UINT>, ComPtr<ID3D11VideoProcessorInputView>> g_views;
static void* g_lastFramesCtx = nullptr;
static AVBufferRef* g_hwdev = nullptr;

static std::thread g_thread;
static std::atomic<bool> g_quit{false};
static bool g_started = false;
static hc_state_fn g_onState = nullptr;
static hc_size_fn g_onSize = nullptr;
static hc_frame_fn g_onFrame = nullptr;
static hc_config g_cfg = {};
static std::atomic<int> g_videoDelayMs{0};
static std::atomic<bool> g_audioOn{true}, g_phoneVol{true};
static std::atomic<int> g_state{HC_WAITING};
static std::string g_err, g_gpu, g_summary;

static Recorder* g_rec = new Recorder();
static ComPtr<ID3D11Texture2D> g_stage;   // CPU-readable copy of the picture, for the recorder
static int g_stageW = 0, g_stageH = 0;

static PcmRing g_ring(44100 * 3);
static WasapiOut g_sound;

// statistics (guarded by g_mx)
static std::deque<double> g_viewerMs, g_receiptMs;
static std::deque<double> g_shownAt;
static long long g_packets = 0, g_decoded = 0, g_shown = 0, g_skipped = 0, g_audioFrames = 0;
static long long g_packetsBase = 0, g_underrunBase = 0;   // so a session report counts from the start of THAT session
static std::atomic<int> g_userVol{100};                   // HopCast's own volume, 0..100, independent of Windows and the phone
static int g_codecH265 = 0;
static std::vector<std::string> g_sizes;
static size_t g_maxQueue = 0;
static uint64_t g_audioTrims = 0, g_sessions = 0;

static double now_ms() { return rx_now_ms(); }

static std::string av_err(int e) {
    char buf[256];
    av_strerror(e, buf, sizeof(buf));
    return buf;
}

static bool fail(const std::string& msg) {
    g_err = msg;
    return false;
}
static bool fail_hr(const char* what, HRESULT hr) {
    char b[240];
    snprintf(b, sizeof(b), "%s failed (0x%08lX)", what, (unsigned long)hr);
    return fail(b);
}

static double percentile(std::vector<double> v, double p) {
    if (v.empty()) return 0;
    std::sort(v.begin(), v.end());
    size_t i = (size_t)(p * (double)(v.size() - 1) + 0.5);
    return v[std::min(i, v.size() - 1)];
}

// FFmpeg can print thousands of identical errors per second when a stream breaks; show only a few.
static void throttled_log(void* avcl, int level, const char* fmt, va_list vl) {
    if (level > AV_LOG_WARNING) return;
    static double windowStart = 0;
    static int printed = 0;
    static long suppressed = 0;
    double now = now_ms();
    if (now - windowStart > 1000.0) {
        if (suppressed > 0) { fprintf(stderr, "(%ld similar decoder messages hidden)\n", suppressed); suppressed = 0; }
        windowStart = now;
        printed = 0;
    }
    if (printed < 4) { printed++; av_log_default_callback(avcl, level, fmt, vl); }
    else suppressed++;
}

static void set_state(int s) {
    int old = g_state.exchange(s);
    if (old != s && g_onState) g_onState(s, g_w, g_h);
}

// ------------------------------------------------------------------ Direct3D setup
static void release_target() {
    g_stage.Reset();
    g_stageW = g_stageH = 0;
    g_outView.Reset();
    g_vp.Reset();
    g_vpe.Reset();
    g_views.clear();
    g_rtv.Reset();
    g_surf9.Reset();
    g_tex9.Reset();
    g_shared.Reset();
}

// A Direct3D 11 texture that Direct3D 9 (which WPF's D3DImage needs) can open through a shared handle.
static bool create_target(int w, int h) {
    release_target();
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = (UINT)w;
    td.Height = (UINT)h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    td.MiscFlags = D3D11_RESOURCE_MISC_SHARED;
    HRESULT hr = g_dev->CreateTexture2D(&td, nullptr, &g_shared);
    if (FAILED(hr)) return fail_hr("CreateTexture2D (shared picture)", hr);
    hr = g_dev->CreateRenderTargetView(g_shared.Get(), nullptr, &g_rtv);
    if (FAILED(hr)) return fail_hr("CreateRenderTargetView", hr);
    ComPtr<IDXGIResource> res;
    g_shared.As(&res);
    HANDLE handle = nullptr;
    hr = res->GetSharedHandle(&handle);
    if (FAILED(hr)) return fail_hr("GetSharedHandle", hr);
    hr = g_dev9->CreateTexture((UINT)w, (UINT)h, 1, D3DUSAGE_RENDERTARGET, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &g_tex9, &handle);
    if (FAILED(hr)) return fail_hr("Direct3D 9 CreateTexture (open the shared picture)", hr);
    hr = g_tex9->GetSurfaceLevel(0, &g_surf9);
    if (FAILED(hr)) return fail_hr("GetSurfaceLevel", hr);
    g_w = w;
    g_h = h;
    const FLOAT black[4] = {0, 0, 0, 1};
    g_ctx->ClearRenderTargetView(g_rtv.Get(), black);
    g_ctx->End(g_query.Get());
    g_ctx->Flush();
    while (g_ctx->GetData(g_query.Get(), nullptr, 0, 0) == S_FALSE) YieldProcessor();
    return true;
}

static bool create_d3d(int initialW, int initialH) {
    g_hwnd = CreateWindowExA(0, "STATIC", "hc", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, nullptr, nullptr);
    HRESULT hr = Direct3DCreate9Ex(D3D_SDK_VERSION, &g_d3d9);
    if (FAILED(hr)) return fail_hr("Direct3DCreate9Ex", hr);
    D3DPRESENT_PARAMETERS pp = {};
    pp.Windowed = TRUE;
    pp.SwapEffect = D3DSWAPEFFECT_DISCARD;
    pp.hDeviceWindow = g_hwnd;
    pp.BackBufferFormat = D3DFMT_UNKNOWN;
    pp.BackBufferWidth = 1;
    pp.BackBufferHeight = 1;
    pp.PresentationInterval = D3DPRESENT_INTERVAL_IMMEDIATE;
    hr = g_d3d9->CreateDeviceEx(D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, g_hwnd,
                                D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_MULTITHREADED | D3DCREATE_FPU_PRESERVE, &pp, nullptr, &g_dev9);
    if (FAILED(hr)) return fail_hr("Direct3D 9Ex CreateDeviceEx", hr);

    // Decode on the SAME GPU that draws the screen (matters on laptops with two GPUs).
    LUID luid = {};
    hr = g_d3d9->GetAdapterLUID(D3DADAPTER_DEFAULT, &luid);
    if (FAILED(hr)) return fail_hr("GetAdapterLUID", hr);
    ComPtr<IDXGIFactory1> fac;
    hr = CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)fac.GetAddressOf());
    if (FAILED(hr)) return fail_hr("CreateDXGIFactory1", hr);
    ComPtr<IDXGIAdapter1> pick;
    for (UINT i = 0;; ++i) {
        ComPtr<IDXGIAdapter1> a;
        if (fac->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 d;
        a->GetDesc1(&d);
        if (d.AdapterLuid.LowPart == luid.LowPart && d.AdapterLuid.HighPart == luid.HighPart) {
            pick = a;
            char name[256];
            WideCharToMultiByte(CP_UTF8, 0, d.Description, -1, name, sizeof(name), nullptr, nullptr);
            g_gpu = name;
            break;
        }
    }
    if (!pick) return fail("no GPU matches the one Windows draws the screen with");
    D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
    hr = D3D11CreateDevice(pick.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
                           D3D11_CREATE_DEVICE_VIDEO_SUPPORT | D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels, 2, D3D11_SDK_VERSION,
                           &g_dev, nullptr, &g_ctx);
    if (FAILED(hr)) return fail_hr("D3D11CreateDevice", hr);
    ComPtr<ID3D11Multithread> mt;
    if (SUCCEEDED(g_ctx.As(&mt))) mt->SetMultithreadProtected(TRUE);
    hr = g_dev.As(&g_vdev);
    if (FAILED(hr)) return fail_hr("this GPU has no video support (ID3D11VideoDevice)", hr);
    hr = g_ctx.As(&g_vctx);
    if (FAILED(hr)) return fail_hr("ID3D11VideoContext", hr);
    g_ctx.As(&g_vctx1);
    D3D11_QUERY_DESC qd = {D3D11_QUERY_EVENT, 0};
    hr = g_dev->CreateQuery(&qd, &g_query);
    if (FAILED(hr)) return fail_hr("CreateQuery", hr);

    g_hwdev = av_hwdevice_ctx_alloc(AV_HWDEVICE_TYPE_D3D11VA);
    if (!g_hwdev) return fail("av_hwdevice_ctx_alloc failed");
    AVHWDeviceContext* hd = (AVHWDeviceContext*)g_hwdev->data;
    AVD3D11VADeviceContext* d3 = (AVD3D11VADeviceContext*)hd->hwctx;
    d3->device = g_dev.Get();
    g_dev->AddRef();   // FFmpeg releases it when the hardware device is freed
    int r = av_hwdevice_ctx_init(g_hwdev);
    if (r < 0) return fail("av_hwdevice_ctx_init: " + av_err(r));

    std::lock_guard<std::mutex> lk(g_mx);
    return create_target(initialW, initialH);
}

static bool ensure_video_processor(int inW, int inH) {
    if (g_vp && g_vpInW == inW && g_vpInH == inH && g_vpOutW == g_w && g_vpOutH == g_h) return true;
    g_views.clear();
    g_outView.Reset();
    g_vp.Reset();
    g_vpe.Reset();
    D3D11_VIDEO_PROCESSOR_CONTENT_DESC cd = {};
    cd.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    cd.InputWidth = (UINT)inW;
    cd.InputHeight = (UINT)inH;
    cd.OutputWidth = (UINT)g_w;
    cd.OutputHeight = (UINT)g_h;
    cd.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
    HRESULT hr = g_vdev->CreateVideoProcessorEnumerator(&cd, &g_vpe);
    if (FAILED(hr)) return fail_hr("CreateVideoProcessorEnumerator", hr);
    hr = g_vdev->CreateVideoProcessor(g_vpe.Get(), 0, &g_vp);
    if (FAILED(hr)) return fail_hr("CreateVideoProcessor", hr);
    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC od = {};
    od.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    hr = g_vdev->CreateVideoProcessorOutputView(g_shared.Get(), g_vpe.Get(), &od, &g_outView);
    if (FAILED(hr)) return fail_hr("CreateVideoProcessorOutputView", hr);
    g_vctx->VideoProcessorSetStreamFrameFormat(g_vp.Get(), 0, D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
    g_vctx->VideoProcessorSetStreamAutoProcessingMode(g_vp.Get(), 0, FALSE);
    D3D11_VIDEO_COLOR bg = {};
    bg.RGBA.R = 0.f; bg.RGBA.G = 0.f; bg.RGBA.B = 0.f; bg.RGBA.A = 1.f;
    g_vctx->VideoProcessorSetOutputBackgroundColor(g_vp.Get(), FALSE, &bg);
    RECT full = {0, 0, g_w, g_h};
    g_vctx->VideoProcessorSetOutputTargetRect(g_vp.Get(), TRUE, &full);
    if (g_vctx1) {   // the phone's stream is full-range BT.709
        g_vctx1->VideoProcessorSetStreamColorSpace1(g_vp.Get(), 0, DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P709);
        g_vctx1->VideoProcessorSetOutputColorSpace1(g_vp.Get(), DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
    }
    g_vpInW = inW; g_vpInH = inH; g_vpOutW = g_w; g_vpOutH = g_h;
    return true;
}

// ------------------------------------------------------------------ decoder
static enum AVPixelFormat get_hw_format(AVCodecContext* c, const enum AVPixelFormat* fmts) {
    for (const enum AVPixelFormat* p = fmts; *p != AV_PIX_FMT_NONE; ++p) {
        if (*p != AV_PIX_FMT_D3D11) continue;
        AVBufferRef* frames = nullptr;
        int r = avcodec_get_hw_frames_parameters(c, c->hw_device_ctx, AV_PIX_FMT_D3D11, &frames);
        if (r < 0) { g_err = "avcodec_get_hw_frames_parameters: " + av_err(r); return AV_PIX_FMT_NONE; }
        AVHWFramesContext* fc = (AVHWFramesContext*)frames->data;
        AVD3D11VAFramesContext* d3 = (AVD3D11VAFramesContext*)fc->hwctx;
        d3->BindFlags |= D3D11_BIND_SHADER_RESOURCE;
        fc->initial_pool_size += 12;   // spare surfaces (pictures can be held for the lip-sync delay)
        r = av_hwframe_ctx_init(frames);
        if (r < 0) { g_err = "av_hwframe_ctx_init: " + av_err(r); av_buffer_unref(&frames); return AV_PIX_FMT_NONE; }
        av_buffer_unref(&c->hw_frames_ctx);
        c->hw_frames_ctx = frames;
        return AV_PIX_FMT_D3D11;
    }
    g_err = "This GPU/driver does not offer D3D11 hardware decoding for this stream.";
    return AV_PIX_FMT_NONE;
}

struct Decoder {
    AVCodecContext* ctx = nullptr;
    bool h265 = false;
};

static bool open_decoder(Decoder& d, bool h265) {
    if (d.ctx) avcodec_free_context(&d.ctx);
    const AVCodec* codec = avcodec_find_decoder(h265 ? AV_CODEC_ID_HEVC : AV_CODEC_ID_H264);
    if (!codec) return fail(std::string("FFmpeg has no ") + (h265 ? "HEVC" : "H.264") + " decoder");
    d.ctx = avcodec_alloc_context3(codec);
    d.ctx->hw_device_ctx = av_buffer_ref(g_hwdev);
    d.ctx->get_format = get_hw_format;
    d.ctx->flags |= AV_CODEC_FLAG_LOW_DELAY;
    d.ctx->thread_count = 1;
    int r = avcodec_open2(d.ctx, codec, nullptr);
    if (r < 0) return fail("avcodec_open2: " + av_err(r));
    d.h265 = h265;
    g_views.clear();
    g_lastFramesCtx = nullptr;
    g_codecH265 = h265 ? 1 : 0;
    return true;
}

// ------------------------------------------------------------------ picture to the recorder
static void feed_recorder(double t_ms) {
    if (!g_stage || g_stageW != g_w || g_stageH != g_h) {
        D3D11_TEXTURE2D_DESC d;
        g_shared->GetDesc(&d);
        d.Usage = D3D11_USAGE_STAGING;
        d.BindFlags = 0;
        d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        d.MiscFlags = 0;
        g_stage.Reset();
        if (FAILED(g_dev->CreateTexture2D(&d, nullptr, &g_stage))) return;
        g_stageW = g_w;
        g_stageH = g_h;
    }
    g_ctx->CopyResource(g_stage.Get(), g_shared.Get());
    D3D11_MAPPED_SUBRESOURCE m = {};
    if (FAILED(g_ctx->Map(g_stage.Get(), 0, D3D11_MAP_READ, 0, &m))) return;
    g_rec->offer_video((const uint8_t*)m.pData, g_w, g_h, (int)m.RowPitch, t_ms);
    g_ctx->Unmap(g_stage.Get(), 0);
}

// ------------------------------------------------------------------ one picture to the shared surface
static bool present_frame(AVFrame* f, double recvMs, int64_t receiptNs) {
    if (f->format != AV_PIX_FMT_D3D11) return fail("decoded picture is not a GPU picture");
    void* fctx = f->hw_frames_ctx ? (void*)f->hw_frames_ctx->data : nullptr;
    if (fctx != g_lastFramesCtx) { g_views.clear(); g_lastFramesCtx = fctx; }

    bool sizeChanged = (f->width != g_w || f->height != g_h);
    if (sizeChanged) {
        std::lock_guard<std::mutex> lk(g_mx);
        if (!create_target(f->width, f->height)) return false;
    }
    if (!ensure_video_processor(f->width, f->height)) return false;

    ID3D11Texture2D* tex = (ID3D11Texture2D*)f->data[0];
    UINT slice = (UINT)(intptr_t)f->data[1];
    auto key = std::make_pair(tex, slice);
    auto it = g_views.find(key);
    if (it == g_views.end()) {
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC id = {};
        id.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        id.Texture2D.MipSlice = 0;
        id.Texture2D.ArraySlice = slice;
        ComPtr<ID3D11VideoProcessorInputView> view;
        HRESULT hr = g_vdev->CreateVideoProcessorInputView(tex, g_vpe.Get(), &id, &view);
        if (FAILED(hr)) return fail_hr("CreateVideoProcessorInputView", hr);
        it = g_views.emplace(key, view).first;
    }
    RECT src = {0, 0, f->width, f->height};   // the cropped picture, not the padded decoder surface
    RECT dst = {0, 0, g_w, g_h};
    g_vctx->VideoProcessorSetStreamSourceRect(g_vp.Get(), 0, TRUE, &src);
    g_vctx->VideoProcessorSetStreamDestRect(g_vp.Get(), 0, TRUE, &dst);
    D3D11_VIDEO_PROCESSOR_STREAM vs = {};
    vs.Enable = TRUE;
    vs.pInputSurface = it->second.Get();
    HRESULT hr = g_vctx->VideoProcessorBlt(g_vp.Get(), g_outView.Get(), 0, 1, &vs);
    if (FAILED(hr)) return fail_hr("VideoProcessorBlt", hr);
    g_ctx->End(g_query.Get());
    g_ctx->Flush();   // finish the GPU work before WPF reads the shared surface
    while (g_ctx->GetData(g_query.Get(), nullptr, 0, 0) == S_FALSE) YieldProcessor();

    if (g_rec->wants_video() && g_rec->queued() < 2) feed_recorder(recvMs);   // recorded on the time the picture ARRIVED, like the sound

    double done = now_ms();
    {
        std::lock_guard<std::mutex> lk(g_mx);
        g_viewerMs.push_back(done - recvMs);
        if (g_viewerMs.size() > 600) g_viewerMs.pop_front();
        if (receiptNs != 0) {
            g_receiptMs.push_back((double)receiptNs / 1e6 + 75.0);   // +75 ms: the phone stamps frames ahead of time
            if (g_receiptMs.size() > 600) g_receiptMs.pop_front();
        }
        g_shownAt.push_back(done);
        while (!g_shownAt.empty() && done - g_shownAt.front() > 1000.0) g_shownAt.pop_front();
        g_shown++;
        char sz[32];
        snprintf(sz, sizeof(sz), "%dx%d", g_w, g_h);
        if (std::find(g_sizes.begin(), g_sizes.end(), sz) == g_sizes.end()) g_sizes.push_back(sz);
    }
    if (sizeChanged && g_onSize) g_onSize(g_w, g_h);
    if (g_onFrame) g_onFrame();
    return true;
}

// ------------------------------------------------------------------ the worker thread
static void worker() {
    LiveReceiver rx;
    if (!rx.start((uint16_t)g_cfg.port)) {
        fail("cannot listen on 127.0.0.1:" + std::to_string(g_cfg.port) + " (is another HopCast already running?)");
        set_state(HC_ERROR);
        return;
    }
    if (g_cfg.audio) g_sound.start(&g_ring, 20, g_cfg.audio_prebuffer_ms);

    Decoder dec;
    AudioDecoder adec;
    int audioFailedType = -1;
    std::vector<int16_t> pcm;
    AVPacket* pkt = av_packet_alloc();
    AVFrame* frame = av_frame_alloc();
    struct Held { AVFrame* f; double dueMs, recvMs; int64_t receiptNs; };
    std::deque<Held> held;
    bool lastConn = false;
    int noFrameStreak = 0;
    double lastShownMs = 0;
    uint64_t lastPackets = 0;

    while (!g_quit) {
        int waitMs = 4;
        if (!held.empty()) waitMs = (int)std::max(0.0, std::min(4.0, held.front().dueMs - now_ms()));
        std::vector<LivePacket> batch;
        rx.pop_all(batch, waitMs);
        g_rec->tick(now_ms());   // keeps a recording's timeline running while the screen is static

        bool conn = rx.connected();
        if (conn != lastConn) {
            lastConn = conn;
            set_state(conn ? HC_CONNECTED : HC_WAITING);
        }
        if (rx.take_new_session()) {
            if (dec.ctx) avcodec_flush_buffers(dec.ctx);
            for (Held& h : held) av_frame_free(&h.f);
            held.clear();
            g_ring.clear();
            noFrameStreak = 0;
            std::lock_guard<std::mutex> lk(g_mx);
            g_sessions++;
        }

        for (LivePacket& lp : batch) {
            switch (lp.kind) {
                case VOUT_KIND_VIDEO: {
                    if (!dec.ctx || dec.h265 != lp.h265) {
                        if (!open_decoder(dec, lp.h265)) { set_state(HC_ERROR); g_quit = true; break; }
                    }
                    if (av_new_packet(pkt, (int)lp.data.size()) < 0) break;
                    memcpy(pkt->data, lp.data.data(), lp.data.size());
                    int r = avcodec_send_packet(dec.ctx, pkt);
                    av_packet_unref(pkt);
                    if (r < 0) break;
                    bool got = false;
                    while (avcodec_receive_frame(dec.ctx, frame) == 0) {
                        got = true;
                        { std::lock_guard<std::mutex> lk(g_mx); g_decoded++; }
                        Held h;
                        h.f = av_frame_alloc();
                        av_frame_move_ref(h.f, frame);
                        h.recvMs = lp.t_recv_ms;
                        h.dueMs = lp.t_recv_ms + g_videoDelayMs;
                        h.receiptNs = lp.receipt_ns;
                        held.push_back(h);
                        if (held.size() > 10) {   // replay bursts
                            av_frame_free(&held.front().f);
                            held.pop_front();
                            std::lock_guard<std::mutex> lk(g_mx);
                            g_skipped++;
                        }
                    }
                    if (got) noFrameStreak = 0; else ++noFrameStreak;
                    break;
                }
                case VOUT_KIND_AUDIO_START:
                    if (g_audioOn) { g_ring.clear(); if (adec.is_open() && adec.type() == lp.codec) adec.flush(); }
                    break;
                case VOUT_KIND_AUDIO: {
                    bool play = g_audioOn && g_cfg.audio;
                    bool rec = g_rec->wants_audio();
                    if (!play && !rec) break;
                    { std::lock_guard<std::mutex> lk(g_mx); g_audioFrames++; }
                    if (!adec.is_open() || adec.type() != lp.codec) {
                        if ((int)lp.codec == audioFailedType) break;
                        if (!adec.open(lp.codec)) { audioFailedType = lp.codec; break; }
                    }
                    pcm.clear();
                    int n = adec.decode(lp.data.data(), (int)lp.data.size(), pcm);
                    if (n > 0 && rec) g_rec->offer_audio(pcm.data(), n, lp.t_recv_ms);   // recordings keep the original volume
                    if (n > 0 && play) {
                        int vol = g_userVol;
                        if (vol < 100) {   // a gentle curve: the slider feels even from quiet to loud
                            int mul = vol * vol;
                            size_t cnt = (size_t)n * 2;
                            for (size_t i = 0; i < cnt; ++i) pcm[i] = (int16_t)(((int)pcm[i] * mul) / 10000);
                        }
                        g_ring.push(pcm.data(), (size_t)n);
                    }
                    if (play && g_ring.size() > 8820) { g_ring.trim_to_latest(3528); g_audioTrims++; }   // never lag more than ~200 ms
                    break;
                }
                case VOUT_KIND_AUDIO_FLUSH:
                    g_ring.clear();
                    adec.flush();
                    break;
                case VOUT_KIND_VOLUME:
                    if (lp.data.size() >= 4 && g_cfg.audio) {
                        uint32_t bits = vout_get32(lp.data.data());
                        float db;
                        memcpy(&db, &bits, 4);
                        float g = 1.0f;
                        if (g_phoneVol) g = (db <= -30.0f) ? 0.0f : std::pow(10.0f, db / 20.0f);
                        g_sound.set_gain(g);
                    }
                    break;
                default: break;
            }
        }

        // show the newest picture that is due; older due pictures are skipped
        double now = now_ms();
        bool have = false;
        Held pick = {};
        while (!held.empty() && held.front().dueMs <= now) {
            if (have) { av_frame_free(&pick.f); std::lock_guard<std::mutex> lk(g_mx); g_skipped++; }
            pick = held.front();
            held.pop_front();
            have = true;
        }
        if (have) {
            bool ok = present_frame(pick.f, pick.recvMs, pick.receiptNs);
            av_frame_free(&pick.f);
            if (ok) {
                lastShownMs = now_ms();
                if (g_state != HC_STREAMING) set_state(HC_STREAMING);
            } else {
                set_state(HC_ERROR);
                g_quit = true;
            }
        }

        // stalled: packets keep arriving but no picture has come out for a while
        uint64_t pk = rx.packets();
        if (g_state == HC_STREAMING && lastConn && now_ms() - lastShownMs > 1500.0 && pk > lastPackets && noFrameStreak >= 45)
            set_state(HC_STALLED);
        if (pk != lastPackets) {
            std::lock_guard<std::mutex> lk(g_mx);
            g_packets = (long long)pk;
            g_maxQueue = rx.max_queue();
            lastPackets = pk;
        }
    }

    for (Held& h : held) av_frame_free(&h.f);
    g_sound.stop();
    rx.stop();
    av_frame_free(&frame);
    av_packet_free(&pkt);
    if (dec.ctx) avcodec_free_context(&dec.ctx);
}

// ------------------------------------------------------------------ public API
HC_API int hc_start(const hc_config* cfg, hc_state_fn onState, hc_size_fn onSize, hc_frame_fn onFrame) {
    if (g_started) return 1;
    g_err.clear();
    g_cfg = *cfg;
    g_onState = onState;
    g_onSize = onSize;
    g_onFrame = onFrame;
    g_videoDelayMs = std::max(0, std::min(150, cfg->video_delay_ms));
    g_audioOn = cfg->audio != 0;
    g_phoneVol = cfg->phone_volume != 0;
    g_quit = false;
    g_state = HC_WAITING;
    av_log_set_callback(throttled_log);
    timeBeginPeriod(1);
    if (!create_d3d(996, 2160)) return 0;
    g_thread = std::thread(worker);
    g_started = true;
    return 1;
}

HC_API void hc_stop() {
    if (!g_started) return;
    g_quit = true;
    if (g_thread.joinable()) g_thread.join();
    g_rec->shutdown();   // finishes a recording in progress
    std::lock_guard<std::mutex> lk(g_mx);
    release_target();
    g_query.Reset(); g_vctx1.Reset(); g_vctx.Reset(); g_vdev.Reset(); g_ctx.Reset(); g_dev.Reset();
    if (g_hwdev) av_buffer_unref(&g_hwdev);
    g_dev9.Reset(); g_d3d9.Reset();
    if (g_hwnd) { DestroyWindow(g_hwnd); g_hwnd = nullptr; }
    timeEndPeriod(1);
    g_started = false;
}

HC_API void* hc_surface() { std::lock_guard<std::mutex> lk(g_mx); return g_surf9.Get(); }
HC_API int hc_surface_w() { return g_w; }
HC_API int hc_surface_h() { return g_h; }
HC_API void hc_set_video_delay(int ms) { g_videoDelayMs = std::max(0, std::min(150, ms)); }
HC_API void hc_set_audio(int on) { g_audioOn = on != 0; if (!on) g_ring.clear(); }
HC_API void hc_set_phone_volume(int on) { g_phoneVol = on != 0; }

HC_API void hc_get_stats(hc_stats* out) {
    std::lock_guard<std::mutex> lk(g_mx);
    memset(out, 0, sizeof(*out));
    out->state = g_state;
    out->width = g_w;
    out->height = g_h;
    out->codec_h265 = g_codecH265;
    out->connected = (g_state == HC_CONNECTED || g_state == HC_STREAMING || g_state == HC_STALLED) ? 1 : 0;
    out->fps = (double)g_shownAt.size();
    if (!g_viewerMs.empty()) { double s = 0; for (double v : g_viewerMs) s += v; out->viewer_ms = s / (double)g_viewerMs.size(); }
    std::vector<double> r(g_receiptMs.begin(), g_receiptMs.end());
    out->arrival_median_ms = percentile(r, 0.5);
    out->arrival_p95_ms = percentile(r, 0.95);
    out->packets = g_packets - g_packetsBase;
    out->decoded = g_decoded;
    out->shown = g_shown;
    out->skipped = g_skipped;
    out->audio_frames = g_audioFrames;
    out->audio_underruns = (long long)g_sound.underruns() - g_underrunBase;
    out->sound_peak_ms = (double)g_ring.max_fill() * 1000.0 / 44100.0;
}

HC_API const char* hc_summary() {
    std::lock_guard<std::mutex> lk(g_mx);
    std::vector<double> viewer(g_viewerMs.begin(), g_viewerMs.end()), rec(g_receiptMs.begin(), g_receiptMs.end());
    char buf[1400];
    std::string sizes;
    for (auto& s : g_sizes) sizes += (sizes.empty() ? "" : ", ") + s;
    snprintf(buf, sizeof(buf),
             "Packets %lld, pictures decoded %lld, shown %lld, skipped %lld, phone connections %llu, largest backlog %zu packets\n"
             "Stream sizes seen: %s\n"
             "Audio: %lld frames, sound-device underruns %llu, sound buffer peak %.0f ms, resyncs %llu\n"
             "Our code (received -> picture ready): median %.1f ms, p95 %.1f ms\n"
             "Phone -> UxPlay (assumes +75 ms stamp offset): median %.1f ms, p95 %.1f ms\n"
             "Note: these numbers start at the phone's own timestamp and exclude WPF's display step.\n",
             g_packets - g_packetsBase, g_decoded, g_shown, g_skipped, (unsigned long long)g_sessions, g_maxQueue,
             sizes.c_str(), g_audioFrames, (unsigned long long)((long long)g_sound.underruns() - g_underrunBase), (double)g_ring.max_fill() * 1000.0 / 44100.0,
             (unsigned long long)g_audioTrims, percentile(viewer, 0.5), percentile(viewer, 0.95), percentile(rec, 0.5), percentile(rec, 0.95));
    g_summary = buf;
    return g_summary.c_str();
}

HC_API const char* hc_last_error() { return g_err.c_str(); }
HC_API const char* hc_gpu_name() { return g_gpu.c_str(); }

// ------------------------------------------------------------------ screenshot
// Copies the current picture (BGRA, top row first) into dst. Returns the bytes needed; copies only if dst is big enough.
HC_API int hc_capture(unsigned char* dst, int capacity, int* w, int* h) {
    std::lock_guard<std::mutex> lk(g_mx);
    if (!g_shared || !g_dev) return 0;
    D3D11_TEXTURE2D_DESC d;
    g_shared->GetDesc(&d);
    int need = (int)(d.Width * d.Height * 4);
    *w = (int)d.Width;
    *h = (int)d.Height;
    if (!dst || capacity < need) return need;
    D3D11_TEXTURE2D_DESC sd = d;
    sd.Usage = D3D11_USAGE_STAGING;
    sd.BindFlags = 0;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    sd.MiscFlags = 0;
    ComPtr<ID3D11Texture2D> st;
    if (FAILED(g_dev->CreateTexture2D(&sd, nullptr, &st))) return 0;
    g_ctx->CopyResource(st.Get(), g_shared.Get());
    D3D11_MAPPED_SUBRESOURCE m = {};
    if (FAILED(g_ctx->Map(st.Get(), 0, D3D11_MAP_READ, 0, &m))) return 0;
    for (UINT y = 0; y < d.Height; ++y)
        memcpy(dst + (size_t)y * d.Width * 4, (const unsigned char*)m.pData + (size_t)y * m.RowPitch, (size_t)d.Width * 4);
    g_ctx->Unmap(st.Get(), 0);
    return need;
}

// ------------------------------------------------------------------ sound output devices
struct AudioDev { std::wstring id; std::string name; };
static std::vector<AudioDev> g_devs;

static void refresh_devices() {
    g_devs.clear();
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);   // harmless if the thread already has COM
    ComPtr<IMMDeviceEnumerator> en;
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator), (void**)en.GetAddressOf()))) return;
    ComPtr<IMMDeviceCollection> coll;
    if (FAILED(en->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &coll))) return;
    UINT n = 0;
    coll->GetCount(&n);
    for (UINT i = 0; i < n; ++i) {
        ComPtr<IMMDevice> dev;
        if (FAILED(coll->Item(i, &dev))) continue;
        LPWSTR wid = nullptr;
        if (FAILED(dev->GetId(&wid)) || !wid) continue;
        AudioDev a;
        a.id = wid;
        CoTaskMemFree(wid);
        ComPtr<IPropertyStore> ps;
        if (SUCCEEDED(dev->OpenPropertyStore(STGM_READ, &ps))) {
            PROPVARIANT v;
            PropVariantInit(&v);
            if (SUCCEEDED(ps->GetValue(PKEY_Device_FriendlyName, &v)) && v.vt == VT_LPWSTR && v.pwszVal) {
                char name[512];
                WideCharToMultiByte(CP_UTF8, 0, v.pwszVal, -1, name, sizeof(name), nullptr, nullptr);
                a.name = name;
            }
            PropVariantClear(&v);
        }
        if (a.name.empty()) a.name = "Sound device " + std::to_string(i + 1);
        g_devs.push_back(a);
    }
}

HC_API int hc_audio_device_count() { refresh_devices(); return (int)g_devs.size(); }
HC_API const char* hc_audio_device_name(int i) { return (i >= 0 && i < (int)g_devs.size()) ? g_devs[(size_t)i].name.c_str() : ""; }
HC_API const wchar_t* hc_audio_device_id(int i) { return (i >= 0 && i < (int)g_devs.size()) ? g_devs[(size_t)i].id.c_str() : L""; }
HC_API void hc_set_audio_device(const wchar_t* id) { g_sound.set_device(id ? std::wstring(id) : std::wstring()); }

// ------------------------------------------------------------------ Record and Save Clip
static std::string to_utf8(const wchar_t* w) {
    if (!w) return "";
    int n = WideCharToMultiByte(CP_UTF8, 0, w, -1, nullptr, 0, nullptr, nullptr);
    if (n <= 1) return "";
    std::string s((size_t)n - 1, '\0');
    WideCharToMultiByte(CP_UTF8, 0, w, -1, &s[0], n, nullptr, nullptr);
    return s;
}

// Keeps the last 'seconds' of what you see in memory for Save Clip (0 = off).
HC_API void hc_rec_buffer(int seconds) { g_rec->set_buffer_seconds(seconds); }
HC_API int hc_rec_start(const wchar_t* path) { return g_rec->start_recording(to_utf8(path)) ? 1 : 0; }
HC_API double hc_rec_stop() { return g_rec->stop_recording(); }
HC_API int hc_rec_active() { return g_rec->is_recording() ? 1 : 0; }
HC_API double hc_rec_seconds() { return g_rec->recording_seconds(); }
HC_API double hc_clip_save(const wchar_t* path, int seconds) { return g_rec->save_clip(to_utf8(path), seconds); }
HC_API const char* hc_rec_encoder() { static std::string s; s = g_rec->encoder_name(); return s.c_str(); }
HC_API const char* hc_rec_error() { static std::string s; s = g_rec->last_error(); return s.c_str(); }
HC_API const char* hc_rec_info() { static std::string s; s = g_rec->last_info(); return s.c_str(); }
HC_API void hc_rec_set_log(const wchar_t* path) { g_rec->set_log_file(to_utf8(path)); }
HC_API void hc_rec_force_software(int on) { g_rec->set_force_software(on != 0); }

// ------------------------------------------------------------------ HopCast's own volume, and per-session reports
HC_API void hc_set_volume(int percent) { g_userVol = std::max(0, std::min(100, percent)); }

// Call when a new session starts: the numbers (and the summary) then describe just that session.
HC_API void hc_reset_stats() {
    std::lock_guard<std::mutex> lk(g_mx);
    g_viewerMs.clear();
    g_receiptMs.clear();
    g_shownAt.clear();
    g_sizes.clear();
    g_decoded = g_shown = g_skipped = g_audioFrames = 0;
    g_packetsBase = g_packets;
    g_underrunBase = (long long)g_sound.underruns();
    g_audioTrims = 0;
    g_sessions = 0;
}
