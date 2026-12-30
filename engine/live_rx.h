// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
// live_rx.h - receiving side of the UxPlay -> viewer link (see vout_proto.h for the wire format).
// Listens on 127.0.0.1:port, accepts UxPlay's connection, reads one framed packet per video
// frame on a background thread and hands them to the viewer through a queue.
#ifndef LIVE_RX_H
#define LIVE_RX_H

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <deque>
#include <mutex>
#include <thread>
#include <vector>

#include "vout_proto.h"

#ifdef _WIN32
  #include <winsock2.h>
  #include <ws2tcpip.h>
  typedef SOCKET rx_sock_t;
  #define RX_INVALID INVALID_SOCKET
  #define RX_CLOSE closesocket
#else
  #include <arpa/inet.h>
  #include <netinet/in.h>
  #include <netinet/tcp.h>
  #include <sys/select.h>
  #include <sys/socket.h>
  #include <unistd.h>
  typedef int rx_sock_t;
  #define RX_INVALID (-1)
  #define RX_CLOSE close
#endif

inline double rx_now_ms() {
    using namespace std::chrono;
    return duration<double, std::milli>(steady_clock::now().time_since_epoch()).count();
}

struct LivePacket {
    std::vector<uint8_t> data;   // video: Annex-B data for one frame; audio: one audio frame; volume: float32 dB
    uint8_t kind = VOUT_KIND_VIDEO;   // VOUT_KIND_*
    uint8_t codec = 0;           // audio: AirPlay ct (2 ALAC, 4 AAC-LC, 8 AAC-ELD)
    uint16_t aux = 0;            // audio: samples per frame
    bool h265 = false;           // video only
    int64_t receipt_ns = 0;      // phone timestamp -> UxPlay hand-over (from the sender)
    double t_recv_ms = 0;        // when this program finished reading the packet (rx_now_ms)
};

class LiveReceiver {
public:
    ~LiveReceiver() { stop(); }

    bool start(uint16_t port) {
#ifdef _WIN32
        WSADATA w;
        if (WSAStartup(MAKEWORD(2, 2), &w) != 0) { fprintf(stderr, "WSAStartup failed\n"); return false; }
#endif
        lsock_ = socket(AF_INET, SOCK_STREAM, 0);
        if (lsock_ == RX_INVALID) { fprintf(stderr, "socket() failed\n"); return false; }
#ifndef _WIN32
        int one = 1;
        setsockopt(lsock_, SOL_SOCKET, SO_REUSEADDR, (const char*)&one, sizeof(one));
#endif
        sockaddr_in a = {};
        a.sin_family = AF_INET;
        a.sin_port = htons(port);
        a.sin_addr.s_addr = htonl(0x7f000001u);
        if (bind(lsock_, (sockaddr*)&a, sizeof(a)) != 0 || listen(lsock_, 1) != 0) {
            fprintf(stderr, "Cannot listen on 127.0.0.1:%u (is another viewer already running?)\n", (unsigned)port);
            RX_CLOSE(lsock_);
            lsock_ = RX_INVALID;
            return false;
        }
        stop_ = false;
        th_ = std::thread([this] { run(); });
        return true;
    }

    void stop() {
        stop_ = true;
        cv_.notify_all();
        cv_space_.notify_all();
        if (th_.joinable()) th_.join();
        if (lsock_ != RX_INVALID) { RX_CLOSE(lsock_); lsock_ = RX_INVALID; }
    }

    // Wait up to timeout_ms for packets, then move everything queued into 'out'. Returns how many.
    size_t pop_all(std::vector<LivePacket>& out, int timeout_ms) {
        std::unique_lock<std::mutex> lk(m_);
        if (q_.empty()) cv_.wait_for(lk, std::chrono::milliseconds(timeout_ms), [&] { return !q_.empty() || stop_; });
        size_t n = q_.size();
        while (!q_.empty()) { out.push_back(std::move(q_.front())); q_.pop_front(); }
        cv_space_.notify_all();
        return n;
    }

    bool take_new_session() { return new_session_.exchange(false); }
    bool connected() const { return connected_; }
    uint64_t packets() const { return packets_; }
    uint64_t bytes() const { return bytes_; }
    uint64_t sessions() const { return sessions_; }
    size_t max_queue() const { return max_queue_; }

private:
    static constexpr size_t kMaxQueue = 600;   // about 10 s of video; beyond that we stop reading (TCP back-pressure)

    bool recv_all(rx_sock_t s, uint8_t* buf, size_t n) {
        size_t got = 0;
        while (got < n) {
            if (stop_) return false;
            fd_set rf;
            FD_ZERO(&rf);
            FD_SET(s, &rf);
            timeval tv = {0, 100000};
            int r = select((int)s + 1, &rf, nullptr, nullptr, &tv);
            if (r < 0) return false;
            if (r == 0) continue;
            int k = recv(s, (char*)buf + got, (int)(n - got), 0);
            if (k <= 0) return false;
            got += (size_t)k;
        }
        return true;
    }

    void run() {
        while (!stop_) {
            fd_set rf;
            FD_ZERO(&rf);
            FD_SET(lsock_, &rf);
            timeval tv = {0, 100000};
            if (select((int)lsock_ + 1, &rf, nullptr, nullptr, &tv) <= 0) continue;
            rx_sock_t c = accept(lsock_, nullptr, nullptr);
            if (c == RX_INVALID) continue;
            int one = 1;
            setsockopt(c, IPPROTO_TCP, TCP_NODELAY, (const char*)&one, sizeof(one));
            connected_ = true;
            sessions_++;
            new_session_ = true;
            {   // a new connection starts a fresh stream: forget anything left over
                std::lock_guard<std::mutex> lk(m_);
                q_.clear();
            }
            uint8_t hdr[VOUT_HDR_SIZE];
            while (!stop_) {
                if (!recv_all(c, hdr, VOUT_HDR_SIZE)) break;
                if (!vout_header_ok(hdr)) { fprintf(stderr, "viewer: bad packet header, dropping connection\n"); break; }
                uint32_t len = vout_get32(hdr + 4);
                LivePacket p;
                p.kind = hdr[9];
                p.codec = hdr[8];
                p.aux = (uint16_t)(hdr[10] | (hdr[11] << 8));
                p.h265 = (p.kind == VOUT_KIND_VIDEO) && hdr[8] == 1;
                p.receipt_ns = (int64_t)vout_get64(hdr + 12);
                p.data.resize(len);
                if (len && !recv_all(c, p.data.data(), len)) break;
                p.t_recv_ms = rx_now_ms();
                bytes_ += len;
                packets_++;
                std::unique_lock<std::mutex> lk(m_);
                cv_space_.wait(lk, [&] { return q_.size() < kMaxQueue || stop_; });
                if (stop_) break;
                q_.push_back(std::move(p));
                if (q_.size() > max_queue_) max_queue_ = q_.size();
                lk.unlock();
                cv_.notify_one();
            }
            RX_CLOSE(c);
            connected_ = false;
        }
    }

    rx_sock_t lsock_ = RX_INVALID;
    std::thread th_;
    std::mutex m_;
    std::condition_variable cv_, cv_space_;
    std::deque<LivePacket> q_;
    std::atomic<bool> stop_{false}, connected_{false}, new_session_{false};
    std::atomic<uint64_t> packets_{0}, bytes_{0}, sessions_{0};
    size_t max_queue_ = 0;
};

#endif
