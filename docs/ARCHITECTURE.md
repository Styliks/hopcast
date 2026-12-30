# How HopCast works

```
iPhone / iPad
     |  AirPlay (Wi-Fi, or the iPhone's hotspot over a USB cable)
     v
uxplay.exe  (UxPlay, patched: host/uxplay_vout.patch, option -vout PORT)
     |  local TCP connection to 127.0.0.1:PORT, one framed packet per video frame / audio frame
     |  wire format: engine/vout_proto.h
     v
hc_engine.dll  (C++17, engine/)
     |  live_rx.h     receives the packets on a background thread
     |  hc_engine.cpp decodes video with FFmpeg + Direct3D 11 (D3D11VA) into a shared texture
     |  live_audio.h  decodes sound (AAC-ELD, AAC-LC or ALAC) to 16-bit stereo 44.1 kHz
     |  wasapi_out.h  plays it through the default Windows sound device (WASAPI)
     |  recorder.h    Record / Save Clip: encodes what was shown (GPU H.264 encoder if there is one) + AAC into MP4
     v
HopCast.exe  (WPF, .NET 10, HopCast/)
        shows the shared texture in a D3DImage inside a phone- or tablet-shaped frame;
        starts and watches uxplay.exe (HostProcess.cs); settings, history, themes, shortcuts, Help.
```

## Parts

| Folder | What it is |
|---|---|
| `HopCast/` | The WPF app. `Native.cs` / `Native2.cs` call the engine DLLs through P/Invoke; `HostProcess.cs` runs the receiver; `MainWindow.*.cs` hold the UI logic (settings, Split View, magnifier, help); `Themes/` has Light, Dark and Midnight. |
| `engine/` | The engine DLL source. `hc_engine.cpp` is the main file; the headers hold the receiver, audio, sound output, recorder and the wire format. |
| `host/` | The pinned UxPlay version, the patch and the script that applies it and builds the receiver. |
| `installer/` | The Inno Setup script and `build_installer.ps1`. |

## Design notes

- **Why UxPlay?** AirPlay mirroring is an undocumented Apple protocol. UxPlay is a mature open-source implementation, so HopCast reuses its protocol work and replaces its video window with the engine. The patch is small: a `-vout` option that sends the video and sound to HopCast instead of to GStreamer, and a machine-readable PIN line.
- **Why a DLL and a second copy for Split View?** The engine keeps its state in global variables, so a second device gets a second copy of the DLL (`hc_engine2.dll`) and its own receiver process with its own AirPlay name. The two never share state.
- **Hardware decoding only.** The phone's video is decoded by the GPU through D3D11VA. There is no software fallback yet.
- **Recording encodes the decoded picture again** (and the sound) into a new MP4; it does not copy the phone's stream.
- **Logs** (`startup.log`, `crash.log`, `recorder.log`) are written to `%LOCALAPPDATA%\HopCast` so that a failure is never silent.
- **DRM-protected video** is blank in AirPlay mirroring by design; HopCast does not try to get around that.
