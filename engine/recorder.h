// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
// recorder.h - Record and Save Clip for HopCast. Portable (FFmpeg only), so it is tested on Linux too.
//
//   picture (BGRA) + sound (16-bit stereo 44.1 kHz) --> H.264 (GPU encoder if available) + AAC --> MP4
//
// Two uses of one encoder:
//   * Record:     start_recording(path) ... stop_recording()   -> a file that grows live (fragmented MP4)
//   * Save Clip:  set_buffer_seconds(N) keeps the last N seconds of ENCODED data in memory;
//                 save_clip(path, N) writes them out at any moment.
// The phone almost never sends keyframes, so we cannot copy its stream; we encode what we show instead.
#pragma once
#include <algorithm>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <cstdarg>
#include <cstring>
#include <ctime>
#include <deque>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/audio_fifo.h>
#include <libavutil/channel_layout.h>
#include <libavutil/imgutils.h>
#include <libavutil/opt.h>
#include <libswresample/swresample.h>
#include <libswscale/swscale.h>
}

class Recorder {
public:
    ~Recorder() { shutdown(); }

    // ---- control (any thread) ----
    void set_buffer_seconds(int s) {
        std::lock_guard<std::mutex> lk(sm_);
        buffer_s_ = std::max(0, std::min(120, s));
        if (buffer_s_ == 0) { vring_.clear(); aring_.clear(); }
    }
    bool wants_video() const { return buffer_s_ > 0 || rec_state_ != 0 || rec_req_start_; }
    bool wants_audio() const { return wants_video(); }
    bool is_recording() const { return rec_state_ != 0 || rec_req_start_; }
    double recording_seconds() const { return rec_seconds_; }
    std::string encoder_name() const { std::lock_guard<std::mutex> lk(sm_); return enc_name_; }
    std::string last_error() const { std::lock_guard<std::mutex> lk(sm_); return err_; }

    bool start_recording(const std::string& path) {
        std::lock_guard<std::mutex> lk(sm_);
        if (rec_state_ != 0 || rec_req_start_) { err_ = "already recording"; return false; }
        rec_path_ = path;
        rec_req_start_ = true;
        rec_result_ok_ = true;
        return true;
    }

    // Returns the seconds recorded (0 if nothing could be saved).
    double stop_recording() {
        {
            std::lock_guard<std::mutex> lk(sm_);
            if (rec_state_ == 0 && !rec_req_start_) return 0;
            rec_req_stop_ = true;
        }
        cv_.notify_all();
        for (int i = 0; i < 500; ++i) {   // wait up to 5 s for the worker to close the file
            { std::lock_guard<std::mutex> lk(sm_); if (rec_state_ == 0 && !rec_req_start_ && !rec_req_stop_) return rec_result_s_; }
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
        }
        return 0;
    }

    // Writes the last 'seconds' of the replay buffer to a file. Returns the seconds saved (0 = nothing to save).
    double save_clip(const std::string& path, int seconds) {
        std::vector<Pkt> v, a;
        double start_t = 0, end_t = 0;
        AVCodecParameters* vp = nullptr;
        AVCodecParameters* ap = nullptr;
        {
            std::lock_guard<std::mutex> lk(sm_);
            if (vring_.empty() || !vpar_) { err_ = "nothing in the replay buffer yet"; return 0; }
            end_t = vring_.back().t;
            double want = end_t - seconds * 1000.0;
            size_t first = vring_.size();
            for (size_t i = 0; i < vring_.size(); ++i)
                if (vring_[i].key && vring_[i].t >= want) { first = i; break; }
            if (first == vring_.size()) {   // no keyframe that recent: take the last one before
                first = 0;
                for (size_t i = 0; i < vring_.size(); ++i) if (vring_[i].key) first = i;
            }
            start_t = vring_[first].t;
            v.assign(vring_.begin() + (long)first, vring_.end());
            for (const Pkt& p : aring_) if (p.t >= start_t) a.push_back(p);
            vp = avcodec_parameters_alloc();
            avcodec_parameters_copy(vp, vpar_);
            if (apar_ && !a.empty()) { ap = avcodec_parameters_alloc(); avcodec_parameters_copy(ap, apar_); }
        }
        bool ok = write_mp4(path, v, a, vp, ap, start_t, false);
        avcodec_parameters_free(&vp);
        if (ap) avcodec_parameters_free(&ap);
        return ok ? (end_t - start_t) / 1000.0 : 0;
    }

    // ---- feed (the engine's thread) ----
    void offer_video(const uint8_t* bgra, int w, int h, int stride, double t_ms) {
        if (!wants_video()) return;
        std::lock_guard<std::mutex> lk(qm_);
        if (vq_.size() >= 3) { dropped_++; return; }   // the encoder is behind: drop this picture
        VideoItem it;
        if (!pool_.empty()) { it.bgra = std::move(pool_.back()); pool_.pop_back(); }
        it.bgra.resize((size_t)w * h * 4);
        for (int y = 0; y < h; ++y) memcpy(it.bgra.data() + (size_t)y * w * 4, bgra + (size_t)y * stride, (size_t)w * 4);
        it.w = w; it.h = h; it.t_ms = t_ms;
        vq_.push_back(std::move(it));
        start_thread_locked();
        cv_.notify_one();
    }

    void offer_audio(const int16_t* stereo, int frames, double t_ms) {
        if (!wants_audio() || frames <= 0) return;
        std::lock_guard<std::mutex> lk(qm_);
        if (aq_.size() > 2000) return;
        AudioItem it;
        it.pcm.assign(stereo, stereo + (size_t)frames * 2);
        it.t_ms = t_ms;
        aq_.push_back(std::move(it));
        start_thread_locked();
        cv_.notify_one();
    }

    // Called regularly with the current time: keeps the timeline alive while the screen is static.
    void tick(double now_ms) {
        if (!wants_video()) return;
        std::lock_guard<std::mutex> lk(qm_);
        if (last_real_t_ < 0 || !vq_.empty()) return;
        double idle = now_ms - last_real_t_;
        if (idle >= 400.0 && idle < 20000.0 && now_ms - last_dup_t_ >= 400.0) {
            VideoItem it;
            it.dup = true;
            it.t_ms = now_ms;
            last_dup_t_ = now_ms;
            vq_.push_back(std::move(it));
            cv_.notify_one();
        }
    }

    void shutdown() {
        {
            std::lock_guard<std::mutex> lk(qm_);
            quit_ = true;
        }
        cv_.notify_all();
        if (th_.joinable()) th_.join();
    }

    long dropped() const { return dropped_; }
    void set_log_file(const std::string& path) { std::lock_guard<std::mutex> lk(logm_); log_path_ = path; }
    void set_force_software(bool on) { force_software_ = on; }
    bool test_no_global_header_ = false;   // test only: behave like a GPU encoder that gives no global header   // takes effect when the next session starts
    std::string last_info() const { std::lock_guard<std::mutex> lk(sm_); return info_; }
    size_t queued() { std::lock_guard<std::mutex> lk(qm_); return vq_.size() + aq_.size(); }
    // Waits until everything offered so far has been encoded (used by tests and when stopping).
    bool wait_idle(int timeout_ms) {
        for (int i = 0; i < timeout_ms; ++i) {
            if (queued() == 0 && !busy_) return true;
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
        return false;
    }

private:
    struct Pkt { std::vector<uint8_t> data; double t = 0; bool key = false; int64_t pts = 0, dts = 0; };
    struct VideoItem { std::vector<uint8_t> bgra; int w = 0, h = 0; double t_ms = 0; bool dup = false; };
    struct AudioItem { std::vector<int16_t> pcm; double t_ms = 0; };

    // shared state
    mutable std::mutex sm_;                       // rings, flags and parameters
    std::deque<Pkt> vring_, aring_;
    AVCodecParameters* vpar_ = nullptr;
    AVCodecParameters* apar_ = nullptr;
    std::string enc_name_, err_, rec_path_;
    int buffer_s_ = 0;
    std::atomic<int> rec_state_{0};               // 0 idle, 1 waiting for a keyframe, 2 writing
    std::atomic<bool> rec_req_start_{false}, rec_req_stop_{false};
    bool rec_result_ok_ = true;
    double rec_result_s_ = 0;
    std::atomic<double> rec_seconds_{0};

    // queues from the engine thread
    std::mutex qm_;
    std::condition_variable_any cv_;
    std::deque<VideoItem> vq_;
    std::deque<AudioItem> aq_;
    std::vector<std::vector<uint8_t>> pool_;
    bool quit_ = false;
    std::thread th_;
    std::mutex logm_;
    std::string log_path_, info_;
    std::atomic<bool> busy_{false};
    long dropped_ = 0;
    std::atomic<double> last_real_t_{-1};
    double last_dup_t_ = -1;

    // worker-only
    AVCodecContext* venc_ = nullptr;
    AVCodecContext* aenc_ = nullptr;
    SwsContext* sws_ = nullptr;
    int sws_w_ = 0, sws_h_ = 0;
    AVFrame* canvas_ = nullptr;
    AVFrame* tmpf_ = nullptr;
    AVFrame* lastf_ = nullptr;
    SwrContext* swr_ = nullptr;
    AVAudioFifo* fifo_ = nullptr;
    int cw_ = 0, ch_ = 0;
    double t0_ = 0;
    int64_t last_vpts_ = -1, a_pushed_ = 0, a_encoded_ = 0;
    double last_key_t_ = -1e9;
    bool force_key_ = false;
    bool session_ = false;
    std::atomic<bool> force_software_{false};
    int frames_in_ = 0, packets_out_ = 0;
    long rec_vpk_ = 0, rec_apk_ = 0;
    long long rec_bytes_ = 0;
    AVFormatContext* oc_ = nullptr;
    AVStream* ovs_ = nullptr;
    AVStream* oas_ = nullptr;
    std::string part_path_;
    double rec_start_t_ = 0, rec_last_t_ = 0;
    int64_t rec_start_pts_ = 0;

    void start_thread_locked() {
        if (!th_.joinable() && !quit_) th_ = std::thread([this] { run(); });
    }

    void set_err(const std::string& e) { { std::lock_guard<std::mutex> lk(sm_); err_ = e; } logf("ERROR: %s", e.c_str()); }

    void logf(const char* fmt, ...) {
        std::lock_guard<std::mutex> lk(logm_);
        if (log_path_.empty()) return;
        FILE* f = fopen(log_path_.c_str(), "ab");
        if (!f) return;
        time_t t = time(nullptr);
        char ts[32];
        strftime(ts, sizeof(ts), "%Y-%m-%d %H:%M:%S", localtime(&t));
        fprintf(f, "%s  ", ts);
        va_list ap;
        va_start(ap, fmt);
        vfprintf(f, fmt, ap);
        va_end(ap);
        fprintf(f, "\n");
        fclose(f);
    }

    // ------------------------------------------------------------ worker
    void run() {
        for (;;) {
            VideoItem vi;
            AudioItem ai;
            bool hv = false, ha = false;
            {
                std::unique_lock<std::mutex> lk(qm_);
                cv_.wait_for(lk, std::chrono::milliseconds(100), [&] { return quit_ || !vq_.empty() || !aq_.empty(); });
                if (quit_) break;
                if (!aq_.empty()) { ai = std::move(aq_.front()); aq_.pop_front(); ha = true; }
                else if (!vq_.empty()) { vi = std::move(vq_.front()); vq_.pop_front(); hv = true; }
            }
            busy_ = true;
            if (ha) process_audio(ai);
            if (hv) { process_video(vi); recycle(vi); }
            if (rec_req_stop_) finish_recording();
            if (session_ && !wants_video() && rec_state_ == 0) end_session();
            busy_ = false;
        }
        if (rec_state_ != 0) finish_recording();
        end_session();
    }

    void recycle(VideoItem& vi) {
        if (vi.bgra.capacity() == 0) return;
        std::lock_guard<std::mutex> lk(qm_);
        if (pool_.size() < 4) pool_.push_back(std::move(vi.bgra));
    }

    static const AVCodec* find_named(const char* n) { return avcodec_find_encoder_by_name(n); }

    bool open_video_encoder(int cw, int ch) {
        const char* names[] = {"h264_amf", "h264_nvenc", "h264_qsv", "h264_mf", "libx264"};
        for (const char* n : names) {
            if (force_software_ && std::string(n) != "libx264") continue;
            const AVCodec* codec = find_named(n);
            if (!codec) continue;
            AVCodecContext* c = avcodec_alloc_context3(codec);
            c->width = cw;
            c->height = ch;
            c->pix_fmt = AV_PIX_FMT_NV12;
            c->time_base = AVRational{1, 1000};
            c->framerate = AVRational{60, 1};
            c->gop_size = 120;
            c->max_b_frames = 0;
            c->color_range = AVCOL_RANGE_MPEG;
            c->colorspace = AVCOL_SPC_BT709;
            c->color_primaries = AVCOL_PRI_BT709;
            c->color_trc = AVCOL_TRC_BT709;
            if (!test_no_global_header_) c->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
            AVDictionary* opts = nullptr;
            if (std::string(n) == "libx264") {
                av_dict_set(&opts, "preset", "veryfast", 0);
                av_dict_set(&opts, "crf", "20", 0);
                av_dict_set(&opts, "tune", "zerolatency", 0);
            } else {
                int64_t pixels = (int64_t)cw * ch;
                c->bit_rate = std::max<int64_t>(6000000, std::min<int64_t>(40000000, pixels * 8));   // about 17 Mbit/s at 996x2160
                c->rc_max_rate = c->bit_rate * 3 / 2;
                c->rc_buffer_size = (int)c->bit_rate;
            }
            int r = avcodec_open2(c, codec, &opts);
            av_dict_free(&opts);
            if (r < 0) { avcodec_free_context(&c); continue; }
            venc_ = c;
            { std::lock_guard<std::mutex> lk(sm_); enc_name_ = n; }
            logf("video encoder opened: %s %dx%d extradata=%d bytes", n, cw, ch, c->extradata_size);
            return true;
        }
        return false;
    }

    bool open_audio_encoder() {
        const AVCodec* codec = avcodec_find_encoder(AV_CODEC_ID_AAC);
        if (!codec) return false;
        AVCodecContext* c = avcodec_alloc_context3(codec);
        c->sample_rate = 44100;
        av_channel_layout_default(&c->ch_layout, 2);
        c->sample_fmt = AV_SAMPLE_FMT_FLTP;
        c->bit_rate = 192000;
        c->time_base = AVRational{1, 44100};
        c->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
        if (avcodec_open2(c, codec, nullptr) < 0) { avcodec_free_context(&c); return false; }
        aenc_ = c;
        AVChannelLayout stereo;
        av_channel_layout_default(&stereo, 2);
        if (swr_alloc_set_opts2(&swr_, &stereo, AV_SAMPLE_FMT_FLTP, 44100, &stereo, AV_SAMPLE_FMT_S16, 44100, 0, nullptr) < 0 || swr_init(swr_) < 0) {
            swr_free(&swr_);
            avcodec_free_context(&aenc_);
            return false;
        }
        fifo_ = av_audio_fifo_alloc(AV_SAMPLE_FMT_FLTP, 2, 8192);
        return fifo_ != nullptr;
    }

    static AVFrame* alloc_nv12(int w, int h) {
        AVFrame* f = av_frame_alloc();
        f->format = AV_PIX_FMT_NV12;
        f->width = w;
        f->height = h;
        if (av_frame_get_buffer(f, 32) < 0) { av_frame_free(&f); return nullptr; }
        return f;
    }

    bool begin_session(int w, int h, double t0) {
        // the canvas is fixed for the whole session; later pictures of another shape are letterboxed into it
        double sc = std::min(1.0, 3840.0 / std::max(w, h));
        cw_ = std::max(2, (int)std::lround(w * sc)) & ~1;
        ch_ = std::max(2, (int)std::lround(h * sc)) & ~1;
        if (!open_video_encoder(cw_, ch_)) { set_err("no H.264 encoder could be opened"); return false; }
        open_audio_encoder();   // sound is optional
        canvas_ = alloc_nv12(cw_, ch_);
        if (!canvas_) { set_err("out of memory"); return false; }
        t0_ = t0;
        last_vpts_ = -1;
        frames_in_ = packets_out_ = 0;
        a_pushed_ = a_encoded_ = 0;
        last_key_t_ = -1e9;
        {
            std::lock_guard<std::mutex> lk(sm_);
            if (vpar_) avcodec_parameters_free(&vpar_);
            vpar_ = avcodec_parameters_alloc();
            avcodec_parameters_from_context(vpar_, venc_);
            if (apar_) avcodec_parameters_free(&apar_);
            if (aenc_) { apar_ = avcodec_parameters_alloc(); avcodec_parameters_from_context(apar_, aenc_); }
            vring_.clear();
            aring_.clear();
        }
        session_ = true;
        return true;
    }

    void end_session() {
        if (rec_state_ != 0) finish_recording();
        if (venc_) avcodec_free_context(&venc_);
        if (aenc_) avcodec_free_context(&aenc_);
        if (sws_) { sws_freeContext(sws_); sws_ = nullptr; }
        sws_w_ = sws_h_ = 0;
        if (canvas_) av_frame_free(&canvas_);
        if (tmpf_) av_frame_free(&tmpf_);
        if (lastf_) av_frame_free(&lastf_);
        if (swr_) swr_free(&swr_);
        if (fifo_) { av_audio_fifo_free(fifo_); fifo_ = nullptr; }
        session_ = false;
        last_real_t_ = -1;
    }

    // ------------------------------------------------------------ video
    void fill_black(AVFrame* f) {
        for (int y = 0; y < f->height; ++y) memset(f->data[0] + (size_t)y * f->linesize[0], 16, (size_t)f->width);
        for (int y = 0; y < f->height / 2; ++y) memset(f->data[1] + (size_t)y * f->linesize[1], 128, (size_t)f->width);
    }

    bool convert_to_canvas(const VideoItem& vi) {
        if (av_frame_make_writable(canvas_) < 0) return false;
        int dw = cw_, dh = ch_, dx = 0, dy = 0;
        bool exact = (vi.w == cw_ && vi.h == ch_);
        if (!exact) {   // keep the shape: fit inside the canvas, black bars around
            if ((int64_t)vi.w * ch_ > (int64_t)vi.h * cw_) { dw = cw_; dh = std::max(2, (int)((int64_t)vi.h * cw_ / vi.w)) & ~1; }
            else { dh = ch_; dw = std::max(2, (int)((int64_t)vi.w * ch_ / vi.h)) & ~1; }
            dx = ((cw_ - dw) / 2) & ~1;
            dy = ((ch_ - dh) / 2) & ~1;
        }
        if (!sws_ || sws_w_ != vi.w || sws_h_ != vi.h) {
            if (sws_) sws_freeContext(sws_);
            sws_ = sws_getContext(vi.w, vi.h, AV_PIX_FMT_BGRA, dw, dh, AV_PIX_FMT_NV12, SWS_FAST_BILINEAR, nullptr, nullptr, nullptr);
            if (!sws_) return false;
            const int* co = sws_getCoefficients(SWS_CS_ITU709);
            sws_setColorspaceDetails(sws_, co, 1, co, 0, 0, 1 << 16, 1 << 16);   // phone picture is full range, video is limited
            sws_w_ = vi.w;
            sws_h_ = vi.h;
            if (!exact) {
                if (tmpf_) av_frame_free(&tmpf_);
                tmpf_ = alloc_nv12(dw, dh);
                if (!tmpf_) return false;
            }
        }
        const uint8_t* src[1] = {vi.bgra.data()};
        int sstride[1] = {vi.w * 4};
        if (exact) {
            sws_scale(sws_, src, sstride, 0, vi.h, canvas_->data, canvas_->linesize);
        } else {
            if (av_frame_make_writable(tmpf_) < 0) return false;
            sws_scale(sws_, src, sstride, 0, vi.h, tmpf_->data, tmpf_->linesize);
            fill_black(canvas_);
            for (int y = 0; y < dh; ++y)
                memcpy(canvas_->data[0] + (size_t)(dy + y) * canvas_->linesize[0] + dx, tmpf_->data[0] + (size_t)y * tmpf_->linesize[0], (size_t)dw);
            for (int y = 0; y < dh / 2; ++y)
                memcpy(canvas_->data[1] + (size_t)(dy / 2 + y) * canvas_->linesize[1] + dx, tmpf_->data[1] + (size_t)y * tmpf_->linesize[1], (size_t)dw);
        }
        return true;
    }

    void process_video(const VideoItem& vi) {
        if (!session_) {
            if (vi.dup || vi.bgra.empty()) return;
            if (!begin_session(vi.w, vi.h, vi.t_ms)) return;
        }
        AVFrame* f = nullptr;
        if (vi.dup) {
            if (!lastf_) return;
            f = av_frame_clone(lastf_);
        } else {
            if (!convert_to_canvas(vi)) { set_err("picture conversion failed"); return; }
            if (lastf_) av_frame_free(&lastf_);
            lastf_ = av_frame_clone(canvas_);
            f = av_frame_clone(canvas_);
            last_real_t_ = vi.t_ms;
        }
        if (!f) return;
        if (av_frame_make_writable(f) < 0) { av_frame_free(&f); return; }
        int64_t pts = (int64_t)std::llround(vi.t_ms - t0_);
        if (pts <= last_vpts_) pts = last_vpts_ + 1;
        last_vpts_ = pts;
        f->pts = pts;
        // a keyframe about once a second (and at once when a recording begins) so clips can start almost anywhere
        if (rec_req_start_ && rec_state_ == 0) { rec_state_ = 1; rec_req_start_ = false; force_key_ = true; }
        bool key = force_key_ || (double)pts - last_key_t_ >= 1000.0;
        f->pict_type = key ? AV_PICTURE_TYPE_I : AV_PICTURE_TYPE_NONE;
        if (key) { force_key_ = false; last_key_t_ = (double)pts; }
        int r = avcodec_send_frame(venc_, f);
        av_frame_free(&f);
        if (r < 0 && r != AVERROR(EAGAIN)) { set_err("encoder refused a picture"); return; }
        frames_in_++;
        AVPacket* pkt = av_packet_alloc();
        while (avcodec_receive_packet(venc_, pkt) == 0) {
            packets_out_++;
            emit_video(pkt);
            av_packet_unref(pkt);
        }
        av_packet_free(&pkt);
        if (frames_in_ >= 40 && packets_out_ == 0 && !force_software_) {   // a hardware encoder that produces nothing: switch to software
            force_software_ = true;
            end_session();
            set_err("the hardware encoder produced nothing; switched to the software encoder");
        }
    }

    // H.264 sample files need the SPS/PPS "header". Some GPU encoders only put it inside the first keyframe.
    void fill_extradata_from_keyframe(const Pkt& p) {
        std::lock_guard<std::mutex> lk(sm_);
        if (!vpar_ || vpar_->extradata_size > 0) return;
        const uint8_t* d = p.data.data();
        size_t n = p.data.size();
        std::vector<uint8_t> out;
        size_t i = 0;
        auto start_at = [&](size_t k, size_t* len) -> bool {
            if (k + 3 < n && d[k] == 0 && d[k + 1] == 0 && d[k + 2] == 1) { *len = 3; return true; }
            if (k + 4 < n && d[k] == 0 && d[k + 1] == 0 && d[k + 2] == 0 && d[k + 3] == 1) { *len = 4; return true; }
            return false;
        };
        while (i < n) {
            size_t sl;
            if (!start_at(i, &sl)) { ++i; continue; }
            size_t nal = i + sl, j = nal;
            while (j < n) { size_t l2; if (start_at(j, &l2)) break; ++j; }
            int type = d[nal] & 0x1f;
            if (type == 7 || type == 8) {
                static const uint8_t sc[4] = {0, 0, 0, 1};
                out.insert(out.end(), sc, sc + 4);
                out.insert(out.end(), d + nal, d + j);
            }
            i = j;
        }
        if (out.empty()) return;
        vpar_->extradata = (uint8_t*)av_mallocz(out.size() + AV_INPUT_BUFFER_PADDING_SIZE);
        memcpy(vpar_->extradata, out.data(), out.size());
        vpar_->extradata_size = (int)out.size();
        logf("no global header from the encoder: took SPS/PPS from the first keyframe (%d bytes)", (int)out.size());
    }

    void emit_video(AVPacket* pkt) {
        Pkt p;
        p.data.assign(pkt->data, pkt->data + pkt->size);
        p.pts = pkt->pts;
        p.dts = pkt->dts == AV_NOPTS_VALUE ? pkt->pts : pkt->dts;
        p.t = (double)pkt->pts;   // the encoder's time base is 1 ms
        p.key = (pkt->flags & AV_PKT_FLAG_KEY) != 0;
        if (p.key) fill_extradata_from_keyframe(p);
        {
            std::lock_guard<std::mutex> lk(sm_);
            if (buffer_s_ > 0) {
                vring_.push_back(p);
                prune_locked(p.t);
            }
        }
        if (rec_state_ == 1 && p.key) open_recording(p);
        if (rec_state_ == 2) write_live(p, true);
    }

    void prune_locked(double now_t) {
        double cutoff = now_t - (buffer_s_ * 1000.0 + 4000.0);
        size_t k = 0;
        for (size_t i = 0; i < vring_.size(); ++i) {
            if (vring_[i].t > cutoff) break;
            if (vring_[i].key) k = i;
        }
        if (k > 0) vring_.erase(vring_.begin(), vring_.begin() + (long)k);
        if (!vring_.empty())
            while (!aring_.empty() && aring_.front().t < vring_.front().t) aring_.pop_front();
    }

    // ------------------------------------------------------------ audio
    void process_audio(const AudioItem& ai) {
        if (!session_ || !aenc_) return;
        const int16_t* pcm = ai.pcm.data();
        int frames = (int)(ai.pcm.size() / 2);
        int64_t at = (int64_t)std::llround((ai.t_ms - t0_) * 44.1);
        if (at < 0) {   // the part of this chunk that came before the picture timeline began
            int skip = (int)std::min<int64_t>(-at, frames);
            pcm += (size_t)skip * 2;
            frames -= skip;
            at = 0;
            if (frames <= 0) return;
        }
        if (at > a_pushed_ + 11025) {   // a real pause (over 250 ms; shorter is just network jitter): fill it with silence so sound and picture stay in step
            int64_t gap = std::min<int64_t>(at - a_pushed_, 44100LL * 30);
            std::vector<int16_t> zeros(4096 * 2, 0);
            while (gap > 0) {
                int n = (int)std::min<int64_t>(gap, 4096);
                push_pcm(zeros.data(), n);
                gap -= n;
            }
        }
        push_pcm(pcm, frames);
    }

    void push_pcm(const int16_t* pcm, int frames) {
        uint8_t* out[2];
        std::vector<float> l((size_t)frames), r((size_t)frames);
        out[0] = (uint8_t*)l.data();
        out[1] = (uint8_t*)r.data();
        const uint8_t* in[1] = {(const uint8_t*)pcm};
        int n = swr_convert(swr_, out, frames, in, frames);
        if (n <= 0) return;
        av_audio_fifo_write(fifo_, (void**)out, n);
        a_pushed_ += n;
        const int fs = aenc_->frame_size > 0 ? aenc_->frame_size : 1024;
        while (av_audio_fifo_size(fifo_) >= fs) {
            AVFrame* f = av_frame_alloc();
            f->nb_samples = fs;
            f->format = AV_SAMPLE_FMT_FLTP;
            f->sample_rate = 44100;
            av_channel_layout_default(&f->ch_layout, 2);
            if (av_frame_get_buffer(f, 0) < 0) { av_frame_free(&f); return; }
            av_audio_fifo_read(fifo_, (void**)f->data, fs);
            f->pts = a_encoded_;
            a_encoded_ += fs;
            if (avcodec_send_frame(aenc_, f) >= 0) {
                AVPacket* pkt = av_packet_alloc();
                while (avcodec_receive_packet(aenc_, pkt) == 0) {
                    emit_audio(pkt);
                    av_packet_unref(pkt);
                }
                av_packet_free(&pkt);
            }
            av_frame_free(&f);
        }
    }

    void emit_audio(AVPacket* pkt) {
        Pkt p;
        p.data.assign(pkt->data, pkt->data + pkt->size);
        p.pts = pkt->pts;
        p.dts = pkt->pts;
        p.t = (double)pkt->pts * 1000.0 / 44100.0;
        p.key = true;
        {
            std::lock_guard<std::mutex> lk(sm_);
            if (buffer_s_ > 0) {
                aring_.push_back(p);
                prune_locked(vring_.empty() ? p.t : vring_.back().t);
            }
        }
        if (rec_state_ == 2) write_live(p, false);
    }

    // ------------------------------------------------------------ files
    static bool new_streams(AVFormatContext* oc, AVCodecParameters* vp, AVCodecParameters* ap, AVStream** vs, AVStream** as) {
        *vs = avformat_new_stream(oc, nullptr);
        if (!*vs) return false;
        avcodec_parameters_copy((*vs)->codecpar, vp);
        (*vs)->time_base = AVRational{1, 1000};
        *as = nullptr;
        if (ap) {
            *as = avformat_new_stream(oc, nullptr);
            if (!*as) return false;
            avcodec_parameters_copy((*as)->codecpar, ap);
            (*as)->time_base = AVRational{1, 44100};
        }
        return true;
    }

    static void write_pkt(AVFormatContext* oc, AVStream* st, const Pkt& p, AVRational src_tb, int64_t start_pts) {
        AVPacket* pk = av_packet_alloc();
        if (av_new_packet(pk, (int)p.data.size()) < 0) { av_packet_free(&pk); return; }
        memcpy(pk->data, p.data.data(), p.data.size());
        pk->pts = std::max<int64_t>(0, p.pts - start_pts);
        pk->dts = std::max<int64_t>(0, p.dts - start_pts);
        if (pk->dts > pk->pts) pk->dts = pk->pts;
        pk->flags = p.key ? AV_PKT_FLAG_KEY : 0;
        pk->stream_index = st->index;
        av_packet_rescale_ts(pk, src_tb, st->time_base);
        av_interleaved_write_frame(oc, pk);
        av_packet_free(&pk);
    }

    // Writes a finished file (a clip). Timestamps are shifted so the file starts at zero.
    bool write_mp4(const std::string& path, const std::vector<Pkt>& v, const std::vector<Pkt>& a,
                   AVCodecParameters* vp, AVCodecParameters* ap, double start_t, bool fragmented) {
        AVFormatContext* oc = nullptr;
        if (avformat_alloc_output_context2(&oc, nullptr, "mp4", path.c_str()) < 0 || !oc) { set_err("cannot create the output file"); return false; }
        AVStream *vs, *as;
        if (!new_streams(oc, vp, ap, &vs, &as)) { avformat_free_context(oc); return false; }
        if (avio_open(&oc->pb, path.c_str(), AVIO_FLAG_WRITE) < 0) { set_err("cannot open " + path); avformat_free_context(oc); return false; }
        AVDictionary* opts = nullptr;
        av_dict_set(&opts, "movflags", fragmented ? "frag_keyframe+empty_moov+default_base_moof" : "faststart", 0);
        int r = avformat_write_header(oc, &opts);
        av_dict_free(&opts);
        if (r < 0) { set_err("cannot write the file header"); avio_closep(&oc->pb); avformat_free_context(oc); return false; }
        size_t i = 0, j = 0;
        int64_t vstart = (int64_t)start_t;
        int64_t astart = (int64_t)std::llround(start_t * 44.1);
        while (i < v.size() || j < a.size()) {   // interleave by time
            bool takeV = j >= a.size() || (i < v.size() && v[i].t <= a[j].t);
            if (takeV) write_pkt(oc, vs, v[i++], AVRational{1, 1000}, vstart);
            else if (as) write_pkt(oc, as, a[j++], AVRational{1, 44100}, astart);
            else j++;
        }
        av_write_trailer(oc);
        avio_closep(&oc->pb);
        avformat_free_context(oc);
        return true;
    }

    // Rewrites a fragmented MP4 as an ordinary one (no re-encoding, takes a moment).
    bool remux_regular(const std::string& in, const std::string& out) {
        AVFormatContext* ic = nullptr;
        if (avformat_open_input(&ic, in.c_str(), nullptr, nullptr) < 0) { logf("remux: cannot open %s", in.c_str()); return false; }
        if (avformat_find_stream_info(ic, nullptr) < 0) { avformat_close_input(&ic); logf("remux: no stream info"); return false; }
        AVFormatContext* oc = nullptr;
        if (avformat_alloc_output_context2(&oc, nullptr, "mp4", out.c_str()) < 0 || !oc) { avformat_close_input(&ic); return false; }
        std::vector<int> map(ic->nb_streams, -1);
        for (unsigned i = 0; i < ic->nb_streams; ++i) {
            AVCodecParameters* cp = ic->streams[i]->codecpar;
            if (cp->codec_type != AVMEDIA_TYPE_VIDEO && cp->codec_type != AVMEDIA_TYPE_AUDIO) continue;
            AVStream* os = avformat_new_stream(oc, nullptr);
            if (!os) continue;
            avcodec_parameters_copy(os->codecpar, cp);
            os->codecpar->codec_tag = 0;
            os->time_base = ic->streams[i]->time_base;
            map[i] = os->index;
        }
        bool ok = false;
        if (avio_open(&oc->pb, out.c_str(), AVIO_FLAG_WRITE) >= 0) {
            AVDictionary* opts = nullptr;
            av_dict_set(&opts, "movflags", "faststart", 0);
            if (avformat_write_header(oc, &opts) >= 0) {
                AVPacket* pk = av_packet_alloc();
                while (av_read_frame(ic, pk) >= 0) {
                    int o = map[(size_t)pk->stream_index];
                    if (o >= 0) {
                        av_packet_rescale_ts(pk, ic->streams[pk->stream_index]->time_base, oc->streams[o]->time_base);
                        pk->stream_index = o;
                        pk->pos = -1;
                        av_interleaved_write_frame(oc, pk);
                    }
                    av_packet_unref(pk);
                }
                av_packet_free(&pk);
                ok = av_write_trailer(oc) >= 0;
            }
            av_dict_free(&opts);
            avio_closep(&oc->pb);
        }
        avformat_free_context(oc);
        avformat_close_input(&ic);
        logf("remux to an ordinary MP4: %s", ok ? "ok" : "FAILED");
        return ok;
    }

    // One line about a finished file, from reading it back.
    std::string describe_file(const std::string& path) {
        AVFormatContext* ic = nullptr;
        if (avformat_open_input(&ic, path.c_str(), nullptr, nullptr) < 0) return "cannot be read back";
        avformat_find_stream_info(ic, nullptr);
        std::string d;
        for (unsigned i = 0; i < ic->nb_streams; ++i) {
            AVCodecParameters* cp = ic->streams[i]->codecpar;
            char b[96];
            if (cp->codec_type == AVMEDIA_TYPE_VIDEO) snprintf(b, sizeof(b), "%s %dx%d (header %d bytes)", avcodec_get_name(cp->codec_id), cp->width, cp->height, cp->extradata_size);
            else if (cp->codec_type == AVMEDIA_TYPE_AUDIO) snprintf(b, sizeof(b), "%s", avcodec_get_name(cp->codec_id));
            else continue;
            d += (d.empty() ? "" : ", ") + std::string(b);
        }
        char tail[64];
        snprintf(tail, sizeof(tail), ", %.1f s", ic->duration > 0 ? (double)ic->duration / AV_TIME_BASE : 0.0);
        d += tail;
        avformat_close_input(&ic);
        return d;
    }

    void open_recording(const Pkt& first) {
        std::string path;
        AVCodecParameters *vp = nullptr, *ap = nullptr;
        {
            std::lock_guard<std::mutex> lk(sm_);
            path = rec_path_;
            vp = vpar_;
            ap = apar_;
        }
        oc_ = nullptr;
        part_path_ = path + ".part";
        rec_vpk_ = rec_apk_ = 0;
        rec_bytes_ = 0;
        path = part_path_;
        if (avformat_alloc_output_context2(&oc_, nullptr, "mp4", path.c_str()) < 0 || !oc_) { fail_recording("cannot create the output file"); return; }
        if (!new_streams(oc_, vp, ap, &ovs_, &oas_)) { fail_recording("cannot create streams"); return; }
        if (avio_open(&oc_->pb, path.c_str(), AVIO_FLAG_WRITE) < 0) { fail_recording("cannot open " + path); return; }
        AVDictionary* opts = nullptr;
        av_dict_set(&opts, "movflags", "frag_keyframe+empty_moov+default_base_moof", 0);   // survives a crash: always playable
        int r = avformat_write_header(oc_, &opts);
        av_dict_free(&opts);
        if (r < 0) { fail_recording("cannot write the file header"); return; }
        rec_start_t_ = first.t;
        rec_start_pts_ = first.pts;
        rec_last_t_ = first.t;
        rec_state_ = 2;
        write_live(first, true);
    }

    void fail_recording(const std::string& why) {
        set_err(why);
        if (oc_) {
            if (oc_->pb) avio_closep(&oc_->pb);
            avformat_free_context(oc_);
            oc_ = nullptr;
        }
        std::lock_guard<std::mutex> lk(sm_);
        rec_state_ = 0;
        rec_result_s_ = 0;
        rec_result_ok_ = false;
    }

    void write_live(const Pkt& p, bool isVideo) {
        if (!oc_) return;
        rec_bytes_ += (long long)p.data.size();
        if (isVideo) {
            rec_vpk_++;
            write_pkt(oc_, ovs_, p, AVRational{1, 1000}, rec_start_pts_);
            rec_last_t_ = std::max(rec_last_t_, p.t);
            rec_seconds_ = (rec_last_t_ - rec_start_t_) / 1000.0;
        } else if (oas_ && p.t >= rec_start_t_) {
            rec_apk_++;
            write_pkt(oc_, oas_, p, AVRational{1, 44100}, (int64_t)std::llround(rec_start_t_ * 44.1));
        }
    }

    void finish_recording() {
        double secs = 0;
        std::string final_path;
        {
            std::lock_guard<std::mutex> lk(sm_);
            final_path = rec_path_;
        }
        if (oc_) {
            av_write_trailer(oc_);
            if (oc_->pb) avio_closep(&oc_->pb);
            avformat_free_context(oc_);
            oc_ = nullptr;
            secs = (rec_last_t_ - rec_start_t_) / 1000.0;
            logf("recording closed: %ld video packets, %ld audio packets, %lld bytes, %.2f s", rec_vpk_, rec_apk_, rec_bytes_, secs);
            // an ordinary MP4 (index at the start) is understood by every player and editor; the crash-safe temp file is not
            if (remux_regular(part_path_, final_path)) {
                remove(part_path_.c_str());
            } else {
                remove(final_path.c_str());
                if (rename(part_path_.c_str(), final_path.c_str()) != 0) secs = 0;
                set_err("could not finish the MP4 neatly; kept the crash-safe version");
            }
            std::string info = describe_file(final_path);
            { std::lock_guard<std::mutex> lk(sm_); info_ = info; }
            logf("saved: %s -> %s", final_path.c_str(), info.c_str());
        }
        std::lock_guard<std::mutex> lk(sm_);
        rec_state_ = 0;
        rec_req_start_ = false;
        rec_req_stop_ = false;
        rec_result_s_ = secs;
        rec_seconds_ = 0;
    }
};
