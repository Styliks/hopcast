// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HopCast
{
    internal enum UiState { Starting, Waiting, Detected, Connecting, Connected, Interrupted, Disconnected, Error }

    public partial class MainWindow : Window
    {
        private const int Port = 5555;

        private readonly AppSettings _settings;
        private readonly D3DImage _d3d = new D3DImage();
        private Native.StateFn _onState;      // keep references so the garbage collector cannot free them
        private Native.SizeFn _onSize;
        private Native.FrameFn _onFrame;
        private HostProcess _host;
        private int _pending, _transitionId, _hostRestarts;
        private bool _engineOk, _closing, _wasConnected, _engineOutdated;
        private UiState _ui = UiState.Starting;
        private string _deviceModel = "", _connection = "Network";
        private int _streamW = 996, _streamH = 2160, _newW = 996, _newH = 2160;
        private bool _sessionOpen;
        private DateTime _sessionStart;
        private double _lastFps;
        private DispatcherTimer _statsTimer, _afterDisconnect, _overlayHide, _toastHide;
        private readonly Queue<string> _log = new Queue<string>();
        private static readonly Regex RequestRx = new Regex(@"connection request from (.+) \(([A-Za-z]+\d+,\d+)\) with deviceID");
        private static readonly Regex LocalRx = new Regex(@"^\s*Local\s*:\s*([0-9.]+)");
        private static readonly Regex PinRx = new Regex(@"HOPCAST_PIN\s+(\d{4})");

        internal MainWindow(AppSettings settings)
        {
            _settings = settings;
            Crash.Trace("MainWindow: building the layout");
            InitializeComponent();
            Crash.Trace("MainWindow: layout built");
            InitVisualState();
            Loaded += OnLoaded;
            Closed += OnClosed;
            Topmost = _settings.AlwaysOnTop;
            ApplyPhoneShape(996, 2160);
            ApplyDeveloperVisibility();
            ApplyHowTo();
            LoadSettingsIntoPage();
            AboutText.Text = "HopCast " + AppInfo.Version + " (alpha). Copyright (C) 2026 Bogdan Tanas. Free software under the GNU GPL v3 or later, "
                           + "with no warranty; the LICENSE and THIRD_PARTY_NOTICES.md files are in the install folder. "
                           + "The AirPlay receiver is UxPlay (GPL-3.0); video decoding uses FFmpeg. "
                           + "HopCast is not affiliated with Apple. "
                           + "Streaming services with copy protection show a black picture when mirrored. "
                           + "Source code, bug reports and releases: " + AppInfo.Repo;
            ShowState(UiState.Starting, "");
            Crash.Trace("MainWindow: constructed");
        }

        // ---------------------------------------------------------------- start up / shut down
        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Crash.Trace("window loaded");
            InitRecTimer();
            _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _statsTimer.Tick += (s, a) => UpdateStats();
            _statsTimer.Start();
            _afterDisconnect = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _afterDisconnect.Tick += (s, a) => { _afterDisconnect.Stop(); if (_ui == UiState.Disconnected) ShowState(UiState.Waiting, ""); };
            _overlayHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _overlayHide.Tick += (s, a) => { _overlayHide.Stop(); FadeTo(FullBar, 0, 400); FadeTo(FullBack, 0, 400); };
            _toastHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _toastHide.Tick += (s, a) => { _toastHide.Stop(); FadeTo(Toast, 0, 300); Toast.IsHitTestVisible = false; };

            BeginStartup();   // the splash animation; it starts the engine at the right moment
        }

        private bool _engineStarted;

        // The part of start-up that takes a moment: the engine and the AirPlay receiver.
        private void StartEngineAndHost()
        {
            if (_engineStarted || _closing) return;
            _engineStarted = true;
            var cfg = new HcConfig
            {
                Port = Port,
                Audio = 1,
                VideoDelayMs = _settings.LowLatency ? 0 : 40,
                AudioPrebufferMs = 40,
                PhoneVolume = 1
            };
            _onState = OnEngineState;
            _onSize = OnEngineSize;
            _onFrame = OnEngineFrame;
            Crash.Trace("starting the engine");
            try
            {
                _engineOk = Native.hc_start(ref cfg, _onState, _onSize, _onFrame) != 0;
                Crash.Trace("engine start returned " + _engineOk);
            }
            catch (Exception ex)
            {
                ShowState(UiState.Error, "Cannot load the engine: " + ex.Message);
                return;
            }
            if (!_engineOk)
            {
                ShowState(UiState.Error, Native.Str(Native.hc_last_error()));
                return;
            }
            Preview.Source = _d3d;
            _d3d.IsFrontBufferAvailableChanged += (s, a) => { if (_d3d.IsFrontBufferAvailable) SetBackBuffer(); };
            SetBackBuffer();
            Optional("sound", () => { Native.hc_set_audio(_settings.SoundOn ? 1 : 0); Native.hc_set_audio_device(_settings.AudioDeviceId ?? ""); });
            Optional("volume", () => Native.hc_set_volume(_settings.Volume));
            Optional("recorder log", () => Native.hc_rec_set_log(Path.Combine(AppSettings.Folder, "recorder.log")));
            ApplyBuffer();
            Optional("sound devices", LoadSettingsIntoPage);   // now the sound devices can be listed
            Crash.Trace("starting the receiver");
            StartHost();
            Crash.Trace("startup complete");
            if (_engineOutdated) ShowToast("The engine files are older than this version. Run build_all.sh again to get Record and Save Clip.");
        }

        private void StartHost()
        {
            string exe = Path.Combine(AppContext.BaseDirectory, "uxplay.exe");
            _host = new HostProcess();
            _host.Line += OnHostLine;
            _host.Exited += OnHostExited;
            if (_host.Start(exe, _settings.HostArguments(Port)))
                ShowState(UiState.Waiting, "");
            else
                ShowState(UiState.Error, "Cannot start the AirPlay receiver: " + _host.LastError);
        }

        // Disconnect, and also how a changed receiver setting takes effect: restart the receiver.
        private void RestartHost()
        {
            CloseSession();
            if (_host != null) _host.Stop();
            PinOverlay.Visibility = Visibility.Collapsed;
            StartHost();
        }

        private void OnHostExited()
        {
            if (_closing) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closing) return;
                if (_hostRestarts < 5)
                {
                    _hostRestarts++;
                    AddLog("receiver stopped - restarting (" + _hostRestarts + ")");
                    StartHost();
                }
                else
                {
                    ShowState(UiState.Error, "The AirPlay receiver keeps stopping.");
                }
            }));
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _closing = true;
            StopHelp();
            if (_second != null) _second.Shutdown();
            CloseSession();
            _settings.Save();
            if (_host != null) _host.Stop();
            if (_engineOk)
            {
                Native.hc_stop();
                try
                {
                    Directory.CreateDirectory(AppSettings.Folder);
                    File.WriteAllText(Path.Combine(AppSettings.Folder, "last_summary.txt"), Native.Str(Native.hc_summary()));
                }
                catch (Exception) { }
            }
        }

        // ---------------------------------------------------------------- the picture
        private void SetBackBuffer()
        {
            IntPtr surface = Native.hc_surface();
            if (surface == IntPtr.Zero) return;
            _d3d.Lock();
            _d3d.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface);
            _d3d.Unlock();
        }

        // Called on the engine's thread for every new picture.
        private void OnEngineFrame()
        {
            if (_closing) return;
            if (Interlocked.Exchange(ref _pending, 1) == 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyFrame));
        }

        private void ApplyFrame()
        {
            Interlocked.Exchange(ref _pending, 0);
            if (_closing || !_d3d.IsFrontBufferAvailable || _d3d.PixelWidth == 0) return;
            _d3d.Lock();
            _d3d.AddDirtyRect(new Int32Rect(0, 0, _d3d.PixelWidth, _d3d.PixelHeight));
            _d3d.Unlock();
        }

        // The phone rotated, or opened a video/photo: the picture has a new size. Fade out, reshape, fade in.
        private void OnEngineSize(int w, int h)
        {
            if (_closing) return;
            _newW = w;
            _newH = h;
            Dispatcher.BeginInvoke(new Action(Transition));
        }

        private void Transition()
        {
            if (_closing) return;
            int id = ++_transitionId;
            var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            fadeOut.Completed += (s, a) =>
            {
                if (id != _transitionId || _closing) return;
                ApplyPhoneShape(_newW, _newH);
                SetBackBuffer();
                var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(300))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                PhoneView.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            };
            PhoneView.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        // ---------------------------------------------------------------- connection states
        private void OnEngineState(int state, int w, int h)
        {
            if (_closing) return;
            Dispatcher.BeginInvoke(new Action(() => HandleEngineState(state)));
        }

        private void HandleEngineState(int state)
        {
            if (_closing) return;
            switch (state)
            {
                case Native.Waiting:
                    if (_recording) StopRecording(true);
                    if (_wasConnected)
                    {
                        _wasConnected = false;
                        CloseSession();
                        ShowState(UiState.Disconnected, "");
                        _afterDisconnect.Stop();
                        _afterDisconnect.Start();
                    }
                    else if (_ui != UiState.Error && _ui != UiState.Disconnected)
                    {
                        ShowState(UiState.Waiting, "");
                    }
                    break;
                case Native.Connected:
                    PinOverlay.Visibility = Visibility.Collapsed;
                    ShowState(UiState.Connecting, "");
                    break;
                case Native.Streaming:
                    PinOverlay.Visibility = Visibility.Collapsed;
                    _wasConnected = true;
                    if (!_sessionOpen) { _sessionOpen = true; _sessionStart = DateTime.Now; Optional("session statistics", Native.hc_reset_stats); }
                    ShowState(UiState.Connected, "");
                    break;
                case Native.Stalled:
                    ShowState(UiState.Interrupted, "");
                    break;
                case Native.Error:
                    ShowState(UiState.Error, Native.Str(Native.hc_last_error()));
                    break;
            }
        }

        // UxPlay's own log tells us about a phone BEFORE any picture arrives.
        private void OnHostLine(string line)
        {
            if (_closing) return;
            Dispatcher.BeginInvoke(new Action(() => HandleHostLine(line)));
        }

        private void HandleHostLine(string line)
        {
            if (_closing) return;
            Match pin = PinRx.Match(line);
            if (pin.Success)
            {
                _pinFor = 1;
                PinTitle.Text = _splitOn ? "Enter this code on the first device" : "Enter this code on your iPhone";
                PinText.Text = pin.Groups[1].Value;
                PinOverlay.Visibility = Visibility.Visible;
                return;
            }
            Match loc = LocalRx.Match(line);
            if (loc.Success)
            {
                _connection = NetworkInfo.Describe(loc.Groups[1].Value);
                AddLog("link: " + _connection);
                return;
            }
            if (line.Contains("Accepted IPv4 client"))
            {
                AddLog("iPhone detected");
                if (_ui != UiState.Connected && _ui != UiState.Interrupted) ShowState(UiState.Detected, "");
            }
            else if (line.StartsWith("connection request from"))
            {
                Match m = RequestRx.Match(line);
                if (m.Success)
                {
                    _deviceModel = m.Groups[2].Value;
                    AddLog("connecting: " + _deviceModel);
                }
                if (_ui != UiState.Connected && _ui != UiState.Interrupted) ShowState(UiState.Connecting, "");
            }
            else if (line.Contains("raop_rtp_mirror starting mirroring"))
            {
                PinOverlay.Visibility = Visibility.Collapsed;
                AddLog("mirroring started");
            }
            else if (line.Contains("Connection closed on socket"))
            {
                AddLog("phone disconnected");
            }
            else if (line.Contains("ERROR"))
            {
                AddLog(line.Length > 90 ? line.Substring(0, 90) : line);
            }
        }

        private void AddLog(string text)
        {
            _log.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
            while (_log.Count > 12) _log.Dequeue();
        }

        // The session is over: write it to the history.
        private void CloseSession()
        {
            if (!_sessionOpen) return;
            _sessionOpen = false;
            var list = HistoryStore.Load();
            list.Add(new HistoryEntry
            {
                Start = _sessionStart,
                Seconds = (DateTime.Now - _sessionStart).TotalSeconds,
                Model = _deviceModel,
                Connection = _connection,
                Size = _streamW + " x " + _streamH,
                Report = BuildReport()
            });
            HistoryStore.Save(list);
            RefreshHistory();
        }

        private void ShowState(UiState s, string detail)
        {
            _ui = s;
            SetBlink(s == UiState.Starting || s == UiState.Waiting || s == UiState.Detected || s == UiState.Connecting || s == UiState.Interrupted);
            bool live = s == UiState.Connected || s == UiState.Interrupted;
            BtnDisconnect.IsEnabled = live || s == UiState.Detected || s == UiState.Connecting;
            SetIdle(!live);
            string model = HistoryStore.FriendlyModel(_deviceModel);
            switch (s)
            {
                case UiState.Starting:
                    SetPill("#7B8094", "Starting...");
                    SetCard("Starting...", "");
                    IdleText.Text = "Starting...";
                    break;
                case UiState.Waiting:
                    SetPill("#7B8094", "Waiting for iPhone");
                    SetCard("Waiting for iPhone", "Open Control Center and tap Screen Mirroring");
                    IdleText.Text = "Waiting for iPhone";
                    break;
                case UiState.Detected:
                    SetPill("#F2C14E", "iPhone detected");
                    SetCard("iPhone detected", "Getting ready...");
                    IdleText.Text = "iPhone detected";
                    break;
                case UiState.Connecting:
                    SetPill("#F2C14E", "Connecting...");
                    SetCard("Connecting...", string.IsNullOrEmpty(_deviceModel) ? "" : model);
                    IdleText.Text = "Connecting...";
                    break;
                case UiState.Connected:
                    SetPill("#49BB65", PillConnectedText());
                    SetCard("Connected", "Mirroring via " + _connection);
                    break;
                case UiState.Interrupted:
                    SetPill("#F08A4B", "Connection interrupted");
                    SetCard("Connection interrupted", "Waiting for the picture to recover...");
                    break;
                case UiState.Disconnected:
                    SetPill("#7B8094", "Disconnected");
                    SetCard("Disconnected", "The iPhone stopped mirroring");
                    IdleText.Text = "Disconnected";
                    break;
                case UiState.Error:
                    SetPill("#E5534B", "Something went wrong");
                    SetCard("Something went wrong", detail);
                    IdleText.Text = "Something went wrong";
                    break;
            }
        }

        private string PillConnectedText()
        {
            string fps = _lastFps >= 1 ? " " + _lastFps.ToString("F0") + " FPS" : "";
            if (_splitOn) return KindOf(_deviceModel) + " connected \u2022 " + _connection + (_lastFps >= 1 ? " \u2022 " + _lastFps.ToString("F0") + " FPS" : "");
            return "iPhone connected \u2022 " + _connection + " \u2022 " + _streamW + "\u00D7" + _streamH + fps;
        }

        private void SetPill(string colorHex, string text)
        {
            PillDot.Fill = (Brush)new BrushConverter().ConvertFromString(colorHex);
            if (PillText.Text != text) { PillText.Text = text; PulseText(PillText); }
        }

        private void SetCard(string title, string subtitle)
        {
            if (CardTitle.Text != title) { CardTitle.Text = title; PulseText(CardTitle); }
            if (CardSubtitle.Text != subtitle) { CardSubtitle.Text = subtitle; PulseText(CardSubtitle); }
            CardSubtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------------------------------------------------------------- numbers
        // Runs a call that only newer engine files have; an older engine must not take the whole app down.
        private bool Optional(string what, Action call)
        {
            try { call(); return true; }
            catch (EntryPointNotFoundException) { _engineOutdated = true; Crash.Trace("the engine files do not have: " + what); return false; }
            catch (Exception ex) { Crash.Log(ex, what); return false; }
        }

        private void UpdateStats()
        {
            try { UpdateStatsCore(); if (_second != null) _second.Tick(); UpdateSplitButtons(); }
            catch (EntryPointNotFoundException) { _engineOutdated = true; }
            catch (Exception ex) { Crash.Log(ex, "statistics"); }
        }

        private void UpdateStatsCore()
        {
            if (!_engineOk || _closing) return;
            HcStats st;
            Native.hc_get_stats(out st);
            _lastFps = st.Fps;
            if (st.Width > 0) { _streamW = st.Width; _streamH = st.Height; }
            if (_ui == UiState.Connected) PillText.Text = PillConnectedText();
            if (PerfCard.Visibility == Visibility.Visible || PerfPopup.IsOpen)
            {
                string perf =
                    "Picture        " + st.Width + " x " + st.Height + "  " + st.Fps.ToString("F0") + " fps" + (st.CodecH265 != 0 ? "  HEVC" : "") + "\n" +
                    "HopCast adds   " + st.ViewerMs.ToString("F1") + " ms\n" +
                    "Phone > laptop " + st.ArrivalMedianMs.ToString("F0") + " ms median, " + st.ArrivalP95Ms.ToString("F0") + " ms p95\n" +
                    "Pictures       " + st.Shown + " shown, " + st.Skipped + " skipped\n" +
                    "Sound buffer   peak " + st.SoundPeakMs.ToString("F0") + " ms\n" +
                    "GPU            " + Native.Str(Native.hc_gpu_name()) +
                    (Native.Str(Native.hc_rec_encoder()).Length > 0 ? "\nRecorder       " + Native.Str(Native.hc_rec_encoder()) : "");
                PerfText.Text = perf;
                PerfText2.Text = perf;
            }
        }
    }
}
