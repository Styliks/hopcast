// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
// live_audio.h - audio side of the viewer (portable part): decoder + PCM ring buffer.
// The phone's audio arrives as AAC-ELD (ct 8), AAC-LC (ct 4) or ALAC (ct 2) frames; we decode to
// 16-bit stereo 44.1 kHz and hand the samples to the sound card (wasapi_out.h on Windows).
#ifndef LIVE_AUDIO_H
#define LIVE_AUDIO_H

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <vector>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavutil/channel_layout.h>
#include <libavutil/opt.h>
#include <libswresample/swresample.h>
}

// Thread-safe ring of interleaved 16-bit stereo frames.
class PcmRing {
public:
    explicit PcmRing(size_t capacityFrames = 44100) : buf_(capacityFrames * 2), cap_(capacityFrames) {}

    void push(const int16_t* frames, size_t n) {
        std::lock_guard<std::mutex> lk(m_);
        for (size_t i = 0; i < n; ++i) {
            if (count_ == cap_) { head_ = (head_ + 1) % cap_; count_--; overflow_++; }   // drop the oldest
            size_t pos = (head_ + count_) % cap_;
            buf_[pos * 2] = frames[i * 2];
            buf_[pos * 2 + 1] = frames[i * 2 + 1];
            count_++;
        }
        if (count_ > maxFill_) maxFill_ = count_;
    }
    size_t pull(int16_t* out, size_t n) {
        std::lock_guard<std::mutex> lk(m_);
        size_t k = std::min(n, count_);
        for (size_t i = 0; i < k; ++i) {
            out[i * 2] = buf_[head_ * 2];
            out[i * 2 + 1] = buf_[head_ * 2 + 1];
            head_ = (head_ + 1) % cap_;
        }
        count_ -= k;
        return k;
    }
    size_t size() { std::lock_guard<std::mutex> lk(m_); return count_; }
    // Keep only the newest 'keep' frames (used to resync after a stall so sound never lags far behind).
    void trim_to_latest(size_t keep) {
        std::lock_guard<std::mutex> lk(m_);
        if (count_ > keep) { size_t drop = count_ - keep; head_ = (head_ + drop) % cap_; count_ -= drop; trimmed_ += drop; }
    }
    uint64_t trimmed() { std::lock_guard<std::mutex> lk(m_); return trimmed_; }
    void clear() { std::lock_guard<std::mutex> lk(m_); head_ = 0; count_ = 0; }
    size_t max_fill() { std::lock_guard<std::mutex> lk(m_); return maxFill_; }
    uint64_t overflows() { std::lock_guard<std::mutex> lk(m_); return overflow_; }

private:
    std::vector<int16_t> buf_;
    size_t cap_, head_ = 0, count_ = 0, maxFill_ = 0;
    uint64_t overflow_ = 0, trimmed_ = 0;
    std::mutex m_;
};

class AudioDecoder {
public:
    ~AudioDecoder() { close(); }

    // ct: AirPlay compression type. 'cookie' overrides the built-in decoder configuration (tests only).
    bool open(int ct, const std::vector<uint8_t>* cookie = nullptr) {
        close();
        static const uint8_t eld[] = {0xf8, 0xe8, 0x50, 0x00};     // AAC-ELD 44.1 kHz stereo (same as UxPlay's)
        static const uint8_t lc[] = {0x12, 0x10};                   // AAC-LC 44.1 kHz stereo
        static const uint8_t alac[] = {                              // ALAC magic cookie 44100/16/2, 352 samples
            0x00,0x00,0x00,0x24, 0x61,0x6c,0x61,0x63, 0x00,0x00,0x00,0x00, 0x00,0x00,0x01,0x60, 0x00,0x10,0x28,0x0a,
            0x0e,0x02,0x00,0xff, 0x00,0x00,0x00,0x00, 0x00,0x00,0x00,0x00, 0x00,0x00,0xac,0x44};
        AVCodecID id;
        std::vector<uint8_t> extra;
        switch (ct) {
            case 8: id = AV_CODEC_ID_AAC; extra.assign(eld, eld + sizeof(eld)); break;
            case 4: id = AV_CODEC_ID_AAC; extra.assign(lc, lc + sizeof(lc)); break;
            case 2: id = AV_CODEC_ID_ALAC; extra.assign(alac, alac + sizeof(alac)); break;
            default: fprintf(stderr, "audio: unknown AirPlay audio type %d\n", ct); return false;
        }
        if (cookie) extra = *cookie;
        const AVCodec* codec = avcodec_find_decoder(id);
        if (!codec) { fprintf(stderr, "audio: FFmpeg has no decoder for type %d\n", ct); return false; }
        ctx_ = avcodec_alloc_context3(codec);
        ctx_->extradata = (uint8_t*)av_mallocz(extra.size() + AV_INPUT_BUFFER_PADDING_SIZE);
        memcpy(ctx_->extradata, extra.data(), extra.size());
        ctx_->extradata_size = (int)extra.size();
        ctx_->sample_rate = 44100;
        av_channel_layout_default(&ctx_->ch_layout, 2);
        if (avcodec_open2(ctx_, codec, nullptr) < 0) { fprintf(stderr, "audio: cannot open decoder for type %d\n", ct); close(); return false; }
        pkt_ = av_packet_alloc();
        frame_ = av_frame_alloc();
        ct_ = ct;
        return true;
    }

    void close() {
        if (swr_) swr_free(&swr_);
        if (frame_) av_frame_free(&frame_);
        if (pkt_) av_packet_free(&pkt_);
        if (ctx_) avcodec_free_context(&ctx_);
        ct_ = -1;
    }

    int type() const { return ct_; }
    bool is_open() const { return ctx_ != nullptr; }
    void flush() { if (ctx_) avcodec_flush_buffers(ctx_); }

    // Decode one frame; appends interleaved S16 stereo samples to 'out' (as frames, 2 values each).
    // Returns the number of sample frames appended, or -1 on error.
    int decode(const uint8_t* data, int len, std::vector<int16_t>& out) {
        if (!ctx_ || len <= 0) return -1;
        if (av_new_packet(pkt_, len) < 0) return -1;
        memcpy(pkt_->data, data, (size_t)len);
        int r = avcodec_send_packet(ctx_, pkt_);
        av_packet_unref(pkt_);
        if (r < 0) return -1;
        int total = 0;
        while (avcodec_receive_frame(ctx_, frame_) == 0) {
            if (!swr_) {
                AVChannelLayout stereo;
                av_channel_layout_default(&stereo, 2);
                if (swr_alloc_set_opts2(&swr_, &stereo, AV_SAMPLE_FMT_S16, 44100, &frame_->ch_layout,
                                        (AVSampleFormat)frame_->format, frame_->sample_rate, 0, nullptr) < 0 ||
                    swr_init(swr_) < 0) { av_frame_unref(frame_); return -1; }
            }
            int n = frame_->nb_samples;
            size_t base = out.size();
            out.resize(base + (size_t)n * 2);
            uint8_t* dst[1] = {(uint8_t*)(out.data() + base)};
            int got = swr_convert(swr_, dst, n, (const uint8_t**)frame_->extended_data, n);
            if (got < 0) { out.resize(base); av_frame_unref(frame_); return -1; }
            out.resize(base + (size_t)got * 2);
            total += got;
            av_frame_unref(frame_);
        }
        return total;
    }

private:
    AVCodecContext* ctx_ = nullptr;
    AVPacket* pkt_ = nullptr;
    AVFrame* frame_ = nullptr;
    SwrContext* swr_ = nullptr;
    int ct_ = -1;
};

#endif
