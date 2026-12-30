// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Runtime.InteropServices;

namespace HopCast
{
    // The second device uses its own copy of the engine (hc_engine2.dll), so the two never share any state.
    internal static class Native2
    {
        private const string Dll = "hc_engine2.dll";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int hc_start(ref HcConfig cfg, Native.StateFn onState, Native.SizeFn onSize, Native.FrameFn onFrame);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_stop();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_surface();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_set_audio(int on);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_set_volume(int percent);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void hc_get_stats(out HcStats stats);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr hc_last_error();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] public static extern void hc_set_audio_device(string id);
    }
}
