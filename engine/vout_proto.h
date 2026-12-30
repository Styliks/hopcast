// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
/* vout_proto.h - wire format between the UxPlay host (sender) and the mirror viewer (receiver).
 * One message per video frame / audio frame / control event. All numbers little-endian.
 *   bytes 0-3   magic "MIRV"
 *   bytes 4-7   payload length (u32)
 *   byte  8     codec: video: 0 = H.264, 1 = H.265/HEVC.  audio: AirPlay "ct" (2 = ALAC, 4 = AAC-LC, 8 = AAC-ELD)
 *   byte  9     kind (see VOUT_KIND_*)
 *   bytes 10-11 aux (u16): audio samples-per-frame for audio messages, else 0
 *   bytes 12-19 receipt latency in nanoseconds (i64): UxPlay's "now" minus the phone's frame stamp
 *               mapped to our clock (negative: the phone stamps frames ahead of time). 0 = unknown.
 *   payload     video: Annex-B data for one frame (parameter sets in-band when the stream starts/changes)
 *               audio: one decrypted audio frame
 *               volume: float32 dB (AirPlay scale, -30..0, -144 = mute)
 */
#ifndef VOUT_PROTO_H
#define VOUT_PROTO_H
#include <stdint.h>

#define VOUT_HDR_SIZE 20
#define VOUT_MAX_PAYLOAD (64u * 1024u * 1024u)

#define VOUT_KIND_VIDEO       0
#define VOUT_KIND_AUDIO       1
#define VOUT_KIND_VOLUME      2
#define VOUT_KIND_AUDIO_FLUSH 3
#define VOUT_KIND_AUDIO_START 4

static inline void vout_put32(uint8_t *p, uint32_t v) {
    p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); p[2] = (uint8_t)(v >> 16); p[3] = (uint8_t)(v >> 24);
}
static inline uint32_t vout_get32(const uint8_t *p) {
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}
static inline void vout_put64(uint8_t *p, uint64_t v) {
    vout_put32(p, (uint32_t)v); vout_put32(p + 4, (uint32_t)(v >> 32));
}
static inline uint64_t vout_get64(const uint8_t *p) {
    return (uint64_t)vout_get32(p) | ((uint64_t)vout_get32(p + 4) << 32);
}
static inline void vout_make_header(uint8_t *h, uint32_t payload_len, int kind, int codec, int aux, int64_t latency_ns) {
    h[0] = 'M'; h[1] = 'I'; h[2] = 'R'; h[3] = 'V';
    vout_put32(h + 4, payload_len);
    h[8] = (uint8_t)codec; h[9] = (uint8_t)kind;
    h[10] = (uint8_t)aux; h[11] = (uint8_t)(aux >> 8);
    vout_put64(h + 12, (uint64_t)latency_ns);
}
static inline int vout_header_ok(const uint8_t *h) {
    return h[0] == 'M' && h[1] == 'I' && h[2] == 'R' && h[3] == 'V' && vout_get32(h + 4) <= VOUT_MAX_PAYLOAD && h[9] <= VOUT_KIND_AUDIO_START;
}
#endif
