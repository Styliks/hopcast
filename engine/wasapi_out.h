// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
// wasapi_out.h - plays the PcmRing through the default Windows sound device (WASAPI shared mode).
// Input format: 16-bit stereo 44.1 kHz. Windows converts to the device's own format.
#ifndef WASAPI_OUT_H
#define WASAPI_OUT_H

#include <windows.h>
#include <mmsystem.h>
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <wrl/client.h>

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "live_audio.h"

using Microsoft::WRL::ComPtr;

class WasapiOut {
public:
    ~WasapiOut() { stop(); }

    // targetMs: how much audio to keep queued inside Windows' buffer (lower = less delay, less safety).
    // prebufferMs: how much to collect before (re)starting playback.
    void start(PcmRing* ring, int targetMs, int prebufferMs) {
        ring_ = ring;
        targetFrames_ = (UINT32)(44100 * targetMs / 1000);
        prebufferFrames_ = (size_t)(44100 * prebufferMs / 1000);
        stop_ = false;
        th_ = std::thread([this] { run(); });
    }
    void stop() {
        stop_ = true;
        if (th_.joinable()) th_.join();
    }
    void set_gain(float g) { gain_ = g; }
    // Empty id = the Windows default device. Takes effect within a fraction of a second, even while playing.
    void set_device(const std::wstring& id) {
        { std::lock_guard<std::mutex> lk(devMx_); deviceId_ = id; }
        reopen_ = true;
    }
    uint64_t underruns() const { return underruns_; }
    uint64_t device_opens() const { return opens_; }

private:
    void run() {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        timeBeginPeriod(1);
        while (!stop_) {
            ComPtr<IAudioClient> client;
            ComPtr<IAudioRenderClient> render;
            UINT32 bufFrames = 0;
            if (!open_device(client, render, bufFrames)) { Sleep(500); continue; }
            opens_++;
            play(client.Get(), render.Get(), bufFrames);
            client->Stop();
        }
        timeEndPeriod(1);
        CoUninitialize();
    }

    bool open_device(ComPtr<IAudioClient>& client, ComPtr<IAudioRenderClient>& render, UINT32& bufFrames) {
        ComPtr<IMMDeviceEnumerator> en;
        if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, __uuidof(IMMDeviceEnumerator),
                                    (void**)en.GetAddressOf()))) return false;
        ComPtr<IMMDevice> dev;
        std::wstring want;
        { std::lock_guard<std::mutex> lk(devMx_); want = deviceId_; }
        if (!want.empty() && FAILED(en->GetDevice(want.c_str(), &dev))) dev.Reset();   // chosen device gone: use the default
        if (!dev && FAILED(en->GetDefaultAudioEndpoint(eRender, eMultimedia, &dev))) { fprintf(stderr, "audio: no sound output device found\n"); return false; }
        if (FAILED(dev->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void**)client.GetAddressOf()))) return false;
        WAVEFORMATEX wf = {};
        wf.wFormatTag = WAVE_FORMAT_PCM;
        wf.nChannels = 2;
        wf.nSamplesPerSec = 44100;
        wf.wBitsPerSample = 16;
        wf.nBlockAlign = 4;
        wf.nAvgBytesPerSec = 44100 * 4;
        HRESULT hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED,
                                        AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                                        500000 /* 50 ms in 100 ns units */, 0, &wf, nullptr);
        if (FAILED(hr)) { fprintf(stderr, "audio: cannot start sound output (0x%08lX)\n", (unsigned long)hr); return false; }
        if (FAILED(client->GetBufferSize(&bufFrames))) return false;
        if (FAILED(client->GetService(__uuidof(IAudioRenderClient), (void**)render.GetAddressOf()))) return false;
        if (FAILED(client->Start())) return false;
        return true;
    }

    void play(IAudioClient* client, IAudioRenderClient* render, UINT32 bufFrames) {
        std::vector<int16_t> tmp(bufFrames * 2);
        bool primed = false;
        while (!stop_) {
            if (reopen_.exchange(false)) return;                   // another output device was chosen: reopen
            UINT32 pad = 0;
            if (FAILED(client->GetCurrentPadding(&pad))) return;   // device went away: reopen
            if (!primed) {
                if (ring_->size() < prebufferFrames_) { Sleep(2); continue; }
                primed = true;
            }
            UINT32 want = pad < targetFrames_ ? targetFrames_ - pad : 0;
            want = std::min<UINT32>(want, bufFrames - pad);
            if (want == 0) { Sleep(2); continue; }
            size_t got = ring_->pull(tmp.data(), want);
            if (got == 0) {
                if (pad == 0) { underruns_++; primed = false; }   // ran dry: collect a new cushion first
                Sleep(2);
                continue;
            }
            float g = gain_;
            BYTE* dst = nullptr;
            if (FAILED(render->GetBuffer((UINT32)got, &dst))) return;
            int16_t* out = (int16_t*)dst;
            for (size_t i = 0; i < got * 2; ++i) {
                int v = (int)((float)tmp[i] * g);
                out[i] = (int16_t)(v > 32767 ? 32767 : (v < -32768 ? -32768 : v));
            }
            render->ReleaseBuffer((UINT32)got, 0);
            Sleep(2);
        }
    }

    PcmRing* ring_ = nullptr;
    UINT32 targetFrames_ = 882;
    size_t prebufferFrames_ = 1764;
    std::thread th_;
    std::atomic<bool> stop_{false}, reopen_{false};
    std::mutex devMx_;
    std::wstring deviceId_;
    std::atomic<float> gain_{1.0f};
    std::atomic<uint64_t> underruns_{0}, opens_{0};
};

#endif
