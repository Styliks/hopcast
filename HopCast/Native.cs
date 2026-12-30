// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HopCast
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct HcConfig
    {
        public int Port;
        public int Audio;
        public int VideoDelayMs;
        public int AudioPrebufferMs;
        public int PhoneVolume;
    }

    // Field order and sizes must match hc_stats in hc_engine.cpp (5 doubles, 6 int64, 6 ints = 112 bytes).
    [StructLayout(LayoutKind.Sequential)]
    internal struct HcStats
    {
        public double Fps, ViewerMs, ArrivalMedianMs, ArrivalP95Ms, SoundPeakMs;
        public long Packets, Decoded, Shown, Skipped, AudioFrames, AudioUnderruns;
        public int State, Width, Height, CodecH265, Connected, Reserved;
    }

    internal sealed class SoundDevice
    {
        public string Id = "";
        public string Name = "";
    }

    internal static class Native
    {
        private const string Dll = "hc_engine.dll";

        public const int Waiting = 0, Connected = 1, Streaming = 2, Stalled = 3, Error = 4;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void StateFn(int state, int w, int h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void SizeFn(int w, int h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void FrameFn();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_start(ref HcConfig cfg, StateFn onState, SizeFn onSize, FrameFn onFrame);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_stop();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_surface();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_surface_w();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_surface_h();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_set_video_delay(int ms);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_set_audio(int on);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_set_phone_volume(int on);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_get_stats(out HcStats stats);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_summary();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_last_error();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_gpu_name();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_capture(byte[] dst, int capacity, out int w, out int h);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_audio_device_count();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_audio_device_name(int index);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_audio_device_id(int index);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] public static extern void hc_set_audio_device(string id);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_rec_buffer(int seconds);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] public static extern int hc_rec_start(string path);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern double hc_rec_stop();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_rec_active();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern double hc_rec_seconds();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] public static extern double hc_clip_save(string path, int seconds);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_rec_encoder();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_rec_error();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_rec_info();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] public static extern void hc_rec_set_log(string path);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_rec_force_software(int on);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_set_volume(int percent);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_reset_stats();

        public static string Str(IntPtr p)
        {
            return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p);
        }

        // The engine hands out UTF-8 names; decode them properly.
        public static string Utf8(IntPtr p)
        {
            return p == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(p);
        }

        public static List<SoundDevice> SoundDevices()
        {
            var list = new List<SoundDevice>();
            int n = hc_audio_device_count();
            for (int i = 0; i < n; i++)
            {
                list.Add(new SoundDevice
                {
                    Name = Utf8(hc_audio_device_name(i)),
                    Id = Marshal.PtrToStringUni(hc_audio_device_id(i)) ?? ""
                });
            }
            return list;
        }
    }
}
